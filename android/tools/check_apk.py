"""Offline content and native alignment checks. Also run apksigner verify and zipalign -c -P 16."""
import hashlib
import json
import struct
import sys
import zipfile
from pathlib import Path


def require(ok, message):
    if not ok:
        raise ValueError(message)


def elf_loads(data):
    require(data[:4] == b"\x7fELF" and data[5] == 1, "Expected little endian ELF")
    if data[4] == 2:
        offset = struct.unpack_from("<Q", data, 32)[0]
        size, count = struct.unpack_from("<HH", data, 54)
        fmt = "<IIQQQQQQ"
        fields = 2, 3, 7
    else:
        require(data[4] == 1, "Unknown ELF class")
        offset = struct.unpack_from("<I", data, 28)[0]
        size, count = struct.unpack_from("<HH", data, 42)
        fmt = "<IIIIIIII"
        fields = 1, 2, 7
    require(size >= struct.calcsize(fmt) and offset + size * count <= len(data), "Invalid ELF headers")
    for index in range(count):
        values = struct.unpack_from(fmt, data, offset + size * index)
        if values[0] == 1:
            yield tuple(values[i] for i in fields)


def check(apk):
    base = Path(__file__).resolve().parents[1]
    assets = base / "feature/atlas/src/main/assets/music-atlas"
    report = {"apk": apk.name, "sha256": hashlib.sha256(apk.read_bytes()).hexdigest(), "native": []}
    with apk.open("rb") as raw, zipfile.ZipFile(apk) as package:
        require(package.testzip() is None, "Corrupt APK entry")
        names = package.namelist()
        require(len(names) == len(set(names)), "Duplicate APK entries")
        require(not any(n.lower().endswith((".jks", ".keystore", ".pfx", ".pem", ".p12", ".key")) for n in names),
                "Unexpected key material")
        bundle = {n for n in names if n.startswith("assets/music-atlas/")}
        require(bundle == {"assets/music-atlas/index.html", "assets/music-atlas/classifications.json"}, "Unexpected map assets")
        for entry in bundle:
            require(package.read(entry) == (assets / Path(entry).name).read_bytes(), "Stale " + entry)
        seed = json.loads(package.read("assets/music-atlas/classifications.json"))
        expected = json.loads((base.parent / "MusicAtlasData/classifications.json").read_text(encoding="utf-8-sig"))
        require(seed == expected and "tracks" not in seed, "Packaged categories differ from the repository seed")
        report["schema"] = seed["schema"]
        report["seedSongs"] = len(seed["overrides"])
        report["explicitClears"] = sum(value == [] for row in seed["overrides"].values() for value in row.values())
        require((report["schema"], report["seedSongs"], report["explicitClears"]) == (4, 53, 2), "Seed migration review required")
        html = package.read("assets/music-atlas/index.html")
        require(b"const SEED_TRACKS=[];" in html and b"const mobileHost=true;" in html, "Wrong map target")
        for entry in package.infolist():
            if not entry.filename.endswith(".so"):
                continue
            abi = entry.filename.split("/")[1]
            raw.seek(entry.header_offset + 26)
            name, extra = struct.unpack("<HH", raw.read(4))
            start = entry.header_offset + 30 + name + extra
            loads = list(elf_loads(package.read(entry)))
            require(loads, "No loadable segment in " + entry.filename)
            if abi in ("arm64-v8a", "x86_64"):
                require(entry.compress_type == zipfile.ZIP_STORED and start % 16384 == 0, "Misaligned APK data " + entry.filename)
                for offset, address, alignment in loads:
                    require(alignment >= 16384 and (offset - address) % 16384 == 0, "Misaligned ELF " + entry.filename)
            report["native"].append({"name": entry.filename, "fileOffset": start,
                                     "minLoadAlignment": min(row[2] for row in loads)})
        require(any(row["name"].startswith("lib/arm64-v8a/") for row in report["native"]), "No ARM64 libraries")
    return report


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python tools/check_apk.py <app-preview.apk>")
    print(json.dumps(check(Path(sys.argv[1])), indent=2))
