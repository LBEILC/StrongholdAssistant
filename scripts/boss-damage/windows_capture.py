# Adapted from PRTS Stronghold v3.2.5 for local boss statistics. MIT, see LICENSE-PRTS.txt
# 青逝痕 Tenkinoko 制作
"""Windows IPv4 capture restricted to TCP connections owned by Arknights.exe in the current Windows session only."""

import ctypes as ct
import socket
import struct
from ctypes import wintypes as wt
from dataclasses import dataclass
from time import monotonic
from typing import Literal

Endpoint = tuple[str, int]
Direction = Literal["up", "down"]
PC_PROCESS_NAMES = frozenset({"arknights.exe"})
Connection = tuple[Endpoint, Endpoint]


@dataclass(frozen=True)
class Segment:
    time: float
    src: Endpoint
    dst: Endpoint
    payload: bytes
    seq: int
    syn: bool
    ack: bool
    fin: bool
    rst: bool
    ack_sequence: int | None = None


@dataclass(frozen=True)
class RetiredConnections:
    keys: frozenset[Connection]


class ProcessEntry(ct.Structure):
    _fields_ = [
        ("size", wt.DWORD),
        ("usage", wt.DWORD),
        ("pid", wt.DWORD),
        ("heap", ct.c_size_t),
        ("module", wt.DWORD),
        ("threads", wt.DWORD),
        ("parent", wt.DWORD),
        ("priority", wt.LONG),
        ("flags", wt.DWORD),
        ("exe", wt.WCHAR * 260),
    ]


def list_process_map() -> dict[int, str]:
    if not hasattr(ct, "windll"):
        return {}
    kernel = ct.windll.kernel32
    kernel.CreateToolhelp32Snapshot.argtypes = [wt.DWORD, wt.DWORD]
    kernel.CreateToolhelp32Snapshot.restype = wt.HANDLE
    kernel.Process32FirstW.argtypes = kernel.Process32NextW.argtypes = [wt.HANDLE, ct.POINTER(ProcessEntry)]
    kernel.CloseHandle.argtypes = [wt.HANDLE]
    snapshot = kernel.CreateToolhelp32Snapshot(2, 0)  # TH32CS_SNAPPROCESS
    if snapshot == ct.c_void_p(-1).value:
        raise OSError("Process snapshot unavailable")
    try:
        result: dict[int, str] = {}
        entry = ProcessEntry(size=ct.sizeof(ProcessEntry))
        found = kernel.Process32FirstW(snapshot, ct.byref(entry))
        while found:
            if entry.exe.casefold() in PC_PROCESS_NAMES:
                result[int(entry.pid)] = entry.exe.casefold()
            found = kernel.Process32NextW(snapshot, ct.byref(entry))
        return result
    finally:
        kernel.CloseHandle(snapshot)


def game_pids() -> set[int]:
    return {pid for pid, exe in list_process_map().items() if exe in PC_PROCESS_NAMES}


def _is_likely_stronghold_port(port: int) -> bool:
    return port == 8443 or 6000 <= port <= 6999


def _parse_tcp_table(buffer: bytes, pids: set[int]) -> set[Connection]:
    count = struct.unpack_from("<I", buffer)[0]
    result: set[Connection] = set()
    for index in range(min(count, (len(buffer) - 4) // 24)):
        offset = 4 + index * 24
        state, local, remote, pid = struct.unpack_from("<I4s4x4s4xI", buffer, offset)
        # Accept only ESTABLISHED connections for the selected process.
        if state != 5 or pid not in pids or local == b"\0" * 4 or remote == b"\0" * 4:
            continue
        local_port = struct.unpack_from("!H", buffer, offset + 8)[0]
        remote_port = struct.unpack_from("!H", buffer, offset + 16)[0]
        if not _is_likely_stronghold_port(remote_port):
            continue
        local_ip = socket.inet_ntoa(local)
        remote_ip = socket.inet_ntoa(remote)
        result.add(((local_ip, local_port), (remote_ip, remote_port)))
    return result


def game_connections(pids: set[int]) -> set[Connection]:
    if not pids:
        return set()
    table = ct.windll.iphlpapi.GetExtendedTcpTable
    table.argtypes = [ct.c_void_p, ct.POINTER(wt.DWORD), wt.BOOL, wt.DWORD, ct.c_int, wt.DWORD]
    size = wt.DWORD()
    # The table may grow between the size query and the read.
    buffer = None
    for _ in range(6):
        code = table(buffer, ct.byref(size), False, socket.AF_INET, 4, 0)  # TCP_TABLE_OWNER_PID_CONNECTIONS
        if code == 0 and buffer is not None:
            break
        if code != 122 or not 4 <= size.value <= 4 * 1024 * 1024:
            raise OSError("TCP table unavailable")
        alloc_size = min(4 * 1024 * 1024, size.value + 4096)
        size.value = alloc_size
        buffer = ct.create_string_buffer(alloc_size)
    else:
        raise OSError("TCP table changed during read")
    return _parse_tcp_table(buffer, pids)


def read_segment(
    data: bytes,
    connections: set[Connection],
) -> tuple[Segment, Direction] | None:
    if len(data) < 40 or data[0] >> 4 != 4 or data[9] != socket.IPPROTO_TCP:
        return None
    offset = (data[0] & 15) * 4
    size, fragment = struct.unpack_from("!H2xH", data, 2)
    if offset < 20 or fragment & 0x3FFF or not offset + 20 <= size <= len(data):
        return None
    tcp_header = (data[offset + 12] >> 4) * 4
    if tcp_header < 20 or offset + tcp_header > size:
        return None
    sport, dport, seq, ack_sequence = struct.unpack_from("!HHII", data, offset)
    src, dst = (socket.inet_ntoa(data[12:16]), sport), (socket.inet_ntoa(data[16:20]), dport)
    flags = data[offset + 13]
    ack = bool(flags & 16)
    segment = Segment(
        monotonic(),
        src,
        dst,
        data[offset + tcp_header : size],
        seq,
        bool(flags & 2),
        ack,
        bool(flags & 1),
        bool(flags & 4),
        ack_sequence if ack else None,
    )
    return _match_connection(segment, connections)


def _match_connection(segment: Segment, connections: set[Connection]) -> tuple[Segment, Direction] | None:
    if (segment.src, segment.dst) in connections:
        return segment, "up"
    if (segment.dst, segment.src) in connections:
        return segment, "down"
    return None
