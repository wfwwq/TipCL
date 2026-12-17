#!/usr/bin/env python3
"""Check a desktop output, optionally copy its removable policies or bundle the WPF host.

The ZIP contains only TipCL.exe and verified sidecars, never a recursive bin/ snapshot.
The checks below guard against stale builds; host SHA-256 pins remain authoritative.
"""
import argparse
from hashlib import sha256
from pathlib import Path
import re
import stat
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
RUNTIME = "official-runtime"


def check(condition, message):
    if not condition:
        raise ValueError(message)


def regular(path, folder=False):
    info = path.lstat()
    kind = stat.S_ISDIR if folder else stat.S_ISREG
    check(kind(info.st_mode) and not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT,
          f"Not a plain {'directory' if folder else 'file'}: {path}")
    return info.st_size


def payload(path):
    check(0 < regular(path) <= 65536, f"Invalid policy size: {path}")
    return path.read_bytes()


def verify(host, single_file):
    check(regular(host) > 0, f"Empty host: {host}")
    wpf = host.name == "TipCL.exe"
    core = host if wpf else host.with_name("TipCL.Core.dll")
    # Compressed single-file Avalonia publishes have no standalone managed assembly.
    # Check against the source pins in that case; do not attempt to execute foreign binaries.
    source = ROOT / "shared/Extensions"
    if not single_file or core.exists():
        regular(core)
        pins = core.read_bytes()
        encoding = "utf-16le"
    else:
        pins = b"\n".join(p.read_bytes() for p in source.glob("*.cs"))
        encoding = "ascii"

    expected = {}
    for item in ElementTree.parse(source / "ExtensionHost.targets").iter("Content"):
        link = item.get("Link", "")
        if not link.startswith(RUNTIME + "/"):
            continue
        match = re.fullmatch(r"official-runtime/([a-z0-9][a-z0-9-]*)\.json", link)
        check(match and link not in expected, f"Invalid or duplicate policy link: {link}")
        name = match[1]
        policy = ROOT / "official" / name / "default.json"
        check(item.get("Include") == f"$(MSBuildThisFileDirectory)../../official/{name}/default.json",
              f"Unexpected policy source: {link}")
        regular(policy.parent, folder=True)
        data = payload(policy)
        digest = sha256(data).hexdigest()
        check(digest.encode(encoding) in pins and (name + ".json").encode(encoding) in pins,
              f"Missing host pin or filename: {link}")
        expected[link] = data
    declared = {RUNTIME + "/" + p.parent.name + ".json" for p in (ROOT / "official").glob("*/default.json")}
    check(expected and expected.keys() == declared, "Official defaults and package declarations disagree")
    return expected, pins if wpf else None


def sidecars(directory, expected, install=False):
    regular(directory, folder=True)
    folder = directory / RUNTIME
    if install and not folder.exists():
        folder.mkdir()
        for link, data in expected.items():
            with (directory / link).open("xb") as output:
                output.write(data)
    regular(folder, folder=True)
    actual = {RUNTIME + "/" + p.name for p in folder.iterdir()}
    check(actual == expected.keys(), f"Unexpected or missing files in {folder}: {sorted(actual ^ expected.keys())}")
    for link, data in expected.items():
        check(payload(directory / link) == data, f"Changed policy: {directory / link}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host", type=Path)
    parser.add_argument("--single-file", action="store_true", help="Avalonia compressed publish; use source pins if needed")
    parser.add_argument("--copy-to", type=Path, help="Host directory in a fresh staging tree")
    parser.add_argument("--wpf-zip", type=Path, help="Write a reproducible portable WPF archive")
    args = parser.parse_args()
    host = args.host
    if args.wpf_zip:
        check(host.name == "TipCL.exe" and args.wpf_zip.suffix == ".zip", "Expected TipCL.exe and a .zip destination")
    expected, exe = verify(host, args.single_file)
    sidecars(host.parent, expected)
    if args.copy_to:
        sidecars(args.copy_to, expected, install=True)
    if args.wpf_zip:
        dest = args.wpf_zip
        with TemporaryDirectory(dir=dest.parent) as temp:
            draft = Path(temp) / dest.name
            with ZipFile(draft, "w") as archive:
                for name, data in [(host.name, exe), *sorted(expected.items())]:
                    entry = ZipInfo(name)
                    entry.create_system = 3
                    entry.external_attr = 0o644 << 16
                    archive.writestr(entry, data, compress_type=ZIP_DEFLATED)
            draft.replace(dest)
        print(f"{dest}: {sha256(dest.read_bytes()).hexdigest()}")
    print(f"{host}: {len(expected)} verified official policies")


if __name__ == "__main__":
    main()
