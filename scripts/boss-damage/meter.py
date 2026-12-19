"""Local-only damage adapter. Never started automatically. No packet logs."""

import ctypes
import json
import os
import sys
import threading
from pathlib import Path
from time import monotonic

sys.path.insert(0, str(Path(__file__).resolve().parent))
os.environ.pop("PRTS_CATALOG_DIR", None)
from prts_battle_core.analyzer import Analyzer
from prts_battle_core.combat_meter import build_protocol_telemetry
from prts_battle_core.npcap_input import NpcapReceiver
from prts_battle_core.windows_capture import game_connections, game_pids, read_segment


def project(snapshot):
    """Allow-list only per-round damage. Never add operator subtotals to seat totals."""
    info = snapshot.get("capture", {})
    report = build_protocol_telemetry(snapshot) or {}
    result = []
    for number, row in sorted(snapshot.get("rounds", {}).items(), key=lambda x: int(x[0])):
        data = report.get("rounds", {}).get(str(number), {})
        totals = row.get("boss_damage") or {}
        operators = []
        for op in data.get("operators", []):
            ident = op.get("char_id") or ""
            name = op["name"]
            if ident.startswith(("slot_", "uplink_slot_")) or name.startswith("干员 #"):
                name = "未识别干员"
            operators.append({"seat": op["seat"], "name": name[:32], "damage": int(op["total_damage"])})
        seats = [totals.get(i, totals.get(str(i))) for i in range(1, 5)]
        seats = [n if type(n) is int and n >= 0 else None for n in seats]
        if (
            operators
            or any(n is not None for n in seats)
            or row.get("boss_dealt_hp") is not None
            or row.get("boss_hp")
        ):
            result.append(
                {
                    "number": int(number),
                    "seats": seats,
                    "operators": operators,
                    "dealt": row.get("boss_dealt_hp"),
                    "hp": row.get("boss_hp") or None,
                    "inferred": row.get("boss_round_basis") == "inferred",
                    "settled": row.get("boss_status") == "settlement",
                    "ended": bool(row.get("boss_ended")),
                }
            )
    return {
        "rounds": result,
        "current": info.get("round") or 0,
        "match": info.get("match"),
        "partial": bool(
            info.get("tcp_errors")
            or info.get("tcp_gaps")
            or info.get("parse_errors")
            or info.get("tcp_midstream")
        ),
    }


def session(pid):
    out = ctypes.c_ulong()
    if ctypes.windll.kernel32.ProcessIdToSessionId(pid, ctypes.byref(out)):
        return out.value
    return None


def live(stop):
    last = ""

    def emit(status, **fields):
        nonlocal last
        msg = json.dumps(dict(status=status, **fields), allow_nan=False, separators=(",", ":"))
        if last != msg:
            print(msg, flush=True)
            last = msg

    own = session(os.getpid())
    sockets = {}
    active = set()
    analyzer = Analyzer()
    next_scan = next_ui = 0
    owner = None
    payload = {}
    dirty = False
    try:
        while not stop.is_set():
            now = monotonic()
            if now >= next_scan:
                next_scan = now + 0.22
                pids = {p for p in game_pids() if own is not None and session(p) == own}
                game = next(iter(pids)) if len(pids) == 1 else None
                if game != owner:
                    for receiver in sockets.values():
                        receiver.close()
                    sockets.clear()
                    active = set()
                    analyzer = Analyzer()
                    owner = game
                    payload = {}
                    dirty = False
                connections = game_connections({game}) if game else set()
                if connections != active:
                    for receiver in sockets.values():
                        receiver.close()
                    sockets.clear()
                    # Drop stale TCP state on reconnect. A new match never inherits the old report.
                    if active and not active.intersection(connections):
                        analyzer = Analyzer()
                        dirty = False
                        if connections:
                            payload = {}
                    if not active and connections:
                        payload = {}
                    active = connections
                    for address in sorted({pair[0][0] for pair in connections}):
                        receiver = NpcapReceiver.open(address, connections)
                        if receiver is None:
                            emit("driver")
                            return
                        sockets[address] = receiver
                    if sockets:
                        emit("sync", **payload)
                if not sockets:
                    emit(
                        "multiple"
                        if len(pids) > 1
                        else ("waiting" if not game else ("previous" if payload.get("rounds") else "lobby")),
                        **payload,
                    )
            if not sockets:
                stop.wait(0.10)
                continue
            for receiver in sockets.values():
                for _ in range(128):
                    if stop.is_set():
                        return
                    buf = receiver.recv()
                    if buf is None:
                        break
                    segment = read_segment(buf, active)
                    if segment:
                        analyzer.accept(*segment)
                        dirty = True
            if now >= next_ui:
                next_ui = now + 0.45
                analyzer.resume_acknowledged_gaps(now)
                if dirty and analyzer.current:
                    payload = project(analyzer.snapshot(include_prep_trace=False))
                    emit(
                        "previous"
                        if analyzer.current[1].closed
                        else ("live" if payload["rounds"] else "battle"),
                        **payload,
                    )
                    dirty = False
                elif not analyzer.current and analyzer.parse_errors >= 20:
                    emit("incompatible")
                    return
            stop.wait(0.018)
    except OSError:
        emit("driver")
    except (ValueError, TypeError, KeyError, IndexError, OverflowError, AttributeError):
        emit("incompatible")
    finally:
        for receiver in sockets.values():
            receiver.close()


if __name__ == "__main__":
    if sys.argv[1:] == ["--check"]:
        from prts_battle_core.operator_catalog import CHESS_BY_IDENTIFIER

        if project(Analyzer().snapshot())["rounds"] or not CHESS_BY_IDENTIFIER:
            sys.exit("invalid offline bundle")
        print("offline ready")
    elif (
        sys.argv[1:] == ["--local-pc"]
        and not sys.stdin.isatty()
        and sys.stdin.buffer.readline() == b"LOCAL-PC-ONCE\n"
    ):
        stop = threading.Event()

        def monitor():
            try:
                os.read(sys.stdin.fileno(), 1)
            finally:
                stop.set()

        threading.Thread(target=monitor, daemon=True).start()
        live(stop)
