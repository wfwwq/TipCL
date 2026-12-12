#!/usr/bin/env python3
"""Offline acceptance test for the output of package-extensions.py.

Each CLI action uses a new launcher process, so it also exercises restart-only
activation and the embedded release catalog rather than a mock module loader.
"""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import stat
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
IDS = {"tipcl." + name for name in (
    "devtools", "layout", "mcp", "phone-sync", "timemachine", "wallpaper",
    "simple-layout", "instance-icons", "timed-wallpaper"
)}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def verify_artifacts(target, host):
    core = ROOT / ("windos/src/TipCL" if target == "wpf" else "src/TipCL.Core")
    pins = json.loads((core / "obj/Release/extension-pins.json").read_text(encoding="utf-8"))
    require(pins.keys() == IDS, f"Unexpected release catalog: {pins.keys()}")
    require(host.is_file(), f"Missing host: {host}")
    directory = ROOT / "dist/extensions" / target
    catalog_path = directory / f"catalog-{target}.json"
    require(catalog_path.read_bytes() == (core / "obj/Release/extension-market.json").read_bytes(),
            "Published catalog does not match the host input")
    catalog = json.loads(catalog_path.read_text(encoding="utf-8"))
    require(catalog["schema"] == 1 and catalog["target"] == target and
            catalog["repository"] == "wfwwq/TipCL", "Unrecognized official source")
    listings = {item["id"]: item for item in catalog["packs"]}
    require(len(catalog["packs"]) == len(IDS) and listings.keys() == IDS, "Incomplete catalog")
    archives = {}
    for pack_id in sorted(IDS):
        source = ROOT / "extensions" / pack_id
        manifest = json.loads((source / "manifest.json").read_text(encoding="utf-8"))
        manifest["target"] = target
        require(manifest["id"] == pack_id and manifest["entryPoints"][target], f"Incomplete {pack_id}")
        dll = manifest["assembly"] + ".dll"
        require(not list(host.parent.rglob(dll)), f"Base app includes {dll}")
        path = directory / f"{pack_id}-{manifest['version']}-{target}.tipclx"
        require(sha256(path.read_bytes()).hexdigest() == pins[pack_id], f"Unpinned {path.name}")
        item = listings[pack_id]
        require(item["file"] == path.name and item["size"] == path.stat().st_size
                and item["sha256"] == pins[pack_id]
                and all(item[k] == manifest[k] for k in ("version", "hostApi", "engines", "platforms",
                                                        "name", "nameEn", "description", "descriptionEn",
                                                        "capabilities")), f"Bad official listing: {pack_id}")
        with ZipFile(path) as archive:
            expected = {"manifest.json", dll}
            expected.update(f.relative_to(source).as_posix()
                            for f in (source / "assets").rglob("*") if f.is_file())
            require(sorted(archive.namelist()) == sorted(expected), f"Unexpected files: {path.name}")
            require(not any(stat.S_ISLNK(f.external_attr >> 16) for f in archive.infolist()),
                    f"Link in {path.name}")
            require(json.loads(archive.read("manifest.json")) == manifest, f"Manifest: {path.name}")
            require(archive.read(dll).startswith(b"MZ") and archive.testzip() is None, f"Bad {dll}")
        archives[pack_id] = path
    require(set(directory.glob("*.tipclx")) == set(archives.values()), "Stale release archives")
    print(f"{target}: verified {len(archives)} separate archives; no pack DLLs in the host")
    return archives


def lifecycle(target, host, archives, home):
    command = [str(host)] if target == "wpf" else ["dotnet", str(host)]
    env = dict(os.environ, TIPCL_HOME=str(home), TIPCL_NO_GAMEDIR_SCAN="1")

    def run(*args, success=True):
        proc = subprocess.run([*command, *args], cwd=home, env=env, capture_output=True,
                              timeout=120, encoding="utf-8", errors="replace")
        require(proc.returncode == (0 if success else 1),
                f"{args}: exit {proc.returncode}\n{proc.stdout[-1500:]}\n{proc.stderr[-500:]}")
        return proc.stdout

    def check(installed, active):
        output = run("--extensions", "doctor")
        rows = [json.loads(line) for line in output.splitlines() if line.strip()]
        require(len(rows) == len(IDS) and {r["Id"] for r in rows} == IDS, "Runtime catalog mismatch")
        for row in rows:
            pack_id = row["Id"]
            require(row["Target"] == target and row["FileName"] == archives[pack_id].name
                    and row["Compatible"] and not row["Problem"]
                    and row["Installed"] == (pack_id in installed)
                    and row["Enabled"] == row["Active"] == (pack_id in active)
                    and not row["RestartRequired"], f"Unexpected state: {row}")

    sentinels = ("mcp_server.json", "phone_link.json", "ui_layout_v2.json", "timemachine/test",
                 "wallpapers/dynamic/test", "plugin-data/test/sentinel", ".minecraft/saves/test/level.dat")
    for relative in sentinels:
        path = home / relative
        path.parent.mkdir(exist_ok=True, parents=True)
        path.write_bytes(b'{"sentinel":true}')
    check(set(), set())
    damaged = home / "modified.tipclx"
    damaged.write_bytes(archives["tipcl.mcp"].read_bytes() + b"changed")
    run("--extensions", "install", str(damaged), success=False)
    check(set(), set())
    rows = [json.loads(line) for line in run("--extensions", "market").splitlines() if line.strip()]
    require({row["Id"] for row in rows} == IDS and all(
        row["Available"] and row["Compatible"] and not row["Connected"]
        and row["Publisher"] == "wfwwq/TipCL" for row in rows), "Marketplace unavailable")
    catalog = archives["tipcl.mcp"].parent / f"catalog-{target}.json"
    metadata = json.loads(catalog.read_text(encoding="utf-8"))
    if metadata["preview"]:
        prefix = "https://raw.githubusercontent.com/wfwwq/TipCL-market/extension-previews/sha256/"
        require(not metadata["releaseTag"] and all(
            row["Download"] == prefix + sha256(archives[row["Id"]].read_bytes()).hexdigest() + ".tipclx"
            for row in rows), "Preview source does not match the actual launcher pins")
    elif metadata["releaseTag"]:
        prefix = "https://github.com/wfwwq/TipCL/releases/download/" + metadata["releaseTag"] + "/"
        require(all(row["Download"] == prefix + archives[row["Id"]].name
                    for row in rows), "Release URLs do not match launcher metadata")
    else:
        require(all(row["Download"] is None for row in rows), "Unexpected online source")
    bad_catalog = home / "different.json"
    bad_catalog.write_bytes(catalog.read_bytes() + b" ")
    run("--extensions", "connect", str(bad_catalog), success=False)
    run("--extensions", "connect", str(catalog))
    check(set(), set())  # Selecting a catalog never installs or enables anything.
    for pack_id in archives:
        run("--extensions", "install", pack_id)
    run("--extensions", "disconnect")
    check(IDS, set())
    for pack_id in archives:
        run("--extensions", "enable", pack_id)
    check(IDS, IDS)
    if target == "avalonia":
        run("--ai-selftest")
    run("--extensions", "disable", "tipcl.mcp")
    check(IDS, IDS - {"tipcl.mcp"})
    for pack_id in archives:
        run("--extensions", "uninstall", pack_id)
    check(set(), set())
    for relative in sentinels:
        require((home / relative).read_bytes() == b'{"sentinel":true}', f"Modified {relative}")
    print(f"{target}: offline marketplace lifecycle, tamper rejection and user-data preservation passed")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=("avalonia", "wpf"))
    parser.add_argument("--artifacts-only", action="store_true",
                        help="Inspect the package set without running the host (cross-compilation).")
    args = parser.parse_args()
    host = ROOT / ("windos/src/TipCL/bin/Release/net48/TipCL.exe" if args.target == "wpf"
                   else "src/TipCL.App/bin/Release/net8.0/TipCL.App.dll")
    archives = verify_artifacts(args.target, host)
    if not args.artifacts_only:
        with TemporaryDirectory(prefix="tipcl-ext-") as temp:
            lifecycle(args.target, host, archives, Path(temp))


if __name__ == "__main__":
    main()
