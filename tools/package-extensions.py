#!/usr/bin/env python3
"""Build a lean TipCL host and separately installable first-party packs.

The pack projects reference the host. Build them against a bootstrap host, pin the
resulting archives, then rebuild *only* the host. This avoids a circular MSBuild
dependency and never requires the person installing a pack to have an SDK.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from xml.etree import ElementTree
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
PACKS = ROOT / "extensions"


def build(project, bootstrap=False):
    command = ["dotnet", "build", str(project), "-c", "Release", "--nologo", "-v:q",
               "-m:1", "-nr:false", "-p:UseSharedCompilation=false"]
    if bootstrap:
        command.append("-p:TipCLBootstrap=true")
    subprocess.run(command, cwd=ROOT, check=True)


def write_entry(archive, name, content):
    # No absolute paths, local timestamps, executable bits or authoring-machine metadata.
    entry = ZipInfo(name)
    entry.create_system = 3
    entry.external_attr = 0o644 << 16
    archive.writestr(entry, content, compress_type=ZIP_DEFLATED, compresslevel=9)


def package(source, target, staging):
    manifest = json.loads((source / "manifest.json").read_text(encoding="utf-8"))
    pack_id = manifest["id"]
    assembly = manifest["assembly"]
    version = manifest["version"]
    if (not re.fullmatch(r"tipcl\.[a-z0-9-]+", pack_id) or pack_id != source.name
            or not re.fullmatch(r"TipCL\.[A-Za-z]+", assembly)
            or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version)):
        raise ValueError(f"Invalid first-party manifest: {source}")
    project = source / target / f"{assembly}.csproj"
    framework = "net48" if target == "wpf" else "net8.0"
    build(project, bootstrap=True)
    dll = project.parent / "bin" / "Release" / framework / f"{assembly}.dll"
    path = staging / f"{pack_id}-{version}-{target}.tipclx"
    manifest["target"] = target
    with ZipFile(path, "w") as archive:
        write_entry(archive, "manifest.json", json.dumps(manifest, ensure_ascii=False,
                                                        sort_keys=True).encode("utf-8"))
        write_entry(archive, dll.name, dll.read_bytes())
        # Explicit assets only. Never zip build output, NuGet dependencies or the launcher.
        for asset in sorted((source / "assets").rglob("*")):
            if asset.is_symlink():
                raise ValueError(f"Symlink is not an extension asset: {asset}")
            if asset.is_file():
                write_entry(archive, asset.relative_to(source).as_posix(), asset.read_bytes())
    if path.stat().st_size > 64 * 1024 * 1024:
        raise ValueError(f"{pack_id} exceeds the host's 64 MiB limit")
    return {
        **{key: manifest[key] for key in (
            "id", "version", "name", "nameEn", "description", "descriptionEn",
            "hostApi", "engines", "platforms", "capabilities")},
        "file": path.name, "size": path.stat().st_size,
        "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
    }


def preview_push(env):
    # These GitHub-supplied values identify the single opted-in preview build.
    # Do not infer the channel from a PR's head branch, a tag or a fork.
    return (env.get("GITHUB_ACTIONS") == "true"
            and env.get("GITHUB_REPOSITORY") == "wfwwq/TipCL"
            and env.get("GITHUB_EVENT_NAME") == "push"
            and env.get("GITHUB_REF") == "refs/heads/refactor/desktop-ui-followups"
            and re.fullmatch("[0-9a-f]{40}", env.get("GITHUB_SHA", "")) is not None
            and re.fullmatch("[1-9][0-9]{0,19}", env.get("GITHUB_RUN_ID", "")) is not None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=("avalonia", "wpf"))
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--release-tag", default="", help="Use assets from an explicit wfwwq/TipCL release tag")
    source.add_argument("--preview", action="store_true",
                        help="Allow pinned files on wfwwq/TipCL-market:extension-previews; never publishes files")
    args = parser.parse_args()
    target = args.target
    if args.release_tag and not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,95}", args.release_tag):
        parser.error("Use a simple nonempty release tag, not a URL or branch path")
    run = os.environ.get("GITHUB_RUN_ID", "")
    if os.environ.get("GITHUB_REPOSITORY") != "wfwwq/TipCL" or not re.fullmatch("[1-9][0-9]{0,19}", run):
        run = ""
    product = ElementTree.parse(ROOT / "src/TipCL.App/TipCL.App.csproj").findtext("PropertyGroup/Version")
    if args.release_tag and args.release_tag != "v" + product:
        parser.error("Release tag does not match the launcher version")
    # Only opt in for this reviewed post-1.4 preview. A tag or another branch cannot opt in implicitly.
    preview = args.preview or (product == "1.4.0" and not args.release_tag and preview_push(os.environ))
    host = (ROOT / "windos/src/TipCL/TipCL.csproj" if target == "wpf"
            else ROOT / "src/TipCL.App/TipCL.App.csproj")
    core = host.parent if target == "wpf" else ROOT / "src/TipCL.Core"
    pins = core / "obj/Release/extension-pins.json"
    out = ROOT / "dist/extensions" / target
    out.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=out.parent) as temp:
        staging = Path(temp)
        listings = [package(m.parent, target, staging)
                    for m in sorted(PACKS.glob("*/manifest.json"))]
        catalog = {item["id"]: item["sha256"] for item in listings}
        if not catalog or len(catalog) != len(listings):
            raise ValueError("No official extension manifests")
        pins.parent.mkdir(parents=True, exist_ok=True)
        draft = pins.with_suffix(".tmp")
        draft.write_text(json.dumps(catalog, sort_keys=True, indent=2), encoding="utf-8")
        draft.replace(pins)
        # The exact bytes distributed to users are embedded in the launcher too. The
        # catalog cannot grant trust to a different URL, binary, or build at runtime.
        market = {"schema": 1, "repository": "wfwwq/TipCL", "target": target, "runId": run,
                  "releaseTag": args.release_tag, "preview": preview, "packs": listings}
        if run and re.fullmatch("[0-9a-f]{40}", os.environ.get("GITHUB_SHA", "")):
            # A release activation commit is never the package source. The checkout is
            # explicitly pinned to the previously tested release candidate.
            market["sourceCommit"] = subprocess.check_output(
                ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
        data = (json.dumps(market, ensure_ascii=False, indent=2, sort_keys=True) + "\n").encode("utf-8")
        if len(data) > 256 * 1024:
            raise ValueError("Official market catalog exceeds 256 KiB")
        market_file = pins.with_name("extension-market.json")
        draft.write_bytes(data)
        draft.replace(market_file)
        public_catalog = staging / f"catalog-{target}.json"
        public_catalog.write_bytes(data)
        build(host)
        if target == "wpf":
            subprocess.run([sys.executable, "-I", str(ROOT / "tools/package-runtime.py"),
                            str(host.parent / "bin/Release/net48/TipCL.exe"),
                            "--wpf-zip", str(ROOT / "dist/TipCL-wpf.zip")], check=True)
        for archive in staging.glob("*.tipclx"):
            archive.replace(out / archive.name)
        public_catalog.replace(out / public_catalog.name)
        # Drop only obsolete package files previously generated by this tool.
        for old in out.glob(f"tipcl.*-*-{target}.tipclx"):
            if hashlib.sha256(old.read_bytes()).hexdigest() not in catalog.values():
                old.unlink()
    print(f"{len(catalog)} optional packs: {out}")
    print(f"Matching host: {host.parent / 'bin/Release'}")


if __name__ == "__main__":
    main()
