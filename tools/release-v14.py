#!/usr/bin/env python3
"""One-release guard. Only a reviewed, successful main *push* can supply public bytes."""
import hashlib
from io import BytesIO
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
DIST = ROOT / "dist"
REPO = "wfwwq/TipCL"
TAG = "v1.4.0"
MARKER = ".github/releases/v1.4.0.ready"
WORKFLOW = ".github/workflows/release-1.4.0.yml"
REQUIRED = {f".github/workflows/{name}.yml" for name in (
    "ci", "ci-windows", "macos", "windows-arm", "extension-packs"
)} | {WORKFLOW}
PACKS = {"tipcl." + name for name in ("devtools", "layout", "mcp", "phone-sync", "timemachine", "wallpaper")}
TARGETS = ("avalonia", "wpf")
WINDOWS = {"TipCL-win-x64.zip", "TipCL-win-arm64.zip"}
MAC = {f"TipCL-osx-{arch}.{kind}" for arch in ("x64", "arm64") for kind in ("zip", "dmg")}
LINUX = {"TipCL-linux-x64.AppImage", "tipcl_1.4.0_amd64.deb"}
CONVERTER = "TipCL-bedrock-converter-1.21.0.zip"
CONVERTER_JAR = "chunker-cli-1.21.0.jar"
CONVERTER_HASH = "63148e587f5ee5a2ca7ebae1079b235c82ae4d1eff8f7a8a8a3398332513dda6"
CONVERTER_REV = "50aaf6d82e8b68929279161b790d95fdddfe0a40"
CONVERTER_SIZE = 31883497
SINGLE = WINDOWS | LINUX | {"TipCL.exe", CONVERTER}
ASSET_COUNT = 32  # 6 clients/components + 6 sidecars, 4 macOS files + 1 list, 12 packs + 2 catalogs, SHA256SUMS
BUNDLE = DIST / "bundle"


def check(value, message):
    if not value:
        raise RuntimeError(message)


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT)


def head():
    return git("rev-parse", "HEAD").decode().strip()


def sha(path):
    with path.open("rb") as f:
        digest = hashlib.sha256()
        while block := f.read(1024 * 1024):
            digest.update(block)
        return digest.hexdigest()


def candidate(ref, event, current, proof):
    """A regular merge always builds only. The activation commit must add exactly one blob."""
    check(re.fullmatch("[a-f0-9]{40}", current), "Invalid revision")
    check(ref in ("refs/heads/main", "refs/heads/release/v1.4.0-rc"), "Wrong branch")
    if event == "workflow_dispatch":
        check(ref == "refs/heads/main" and proof["inputs"]["candidate_sha"] == current,
              "Dispatch must specify the exact main SHA")
        check(not (ROOT / MARKER).exists(), "An activation marker already exists")
        return current, True
    check(event == "push", "Unsupported event")
    check(not (ROOT / MARKER).is_symlink(), "A marker cannot be a symlink")
    if not (ROOT / MARKER).exists():
        return current, False
    check(ref == "refs/heads/main" and proof["forced"] is False and proof["created"] is False,
          "Only a non-forced main push can activate a release")
    parent = proof["before"]
    check(git("rev-list", "--parents", "-1", current).decode().split() == [current, parent],
          "Requires a single parent matching the previous main tip")
    change = git("diff-tree", "--no-commit-id", "-r", "--no-renames", "--name-status", parent, current)
    check(change == f"A\t{MARKER}\n".encode(), "Activation must only add the marker")
    check(git("ls-tree", current, "--", MARKER).startswith(b"100644 blob "), "Not a plain marker")
    check(git("show", current + ":" + MARKER) == (parent + "\n").encode(), "Wrong candidate marker")
    return parent, True


def gh(*args):
    return subprocess.check_output(["gh", *args], cwd=ROOT, text=True)


def api(path):
    return json.loads(gh("api", f"repos/{REPO}/{path}"))


def select_run(response, source):
    check(response["total_count"] <= 100, "Too many ambiguous runs")
    rows = [r for r in response["workflow_runs"]
            if r["head_sha"] == source and r["head_branch"] == "main" and r["event"] == "push"
            and r["repository"]["full_name"] == REPO]
    runs = {}
    for path in REQUIRED:
        matches = [r for r in rows if r["path"] == path]
        check(len(matches) == 1, "Missing or ambiguous main push: " + path)
        run = matches[0]
        check(run["status"] == "completed" and run["conclusion"] == "success", "CI not green: " + path)
        runs[path] = run["id"]
    return str(runs[WORKFLOW])


def deployment(source, event_sha, draft=None):
    check(api("git/ref/heads/main")["object"]["sha"] == event_sha, "main advanced")
    check(not any(r["ref"] == "refs/tags/" + TAG for r in api("git/matching-refs/tags/" + TAG)),
          "Release tag already exists; never overwrite it")
    check(api("releases/latest")["tag_name"] == "v1.3.0", "Unexpected current stable release")
    releases = api("releases?per_page=100")
    check(len(releases) < 100, "Refuse an incomplete release inventory")
    same = [r["id"] for r in releases if r["tag_name"] == TAG]
    check(same == ([] if draft is None else [draft]), "Conflicting release or draft")
    run = select_run(api("actions/runs?event=push&head_sha=" + source + "&per_page=100"), source)
    payload = api("actions/runs/" + run + "/artifacts?per_page=100")
    matches = [a for a in payload["artifacts"] if re.fullmatch("v140-verified-[a-f0-9]{64}", a["name"])]
    check(payload["total_count"] <= 100 and len(matches) == 1 and not matches[0]["expired"],
          "Missing / duplicate / expired verified release bundle")
    return run, matches[0]["name"]


def validate_source():
    for project in ("src/TipCL.App/TipCL.App.csproj", "src/TipCL.Core/TipCL.Core.csproj",
                    "windos/src/TipCL/TipCL.csproj"):
        version = ElementTree.parse(ROOT / project).findtext("PropertyGroup/Version")
        check(version == TAG[1:], "Wrong version: " + project)
    for path in ("update.json", "update-linux.json"):
        check(json.loads((ROOT / path).read_bytes())["version"] == "1.3.0", "Updater switched prematurely")


def gate():
    check(os.environ["GITHUB_REPOSITORY"] == REPO and os.environ["GITHUB_SHA"] == head(),
          "Not the official event checkout")
    validate_source()
    source, active = candidate(os.environ["GITHUB_REF"], os.environ["GITHUB_EVENT_NAME"], head(),
                               json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_bytes()))
    run, name = deployment(source, head()) if active else (os.environ["GITHUB_RUN_ID"], "")
    check(run.isdecimal(), "Invalid run ID")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as f:
        print(f"source={source}\npublish={str(active).lower()}\nrun={run}\nname={name}", file=f)


def catalog(directory, target, run):
    file = directory / f"catalog-{target}.json"
    index = json.loads(file.read_bytes())
    check(index["repository"] == REPO and index["target"] == target and index["schema"] == 1
          and index["sourceCommit"] == head() and index["runId"] == run
          and index["releaseTag"] == TAG and index["preview"] is False, "Wrong catalog provenance")
    check(len(index["packs"]) == 6 and {p["id"] for p in index["packs"]} == PACKS, "Wrong pack set")
    pins = {}
    for row in index["packs"]:
        key = row["id"]
        source = ROOT / "extensions" / key
        meta = json.loads((source / "manifest.json").read_bytes())
        check(meta["engines"]["tipcl"] == ">=1.4.0 <2.0.0", "Wrong minimum version")
        name = f"{key}-{meta['version']}-{target}.tipclx"
        path = directory / name
        check(row["file"] == name and path.stat().st_size == row["size"] <= 64 * 1024**2
              and sha(path) == row["sha256"], "Wrong pin: " + key)
        with ZipFile(path) as z:
            check(json.loads(z.read("manifest.json")) == dict(meta, target=target)
                  and z.testzip() is None, "Damaged extension: " + key)
        pins[key] = row["sha256"]
    return file, pins


def bind():
    """All Avalonia clients must use one byte-identical managed extension set."""
    market, pins = catalog(DIST / "extensions/avalonia", "avalonia", os.environ["GITHUB_RUN_ID"])
    out = ROOT / "src/TipCL.Core/obj/Release"
    out.mkdir(exist_ok=True, parents=True)
    shutil.copyfile(market, out / "extension-market.json")
    (out / "extension-pins.json").write_bytes(json.dumps(pins, sort_keys=True, indent=2).encode())


def probe(program):
    market, pins = catalog(DIST / "extensions/avalonia", "avalonia", os.environ["GITHUB_RUN_ID"])
    with TemporaryDirectory() as temp:
        env = dict(os.environ, TIPCL_HOME=temp, TIPCL_NO_GAMEDIR_SCAN="1", APPIMAGE_EXTRACT_AND_RUN="1")
        rows = subprocess.check_output([str(Path(program).resolve()), "--extensions", "market"],
                                       cwd=temp, env=env, timeout=120).decode("utf-8", errors="replace")
        listings = [json.loads(line) for line in rows.splitlines() if line]
        check(len(listings) == 6 and {i["Id"]: i["Sha256"] for i in listings} == pins,
              "Actual host does not carry the canonical release pins")
        urls = {p["id"]: f"https://github.com/{REPO}/releases/download/{TAG}/" + p["file"]
                for p in json.loads(market.read_bytes())["packs"]}
        check(all(i["Compatible"] and i["Available"] and not i["Connected"]
                  and i["Download"] == urls[i["Id"]] for i in listings), "Not the release marketplace")


def lines(names):
    return "".join(f"{sha(BUNDLE / name)}  {name}\n" for name in sorted(names))


def verify_converter(path):
    """Check the exact engine and license inventory; do not execute or extract the component."""
    directory = "tools/bedrock-converter/"
    notices = {"Chunker-MIT.txt", "THIRD-PARTY.txt"}
    expected = notices | {"Apache-2.0.txt", "engine.json", CONVERTER_JAR}
    with ZipFile(path) as z:
        check(len(z.infolist()) == len(expected) and set(z.namelist()) == {directory + k for k in expected},
              "Unexpected converter inventory")
        for entry in z.infolist():
            check(entry.external_attr >> 16 == 0o100644 and entry.compress_type == 0
                  and 0 < entry.file_size <= (CONVERTER_SIZE if entry.filename == directory + CONVERTER_JAR else 65536),
                  "Invalid converter entry")
        jar = z.read(directory + CONVERTER_JAR)
        check(len(jar) == CONVERTER_SIZE and hashlib.sha256(jar).hexdigest() == CONVERTER_HASH,
              "Wrong converter JAR")
        for name in notices:
            check(z.read(directory + name) == (ROOT / "tools/bedrock-notices" / name).read_bytes(),
                  "Wrong converter notice")
        with ZipFile(BytesIO(jar)) as engine:
            check(z.read(directory + "Apache-2.0.txt") == engine.read("META-INF/LICENSE"), "Wrong Apache license")
        info = json.loads(z.read(directory + "engine.json"))
        check(info == dict(adapter="tipcl-bedrock-worker", version="1.21.0", sourceRevision=CONVERTER_REV,
                           file=CONVERTER_JAR, sha256=CONVERTER_HASH, targetVersion="1.21.10", javaMinimum=17,
                           url="https://github.com/HiveGamesOSS/Chunker/releases/download/1.21.0/" + CONVERTER_JAR),
              "Wrong converter metadata")


def inventory(run, create=False):
    verify_converter(BUNDLE / CONVERTER)
    names = SINGLE | MAC
    for target in TARGETS:
        file, _ = catalog(BUNDLE, target, run)
        names.add(file.name)
        names.update(item["file"] for item in json.loads(file.read_bytes())["packs"])
    for path in BUNDLE.iterdir():
        check(path.is_file() and not path.is_symlink() and path.stat().st_size > 0, "Invalid bundle entry")
    for name in WINDOWS | {name for name in MAC if name.endswith(".zip")}:
        with ZipFile(BUNDLE / name) as z:
            check(not any(part.lower().endswith(".jar") and "chunker" in part.lower() for part in z.namelist()),
                  "An optional converter was bundled into a base client")
            prefix = "" if name in WINDOWS else name[:-4] + ".app/Contents/MacOS/"
            check((prefix + "TipCL.App" + (".exe" if name in WINDOWS else "")) in z.namelist(),
                  "Missing client in " + name)
            check((BUNDLE / "catalog-avalonia.json").read_bytes() in z.read(prefix + "TipCL.Core.dll"),
                  "Host did not embed the canonical catalog: " + name)
    check((BUNDLE / "catalog-wpf.json").read_bytes() in (BUNDLE / "TipCL.exe").read_bytes(),
          "Wrong WPF catalog")
    checks = {name + ".sha256": sha(BUNDLE / name) + "\n" for name in SINGLE}
    checks["TipCL-macos.sha256"] = lines(MAC)
    if create:
        check({p.name for p in BUNDLE.iterdir()} == names, "Unexpected raw artifacts")
        for name, value in checks.items():
            (BUNDLE / name).write_bytes(value.encode())
    names.update(checks)
    checks["SHA256SUMS"] = lines(names)
    if create:
        (BUNDLE / "SHA256SUMS").write_bytes(checks["SHA256SUMS"].encode())
    names.add("SHA256SUMS")
    check(len(names) == ASSET_COUNT and {p.name for p in BUNDLE.iterdir()} == names, "Unexpected asset set")
    check(all((BUNDLE / k).read_bytes() == v.encode() for k, v in checks.items()), "Invalid checksum file")
    return "v140-verified-" + sha(BUNDLE / "SHA256SUMS")


def inspect_release(data, source, draft):
    check(data["tag_name"] == TAG and data["target_commitish"] == source
          and data["draft"] is draft and data["prerelease"] is False, "Unexpected release target")
    actual = {a["name"]: (a["size"], a["digest"], a["state"]) for a in data["assets"]}
    expected = {f.name: (f.stat().st_size, "sha256:" + sha(f), "uploaded") for f in BUNDLE.iterdir()}
    check(len(actual) == len(data["assets"]) == ASSET_COUNT and actual == expected,
          "GitHub asset digest or inventory mismatch")


def publish():
    source = head()
    check(os.environ["GITHUB_REPOSITORY"] == REPO and os.environ["GITHUB_REF"] == "refs/heads/main"
          and os.environ["V140_SOURCE"] == source, "Unreviewed checkout")
    validate_source()
    event_sha = os.environ["GITHUB_SHA"]
    run, name = deployment(source, event_sha)
    check(name == os.environ["V140_BUNDLE"] == inventory(run), "Different main build")
    # Never replace an existing asset, tag or draft. A failed draft requires operator review.
    draft = json.loads(gh("api", "--method", "POST", f"repos/{REPO}/releases", "-f", "tag_name=" + TAG,
                          "-f", "target_commitish=" + source, "-f", "name=TipCL 1.4.0",
                          "-F", "body=@docs/releases/v1.4.0.md", "-F", "draft=true"))
    check(draft["draft"] and draft["target_commitish"] == source and not draft["assets"],
          "Unexpected draft")
    gh("release", "upload", TAG, *sorted(str(p) for p in BUNDLE.iterdir()), "--repo", REPO)
    path = "releases/" + str(draft["id"])
    inspect_release(api(path), source, True)
    check(deployment(source, event_sha, draft["id"]) == (run, name), "Deployment changed")
    gh("api", "--method", "PATCH", f"repos/{REPO}/{path}", "-F", "draft=false", "-f", "make_latest=true")
    inspect_release(api(path), source, False)
    check(api("git/ref/tags/" + TAG)["object"]["sha"] == source, "Published tag not at approved source")


if __name__ == "__main__":
    action = sys.argv[1]
    if action == "gate":
        gate()
    elif action == "bind":
        bind()
    elif action == "probe":
        probe(sys.argv[2])
    elif action == "assemble":
        result = inventory(os.environ["GITHUB_RUN_ID"], create=True)
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print("name=" + result, file=output)
    elif action == "publish":
        publish()
    else:
        raise ValueError("Unknown action")
