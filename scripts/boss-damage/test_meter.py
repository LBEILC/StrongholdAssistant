# Offline tests only. Synthetic frame helpers adapted from PRTS v3.2.5 (MIT, LICENSE-PRTS.txt).
import io
import json
import struct
import sys
import threading
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import patch

SOURCE = Path(__file__).resolve().parent / "out" / "src"
sys.path.insert(0, str(SOURCE))

from prts_battle_core.analyzer import Analyzer
from prts_battle_core.npcap_input import game_filter
from prts_battle_core.windows_capture import Segment, _parse_tcp_table, read_segment

import meter
from meter import project

OLD = (("192.0.2.1", 40001), ("192.0.2.2", 8443))


def segment(key, seq, payload=b"", *, syn=False):
    return Segment(0.0, *key, payload, seq, syn, not syn, False, False)


def frame(message_id, body):
    return struct.pack("!II", len(body), message_id) + body


def runtime_body(totals):
    return struct.pack("!H", len(totals)) + b"".join(
        struct.pack("!BBBBhBBBBi", seat, 1, 0, 0, 10, 0, 0, 0, 0, damage) for seat, damage in totals.items()
    )


def boss_rank_frame(damage, seq=1):
    return frame(348, struct.pack("!iiHBHiii", seq, 0, 1, 20, 3, 1, 777, damage))


def boss_scene_frame(number, state, *, totals, hp):
    body = struct.pack("!bBBq", 0, state, number, 0) + runtime_body(totals) + bytes(12)
    body += struct.pack("!HBihHH", 1, 0, hp, 0, 0, 0)
    return frame(302, body + bytes(6))


class LocalDamage(unittest.TestCase):
    def test_chunked(self):
        a = Analyzer()
        a.accept(segment(OLD, 1, syn=True), "up")
        p = boss_scene_frame(14, 6, totals={1: 8000, 2: 4000, 3: 2000, 4: 2000}, hp=100000) + boss_rank_frame(
            7000
        )
        for i in range(0, len(p), 13):
            x = segment(OLD[::-1], 100 + i, p[i : i + 13])
            a.accept(x, "down")
            a.accept(x, "down")
        x = project(a.snapshot(include_prep_trace=False))["rounds"][0]
        self.assertEqual(x["seats"], [8000, 4000, 2000, 2000])
        self.assertEqual([o["damage"] for o in x["operators"]], [7000])
        self.assertEqual(x["number"], 14)

    def test_minimal(self):
        self.assertEqual(project({"rounds": {5: {"self_kills": 123}}})["rounds"], [])
        self.assertEqual(project({"rounds": {14: {"boss_ratios": {1: 0.5}}}})["rounds"], [])

    def test_connection(self):
        self.assertRaises(ValueError, game_filter, OLD[0][0], set())
        self.assertRaises(ValueError, game_filter, OLD[0][0], {(OLD[0], ("192.0.2.2", 443))})
        bpf = game_filter(OLD[0][0], {OLD})
        for x in ("src port 8443", "dst port 8443", "src port 40001", "dst port 40001"):
            self.assertIn(x, bpf)

        def entry(pid=123, port=8443):
            return (
                struct.pack("<I4s", 5, bytes([192, 0, 2, 1]))
                + struct.pack("!H2x4sH2x", 40001, bytes([192, 0, 2, 2]), port)
                + struct.pack("<I", pid)
            )

        self.assertEqual(
            _parse_tcp_table(struct.pack("<I", 3) + entry() + entry(999) + entry(123, 443), {123}), {OLD}
        )
        data = bytearray(41)
        data[0] = 0x45
        data[9] = 6
        data[2:4] = struct.pack("!H", len(data))
        data[12:24] = bytes([192, 0, 2, 1, 192, 0, 2, 2]) + struct.pack("!HH", 40001, 8443)
        data[32] = 0x50
        self.assertIsNone(read_segment(data, set()))
        self.assertEqual(read_segment(data, {OLD})[1], "up")

    def test_project(self):
        def op(seat, name, damage, cid):
            return {"player": seat, "operator_name": name, "damage": damage, "char_id": cid, "identifier": 1}

        hit = op(1, "棘刺", 25000, "char_1")
        snapshot = {
            "capture": {"round": 15, "match": 3, "server": "PRIVATE", "self": 4},
            "players": {1: "PRIVATE"},
            "rounds": {
                14: {
                    "boss_damage": {1: 50000, 2: 25000, 3: 25000, 4: 0},
                    "boss_dealt_hp": 100000,
                    "boss_status": "settlement",
                    "boss_ended": True,
                    "boss_official": [
                        hit,
                        op(2, "流明", 12000, "char_2"),
                        op(1, "艾丽妮", 15000, "char_3"),
                        op(3, "瑰盐", 10000, "char_4"),
                    ],
                    "boss_uplink_rows": [dict(hit, attacker=2), dict(hit, attacker=-1, damage=50000)],
                },
                15: {
                    "boss_damage": {2: 12000, 4: 28000},
                    "boss_official": [],
                    "boss_round_basis": "inferred",
                },
            },
        }
        summary = project(snapshot)
        self.assertNotIn("PRIVATE", json.dumps(summary))
        r14, r15 = summary["rounds"]
        self.assertEqual(sum(x["damage"] for x in r14["operators"]), 62000)
        self.assertEqual(r14["seats"], [50000, 25000, 25000, 0])
        self.assertEqual(r15["seats"], [None, 12000, None, 28000])
        self.assertTrue(r15["inferred"])


class WorkerTest(unittest.TestCase):
    def test_offline_stream(self):
        stop = threading.Event()

        def frame(payload, up=False):
            pkt = bytearray(40)
            pkt[0] = 0x45
            pkt[9] = 6
            pkt[2:4] = struct.pack("!H", len(pkt) + len(payload))
            pkt[12:20] = bytes([192, 0, 2, 1, 192, 0, 2, 2] if up else [192, 0, 2, 2, 192, 0, 2, 1])
            pkt[20:28] = struct.pack("!HHI", 40001, 8443, 1) if up else struct.pack("!HHI", 8443, 40001, 100)
            pkt[32:34] = bytes([0x50, 2 if up else 16])
            return bytes(pkt) + payload

        class Synthetic:
            def __init__(self):
                self.closed = False
                self.chunks = [
                    frame(b"", True),
                    frame(
                        boss_scene_frame(14, 6, totals={1: 40000, 2: 20000}, hp=90000)
                        + boss_rank_frame(37000)
                    ),
                ]

            def recv(self):
                if self.chunks:
                    return self.chunks.pop(0)
                stop.set()
                return None

            def close(self):
                self.closed = True

        rx = Synthetic()
        out = io.StringIO()
        with (
            patch.object(meter, "session", return_value=7),
            patch.object(meter, "game_pids", return_value={123}),
            patch.object(meter, "game_connections", return_value={OLD}),
            patch.object(meter.NpcapReceiver, "open", return_value=rx) as fake,
            redirect_stdout(out),
        ):
            meter.live(stop)
        fake.assert_called_once_with(OLD[0][0], {OLD})
        self.assertTrue(rx.closed)
        self.assertNotIn("192.0.2", out.getvalue())
        data = json.loads(out.getvalue().splitlines()[-1])
        self.assertEqual(data["status"], "live")
        self.assertEqual(data["rounds"][0]["seats"], [40000, 20000, None, None])
        self.assertEqual(data["rounds"][0]["operators"][0]["damage"], 37000)

    def test_ambiguous_session(self):
        for processes, status in [({1, 2}, "multiple"), ({3}, "waiting")]:
            stop = threading.Event()
            out = io.StringIO()
            with (
                patch.object(meter, "session", side_effect=lambda pid: 8 if pid == 3 else 7),
                patch.object(meter, "game_pids", return_value=processes),
                patch.object(meter, "game_connections") as lookup,
                patch.object(meter.NpcapReceiver, "open") as receiver,
                patch.object(stop, "wait", side_effect=lambda _, event=stop: event.set()),
                redirect_stdout(out),
            ):
                meter.live(stop)
            lookup.assert_not_called()
            receiver.assert_not_called()
            self.assertEqual(json.loads(out.getvalue())["status"], status)

    def test_dormant(self):
        import subprocess

        quiet = subprocess.run(
            [sys.executable, "-I", "-B", "-S", str(SOURCE / "meter.py")],
            input=b"",
            check=True,
            capture_output=True,
            timeout=5,
        )
        self.assertEqual((quiet.returncode, quiet.stdout, quiet.stderr), (0, b"", b""))


if __name__ == "__main__":
    unittest.main()
