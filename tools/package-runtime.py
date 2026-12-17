#!/usr/bin/env python3
"""Verify published desktop policies, stage them, or build/check a portable desktop ZIP.

A portable ZIP ships only the launcher and its sidecars. A macOS bundle keeps its native layout.
The checks below guard against stale builds; host SHA-256 pins remain authoritative.
"""
import argparse
from hashlib import sha256
import os
from pathlib import Path
import plistlib
import re
from shutil import copyfileobj
import stat
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import BadZipFile, ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
RUNTIME = "official-runtime"
PORTABLE_HOSTS = {"TipCL.exe", "TipCL.App.exe", "TipCL.App"}
LAYOUTS = {
    "macos-app": "Contents/MacOS/TipCL.App",
    "linux-appdir": "usr/bin/TipCL",
    "linux-deb": "opt/TipCL/TipCL.App",
}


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
    return expected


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


def layout_host(root, layout):
    regular(root, folder=True)
    parts = LAYOUTS[layout].split("/")
    base = root
    for name in parts[:-1]:
        base /= name
        regular(base, folder=True)
    host = base / parts[-1]
    regular(host)
    check(os.name == "nt" or bool(host.stat().st_mode & 0o111), f"Host is not executable: {host}")
    if layout == "macos-app":
        check(root.suffix == ".app", "Expected a .app directory")
        contents = root / "Contents"
        info = contents / "Info.plist"
        regular(info)
        config = plistlib.loads(info.read_bytes())
        check(isinstance(config, dict) and config.get("CFBundleExecutable") == host.name
              and config.get("CFBundlePackageType") == "APPL", "Wrong macOS bundle entry point")
        for subdir in ("Frameworks", "Resources"):
            alternate = contents / subdir / RUNTIME
            check(not alternate.exists() and not alternate.is_symlink(),
                  f"Policies must live next to the MacOS host, not in {subdir}")
    return host


def digest(stream):
    sha = sha256()
    for chunk in iter(lambda: stream.read(1024 * 1024), b""):
        sha.update(chunk)
    return sha.hexdigest()


def verify_zip(path, host, expected):
    regular(path)
    with ZipFile(path) as archive:
        entries = archive.infolist()
        files = {e.filename: e for e in entries}
        prefix = RUNTIME + "/"
        names = {host.name, *expected}
        # A ZIP writer may choose to include an explicit directory entry.
        check(len(files) == len(entries), "Duplicate entry in portable ZIP")
        check(set(files) - {prefix} == names,
              f"Wrong portable ZIP inventory: {sorted(names ^ (set(files) - {prefix}))}")
        for entry in entries:
            kind = stat.S_IFMT(entry.external_attr >> 16)
            check(entry.orig_filename == entry.filename, f"Invalid ZIP filename: {entry.filename}")
            if entry.filename == prefix:
                check(entry.is_dir() and kind in (0, stat.S_IFDIR) and entry.file_size == 0,
                      "Invalid runtime directory in ZIP")
            else:
                check(not entry.is_dir() and kind in (0, stat.S_IFREG), f"Not a regular ZIP entry: {entry.filename}")
        for name, data in expected.items():
            check(files[name].file_size == len(data) and archive.read(files[name]) == data,
                  f"Changed policy in ZIP: {name}")
        compare_zip_file(archive, files[host.name], host)


def compare_zip_file(archive, entry, source):
    kind = stat.S_IFMT(entry.external_attr >> 16)
    check(entry.orig_filename == entry.filename and not entry.is_dir() and kind in (0, stat.S_IFREG),
          f"Not a regular ZIP entry: {entry.filename}")
    check(entry.file_size == regular(source), f"Different size in ZIP: {entry.filename}")
    with archive.open(entry) as bundled, source.open("rb") as original:
        check(digest(bundled) == digest(original), f"Different bytes in ZIP: {entry.filename}")


def verify_macos_zip(path, app, host, expected):
    regular(path)
    with ZipFile(path) as archive:
        entries = archive.infolist()
        files = {e.filename: e for e in entries}
        check(len(entries) == len(files), "Duplicate entry in macOS ZIP")
        prefix = app.name + "/Contents/MacOS/" + RUNTIME + "/"
        policies = {prefix + Path(name).name: host.parent / name for name in expected}
        actual = {name for name in files if name.startswith(prefix) and name != prefix}
        check(actual == set(policies), f"Wrong macOS policy inventory: {sorted(actual ^ set(policies))}")
        for subdir in ("Frameworks", "Resources"):
            alternate = f"{app.name}/Contents/{subdir}/{RUNTIME}"
            check(not any(name == alternate or name.startswith(alternate + "/") for name in files),
                  f"Policies must live next to the MacOS host, not in {subdir}")
        items = [host, host.with_name("TipCL.Core.dll"), app / "Contents/Info.plist"]
        signature = app / "Contents/_CodeSignature/CodeResources"
        signature_name = app.name + "/Contents/_CodeSignature/CodeResources"
        if signature.exists() or signature.is_symlink():
            items.append(signature)
        else:
            check(signature_name not in files, "Unexpected CodeResources in macOS ZIP")
        for source in items:
            name = app.name + "/" + source.relative_to(app).as_posix()
            check(name in files, f"Missing in macOS ZIP: {name}")
            compare_zip_file(archive, files[name], source)
        for name, source in policies.items():
            compare_zip_file(archive, files[name], source)


def write_zip(dest, host, expected):
    if dest.exists() or dest.is_symlink():
        regular(dest)

    def entry(name, executable=False):
        info = ZipInfo(name)
        info.create_system = 3
        info.external_attr = (0o100755 if executable else 0o100644) << 16
        info.compress_type = ZIP_DEFLATED
        return info

    with TemporaryDirectory(dir=dest.parent) as temp:
        draft = Path(temp) / dest.name
        with ZipFile(draft, "w") as archive, host.open("rb") as source:
            info = entry(host.name, executable=host.name == "TipCL.App")
            info.file_size = regular(host)
            with archive.open(info, "w") as binary:
                copyfileobj(source, binary)
            for name, data in sorted(expected.items()):
                archive.writestr(entry(name), data)
        verify_zip(draft, host, expected)
        draft.replace(dest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("host", type=Path, metavar="HOST_OR_ROOT")
    parser.add_argument("--layout", choices=LAYOUTS, help="Check an assembled .app, AppDir or extracted Debian root")
    parser.add_argument("--single-file", action="store_true", help="Avalonia compressed publish; use source pins if needed")
    parser.add_argument("--copy-to", type=Path, help="Host directory in a fresh staging tree")
    archives = parser.add_mutually_exclusive_group()
    archives.add_argument("--zip", type=Path, help="Build and verify a portable single-file desktop archive")
    archives.add_argument("--wpf-zip", type=Path, help="Compatibility spelling for a TipCL.exe archive")
    archives.add_argument("--verify-zip", type=Path, help="Read-only check against the trusted host and pinned policy bytes")
    args = parser.parse_args()
    host = args.host
    archive = args.zip or args.wpf_zip or args.verify_zip
    try:
        if args.layout:
            check(not (args.zip or args.wpf_zip or args.copy_to or args.single_file),
                  "--layout only verifies existing content")
            check(not archive or args.layout == "macos-app", "Only macos-app accepts a layout ZIP")
            host = layout_host(args.host, args.layout)
        if archive:
            check(host.name in PORTABLE_HOSTS and archive.suffix == ".zip", "Invalid host or ZIP name")
            check(args.layout == "macos-app" or host.name == "TipCL.exe" or args.single_file,
                  "Portable Avalonia ZIP requires --single-file")
        if args.wpf_zip:
            check(host.name == "TipCL.exe", "Expected TipCL.exe for --wpf-zip")
        if args.verify_zip:
            check(not args.copy_to, "--verify-zip does not stage files")
        expected = verify(host, args.single_file or args.layout in ("linux-appdir", "linux-deb"))
        if args.layout == "macos-app" and args.verify_zip:
            sidecars(host.parent, expected)
            verify_macos_zip(args.verify_zip, args.host, host, expected)
        elif args.verify_zip:
            verify_zip(args.verify_zip, host, expected)
        else:
            sidecars(host.parent, expected)
            if args.copy_to:
                sidecars(args.copy_to, expected, install=True)
            if archive:
                write_zip(archive, host, expected)
        if archive:
            with archive.open("rb") as stream:
                print(f"{archive}: {digest(stream)}")
        print(f"{host}: {len(expected)} verified official policies")
    except (ValueError, OSError, BadZipFile, plistlib.InvalidFileException) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
