#!/usr/bin/env python3
"""Read-only v1.4.0 distribution build: work only in the separate pinned app checkout."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory, NamedTemporaryFile
from zipfile import ZipFile

SOURCE = "2a957e2e6a53dd724633f7b8cc2d055f1649eb88"
TREE = "d28f0873911810eb35f05f1540724f0c9cb1de91"
REPO = "wfwwq/TipCL"
TAG = "v1.4.0"
VERSION = "1.0.1"  # Extension archive identity only; both launchers stay at 1.4.0.
OLD = {"tipcl." + name for name in ("devtools", "layout", "mcp", "phone-sync", "timemachine", "wallpaper")}
IDS = OLD | {"tipcl.instance-icons", "tipcl.simple-layout", "tipcl.timed-wallpaper"}
TARGETS = ("avalonia", "wpf")
URL = f"https://github.com/{REPO}/releases/download/{TAG}/"
CONVERTER = "TipCL-bedrock-converter-1.21.0.zip"
CONVERTER_SHA = "87444e8c4d571bdabae346785af06e8038e08086e76c3717b7c564624bfe55ef"
WINDOWS = {"TipCL-win-x64.zip", "TipCL-win-arm64.zip"}
MAC = {f"TipCL-osx-{arch}.{kind}" for arch in ("arm64", "x64") for kind in ("zip", "dmg")}
CLIENTS = WINDOWS | MAC | {"TipCL.exe", "TipCL-linux-x64.AppImage", "tipcl_1.4.0_amd64.deb"}


def check(value, message):
    if not value:
        raise ValueError(message)


def git(app, *args):
    return subprocess.check_output(["git", "-C", str(app), *args])


def source(app, stamped=False):
    check(git(app, "rev-parse", "HEAD", "HEAD^{tree}").decode().split() == [SOURCE, TREE],
          "Build must check out the exact reviewed app commit and tree")
    paths = {f"extensions/{key}/manifest.json" for key in IDS}
    check({p.relative_to(app).as_posix() for p in (app / "extensions").glob("*/manifest.json")} == paths,
          "Unexpected extension set")
    check(set(git(app, "diff", "--name-only", "HEAD").decode().splitlines()) == (paths if stamped else set()),
          "Unexpected source modifications")
    for path in sorted(paths):
        original = git(app, "show", "HEAD:" + path)
        if stamped:
            original = original.replace(b'"version": "1.0.0"', b'"version": "1.0.1"')
        check((app / path).read_bytes().replace(b"\r\n", b"\n") == original.replace(b"\r\n", b"\n"),
              "Unexpected manifest delta: " + path)


def stamp(app):
    source(app)
    for key in sorted(IDS):
        path = app / "extensions" / key / "manifest.json"
        data = path.read_bytes()
        old = b'"version": "1.0.0"'
        check(data.count(old) == 1, "Unexpected original package version")
        path.write_bytes(data.replace(old, b'"version": "1.0.1"'))
    source(app, stamped=True)


def filename(key, target):
    return f"{key}-{VERSION}-{target}.tipclx"


def catalog_name(target):
    return f"catalog-{SOURCE[:8]}-{target}.json"


def catalog(app, directory, target, public=True):
    check(target in TARGETS, "Wrong target")
    market = directory / (catalog_name(target) if public else f"catalog-{target}.json")
    data = market.read_bytes()
    check(0 < len(data) <= 256 * 1024, "Wrong catalog size")
    index = json.loads(data)
    packs = index.pop("packs")
    run = os.environ["GITHUB_RUN_ID"]
    check(run.isdigit() and index == dict(schema=1, target=target, repository=REPO, releaseTag=TAG,
                                          sourceCommit=SOURCE, runId=run, preview=False), "Wrong catalog provenance")
    check(len(packs) == len(IDS) and {p["id"] for p in packs} == IDS, "Wrong pack count or duplicate")
    pins = {}
    for row in packs:
        key = row["id"]
        folder = app / "extensions" / key
        manifest = json.loads((folder / "manifest.json").read_bytes())
        manifest["version"] = VERSION
        path = directory / filename(key, target)
        check(not path.is_symlink() and 0 < path.stat().st_size <= 64 * 1024**2, "Wrong pack: " + key)
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        expected = {k: manifest[k] for k in ("id", "version", "name", "nameEn", "description", "descriptionEn",
                                             "hostApi", "engines", "platforms", "capabilities")}
        check(row == dict(expected, file=path.name, size=path.stat().st_size, sha256=digest),
              "Wrong metadata, filename or content pin: " + key)
        with ZipFile(path) as z:
            dll = manifest["assembly"] + ".dll"
            assets = {p.relative_to(folder).as_posix() for p in (folder / "assets").rglob("*") if p.is_file()}
            check(sorted(z.namelist()) == sorted(assets | {"manifest.json", dll})
                  and all(x.external_attr >> 16 == 0o644 for x in z.infolist())
                  and json.loads(z.read("manifest.json")) == dict(manifest, target=target)
                  and z.read(dll).startswith(b"MZ") and z.testzip() is None, "Wrong archive: " + key)
        pins[key] = digest
    return market, pins


def export(app, target):
    source(app, stamped=True)
    directory = app / "dist/extensions" / target
    market, pins = catalog(app, directory, target, public=False)
    host = app / ("windos/src/TipCL/bin/Release/net48/TipCL.exe" if target == "wpf"
                  else "src/TipCL.Core/bin/Release/net8.0/TipCL.Core.dll")
    check(market.read_bytes() in host.read_bytes(), "Compiled host lacks the correct embedded catalog")
    out = Path("dist/export")
    out.mkdir(parents=True)
    shutil.copyfile(market, out / catalog_name(target))
    for key in pins:
        name = filename(key, target)
        shutil.copyfile(directory / name, out / name)
    if target == "wpf":
        shutil.copyfile(host, out / host.name)


def bind(app):
    stamp(app)
    market, pins = catalog(app, app / "dist/extensions/avalonia", "avalonia")
    out = app / "src/TipCL.Core/obj/Release"
    out.mkdir(exist_ok=True, parents=True)
    shutil.copyfile(market, out / "extension-market.json")
    (out / "extension-pins.json").write_bytes(json.dumps(pins, sort_keys=True, indent=2).encode())


def listings(rows, pins, target):
    check(len(rows) == len(IDS) and {i["Id"]: i["Sha256"] for i in rows} == pins,
          "Actual host pins do not match staged packs")
    for row in rows:
        name = filename(row["Id"], target)
        check(row["Target"] == target and row["Version"] == VERSION and row["FileName"] == name and
              row["Compatible"] and row["Available"] and not row["Connected"] and
              row["CatalogFile"] == f"catalog-{target}.json" and row["Download"] == URL + name,
              "Wrong official download URL or host metadata: " + row["Id"])


def probe(app, program, target="avalonia"):
    _, pins = catalog(app, app / "dist/extensions" / target, target, public=target != "wpf")
    with TemporaryDirectory() as temp:
        env = dict(os.environ, TIPCL_HOME=temp, TIPCL_NO_GAMEDIR_SCAN="1", APPIMAGE_EXTRACT_AND_RUN="1")
        raw = subprocess.check_output([str(Path(program).resolve()), "--extensions", "market"],
                                      cwd=temp, env=env, timeout=120).decode("utf-8", errors="replace")
        listings([json.loads(line) for line in raw.splitlines() if line], pins, target)


def macos(app):
    # Preserve the approved packaging script; only replace its six-pack binding
    # command in a temporary copy. The exact nine-pack pins were bound above.
    script = (app / "tools/package-macos.sh").read_text(encoding="utf-8")
    old = "    python3 -I tools/release-v14.py bind"
    check(script.count(old) == 1, "Unexpected macOS packaging recipe")
    with NamedTemporaryFile("w", suffix=".sh", dir=app / "tools", encoding="utf-8", delete=False) as file:
        file.write(script.replace(old, "    test -s src/TipCL.Core/obj/Release/extension-market.json"))
    try:
        subprocess.run(["bash", file.name, "osx-arm64", "osx-x64"], cwd=app,
                       env=dict(os.environ, TIPCL_USE_RELEASE_PINS=TAG), check=True)
    finally:
        Path(file.name).unlink()


def verify(app, directory):
    source(app)
    directory = Path(directory)
    names = CLIENTS | {CONVERTER}
    catalogs = {}
    for target in TARGETS:
        market, pins = catalog(app, directory, target)
        catalogs[target] = market.read_bytes()
        names.add(market.name)
        names.update(filename(key, target) for key in pins)
    check(len(names) == 30 and {p.name for p in directory.iterdir()} == names and
          all(p.is_file() and not p.is_symlink() and p.stat().st_size for p in directory.iterdir()),
          "Expected exactly 30 regular raw files and no sidecars or legacy names")
    check(hashlib.sha256((directory / CONVERTER).read_bytes()).hexdigest() == CONVERTER_SHA,
          "Converter not byte-identical to the approved component")
    check(catalogs["wpf"] in (directory / "TipCL.exe").read_bytes(), "Wrong WPF catalog")
    for name in WINDOWS | {m for m in MAC if m.endswith(".zip")}:
        with ZipFile(directory / name) as z:
            prefix = "" if name in WINDOWS else name[:-4] + ".app/Contents/MacOS/"
            check(prefix + ("TipCL.App.exe" if name in WINDOWS else "TipCL.App") in z.namelist()
                  and catalogs["avalonia"] in z.read(prefix + "TipCL.Core.dll")
                  and not any(x.lower().endswith(".jar") and "chunker" in x.lower() for x in z.namelist()),
                  "Wrong host or catalog: " + name)
    print("Verified 30 files; 18 distinct pinned 1.0.1 downloads, both embedded catalogs, no sidecars.")


if __name__ == "__main__":
    command, checkout, *args = sys.argv[1:]
    {"source": source, "stamp": stamp, "export": export, "bind": bind, "probe": probe,
     "macos": macos, "verify": verify}[command](Path(checkout).resolve(), *args)
