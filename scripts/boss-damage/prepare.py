"""Prepare the read-only PRTS protocol subset from a local v3.2.5 source archive."""

import hashlib
import sys
from pathlib import Path
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parent
PREFIX = "prts-stronghold-3.2.5/electron/prts_battle_core/"
FILES = {
    "__init__.py": "37c96adf9542711f6262f06eaec2b0cd79f7ad896f45d40461477380b9a13e29",
    "analyzer.py": "f9964e718328b6b4cb63fe8f62505a2bb663d0646f9160fe44c2e2ce9af456fe",
    "wire.py": "4bc1125fccf11e68d440fdf9364ae35d1327652a790cf76b2ce12ad8949b76c6",
    "stats.py": "d26ec4bd3aa5ed01ddf271f292bddb7daa5228d0f566c6ef1401adef867f3e76",
    "tcp.py": "2f25e41b11d474f7ea6b23b98e99c235b1cee93d84a74588efbc13328298f9c8",
    "combat_meter.py": "7a914de9f943c395e231afaac9e2bae54b6e9288b710d93a6358e040359da4cf",
    "operator_catalog.py": "044c600159c0f6cbd4edb80c4a11064389acfee5e9f90f625a8fa20d4d9ede0c",
    "wave_power.py": "fbb522c6017a5001982cc38528f53cb3d6154616cd0b689197bd22b93e4bbcb6",
    "enemy_power.json": "64f25dd0002d0dfec3ce720241315dc4f4334961bf0c4bd90c3fce4115608b82",
    "stronghold_catalog.json": "59419801d0efda911e9650808e2d8673169e875bd0a75b80be5a3aad0dc53768",
}


def prepare(archive):
    files = {}
    with ZipFile(archive) as z:
        for name, expected in FILES.items():
            info = z.getinfo(PREFIX + name)
            if info.file_size > 512 * 1024:
                raise ValueError(name)
            data = z.read(info)
            if hashlib.sha256(data).hexdigest() != expected:
                raise ValueError(f"Expected PRTS v3.2.5 source for {name}")
            files[name] = data

    # Keep only the protocol aggregation functions. Exclude the mixed-source coordinator.
    meter = files["combat_meter.py"]
    imports = meter[: meter.index(b"LOGIC_TICKS_PER_SECOND")]
    projection = meter[
        meter.index(b"_NON_OPERATOR_ENV_NAMES =") : meter.index(b"class ArenaTelemetryCoordinator:")
    ]
    files["combat_meter.py"] = imports + projection
    for name in ("windows_capture.py", "npcap_input.py"):
        files[name] = (ROOT / name).read_bytes()

    out = ROOT / "out" / "src"
    package = out / "prts_battle_core"
    package.mkdir(exist_ok=True, parents=True)
    for name, data in files.items():
        (package / name).write_bytes(data)
    for name in ("meter.py", "LICENSE-PRTS.txt"):
        (out / name).write_bytes((ROOT / name).read_bytes())


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("usage: python prepare.py <prts-stronghold v3.2.5 source zip>")
    prepare(sys.argv[1])
