#!/usr/bin/env python3
"""Validate one TipCL v1.4.0 asset refresh. No release/tag/ref writes here.

The immutable production candidate includes the new material and one aggregate.
The aggregate ALSO covers all earlier packages, catalogs and build notes, whose public
names, asset IDs and bytes must remain untouched for old launchers.
"""
from hashlib import sha256
from importlib.util import module_from_spec, spec_from_file_location
import json
import os
from pathlib import Path
import re
import stat
import sys
from urllib.request import HTTPRedirectHandler, Request, build_opener
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
REPO = "wfwwq/TipCL"
TAG, RELEASE = "v1.4.0", 479231063
OLD = "697d8384b0b1895697b0b320c445f7eba8cb93a3"
PREVIOUS = "2a957e2e6a53dd724633f7b8cc2d055f1649eb88"
SOURCE = "7cb038e675d6c02a2a9e145e8b1973d580325160"
TREE = "9e177ea20e8b01d809b321cb77a56fabc801b379"
BRANCH = "refresh-compact"
WORKFLOW = ".github/workflows/rebuild-1.4.0.yml"
RUNS = {"windows-arm": 49045906948, "ci-windows": 49045907001, "macos": 49045906945,
        "ci": 49045906983, "extension-packs": 49045906906}
ORIGINAL_LOCK = "75e13271077b592e7e715998d14d33400728fadd58bd94446cf6fcefcc87b1df"
ORIGINAL_SUMS = "b923fe48e39b37739db529236fac92b3ce15dda48ff7c8e6ee1d6872590b6a25"
FEEDS = {"update.json": "db9fd9a1da3eb0a1c950822c0d701115f73aa6356f6403714b608cdf8cb38623",
         "update-linux.json": "35bb59ff36a89a97918088f1b1dd0d7110eb4d5b377e8f5e82e6e3e46c6c2c2d"}
SUMS, NOTES = "SHA256SUMS", "BUILD-7cb038e6.txt"
PACK_VERSION = "1.0.2"
WPF = "TipCL.exe"
STAGE = "v140-production-stage-"
URL = f"https://github.com/{REPO}/releases/download/{TAG}/"
API = f"https://api.github.com/repos/{REPO}/"


def check(ok, message):
    if not ok:
        raise RuntimeError(message)


def digest(b):
    return sha256(b).hexdigest()


def unique(pairs):
    obj = dict(pairs)
    check(len(obj) == len(pairs), "Repeated JSON property")
    return obj


def parse(b):
    return json.loads(b, object_pairs_hook=unique)


def lines(hashes):
    return "".join(f"{h}  {n}\n" for n, h in sorted(hashes.items())).encode()


def load_original():
    b = Path(__file__).with_name("refresh140-original.json").read_bytes()
    check(digest(b) == ORIGINAL_LOCK, "Original asset IDs, sizes or hashes changed")
    entries = parse(b)
    check(len(entries) == 46 and entries[SUMS][2] == ORIGINAL_SUMS
          and digest(lines({n: v[2] for n, v in entries.items() if n != SUMS})) == ORIGINAL_SUMS,
          "Not the historical v1.4.0 inventory")
    return entries


ORIGINAL = load_original()
spec = spec_from_file_location("v14", Path(__file__).with_name("release-v14.py"))
check(digest(Path(spec.origin).read_bytes()) == "115ec5f263ecc32fa9cf7ce40c05b07bbdccf1dacef33a11172e76a457e2a400",
      "Historical component verifier changed")
v14 = module_from_spec(spec)
spec.loader.exec_module(v14)  # Only pure constants, component checks and stream hash are reused.
sha = v14.sha
COMPONENT = v14.CONVERTER
CLIENTS = (v14.SINGLE | v14.MAC) - {COMPONENT}
SIDECARS = {n for n in ORIGINAL if n.endswith(".sha256")}
HISTORICAL = set(ORIGINAL) - CLIENTS - SIDECARS - {SUMS, COMPONENT}
KEEP = HISTORICAL | {COMPONENT}
TARGETS = ("avalonia", "wpf")
IDS = v14.PACKS | {"tipcl.instance-icons", "tipcl.timed-wallpaper", "tipcl.simple-layout"}
CATALOG = {t: f"catalog-{SOURCE[:8]}-{t}.json" for t in TARGETS}
PACKS = {f"{i}-{PACK_VERSION}-{t}.tipclx" for i in IDS for t in TARGETS}
RAW = CLIENTS | {COMPONENT} | set(CATALOG.values()) | PACKS
STAGED = RAW | {NOTES, SUMS}
FINAL = STAGED | HISTORICAL
check((len(CLIENTS), len(SIDECARS), len(HISTORICAL), len(RAW), len(STAGED), len(FINAL))
      == (9, 0, 35, 30, 32, 67) and not any(n.endswith(".sha256") for n in FINAL), "Ambiguous asset policy")


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        raise RuntimeError("API redirect refused")


def api(path):
    check(re.fullmatch(r"[A-Za-z0-9_.?=&/-]+", path), "Unsafe API path")
    headers = {"Accept": "application/vnd.github+json", "Cache-Control": "no-cache"}
    if os.getenv("GH_TOKEN"):
        headers["Authorization"] = "Bearer " + os.environ["GH_TOKEN"]
    with build_opener(NoRedirect).open(Request(API + path, headers=headers), timeout=60) as response:
        return parse(response.read(4_000_000))


def check_run(row, path, commit, branch, run):
    check(row["path"] == path and row["id"] == run and row["head_sha"] == commit
          and row["head_branch"] == branch and row["event"] == "push"
          and row["repository"]["full_name"] == row["head_repository"]["full_name"] == REPO
          and row["status"] == "completed" and row["conclusion"] == "success", "Gate failed: " + path)


def refs():
    for name, want in (("heads/main", SOURCE), ("tags/" + TAG, OLD)):
        obj = api("git/ref/" + name)["object"]
        check(obj["type"] == "commit" and obj["sha"] == want, f"{name} moved")
    check(api("releases/latest")["id"] == RELEASE, "Stable release changed")


def main_gates():
    refs()
    check(api("git/commits/" + SOURCE)["tree"]["sha"] == TREE, "Production tree changed")
    for name, run in RUNS.items():
        check_run(api(f"actions/runs/{run}"), f".github/workflows/{name}.yml", SOURCE, "main", run)
    for name, expected in FEEDS.items():
        check(sha(ROOT / name) == expected, "Feed changed: " + name)


def inventory(data):
    check(data["id"] == RELEASE and data["tag_name"] == TAG and data["target_commitish"] == OLD
          and data["draft"] is False and data["prerelease"] is False and data["immutable"] is False
          and data["published_at"] == "2026-12-12T06:44:59Z", "Target release changed")
    files = {}
    ids = set()
    for item in data["assets"]:
        name = item["name"]
        check(name not in files and item["id"] not in ids and item["state"] == "uploaded"
              and item["browser_download_url"] == URL + name
              and re.fullmatch("sha256:[0-9a-f]{64}", item.get("digest") or ""), "Ambiguous release asset")
        files[name] = [item["id"], item["size"], item["digest"][7:]]
        ids.add(item["id"])
    return files


def release():
    return inventory(api(f"releases/{RELEASE}"))


def files(directory, names):
    check(directory.is_dir() and not directory.is_symlink(), "Invalid asset directory")
    items = list(directory.iterdir())
    check({p.name for p in items} == names, "Unrecognized inventory: " + str({p.name for p in items} ^ names))
    check(all(not p.is_symlink() and p.is_file() and 0 < p.stat().st_size <= 150 * 1024**2
              for p in items), "Link, empty, oversized or nonregular file")
    return {p.name: [p.stat().st_size, sha(p)] for p in items}


def check_original(directory):
    check(files(directory, set(ORIGINAL)) == {k: v[1:] for k, v in ORIGINAL.items()},
          "Not all 46 original bytes match")
    v14.verify_converter(directory / COMPONENT)
    for t in TARGETS:
        for revision, version, ids, name in (
                (OLD, "1.0.0", v14.PACKS, f"catalog-{t}.json"),
                (PREVIOUS, "1.0.1", IDS, f"catalog-{PREVIOUS[:8]}-{t}.json")):
            catalog = parse((directory / name).read_bytes())
            packs = catalog["packs"]
            check(catalog["target"] == t and catalog["sourceCommit"] == revision
                  and catalog["releaseTag"] == TAG and catalog["preview"] is False
                  and len(packs) == len(ids) and {p["id"] for p in packs} == ids,
                  "Legacy catalog provenance")
            for row in packs:
                name = f"{row['id']}-{version}-{t}.tipclx"
                check(row["file"] == name and row["version"] == version
                      and ORIGINAL[name][1:] == [row["size"], row["sha256"]], "Legacy pin changed")


def check_packs(directory, target, run, rows):
    data = (directory / CATALOG[target]).read_bytes()
    doc = parse(data)
    entries = doc.pop("packs")
    check(doc == dict(schema=1, repository=REPO, target=target, sourceCommit=SOURCE, runId=str(run),
                      releaseTag=TAG, preview=False) and doc["preview"] is False
          and len(entries) == 9 and {r["id"] for r in entries} == IDS, "Invalid catalog / source")
    pins = {}
    for row in entries:
        ident = row["id"]
        source = ROOT / "extensions" / ident
        manifest = parse((source / "manifest.json").read_bytes())
        check(manifest["id"] == ident and manifest["version"] == "1.0.0"
              and manifest["engines"]["tipcl"] == ">=1.4.0 <2.0.0", "Unexpected source metadata")
        manifest.update(version=PACK_VERSION, target=target)
        name = f"{ident}-{PACK_VERSION}-{target}.tipclx"
        size, pin = rows[name]
        fields = ("id", "version", "name", "nameEn", "description", "descriptionEn",
                  "hostApi", "engines", "platforms", "capabilities")
        check(row == dict({k: manifest[k] for k in fields}, file=name, size=size, sha256=pin)
              and size <= 64 * 1024**2, "Unpinned package: " + name)
        assembly = manifest["assembly"] + ".dll"
        assets = {p.relative_to(source).as_posix(): p for p in (source / "assets").rglob("*") if p.is_file()}
        with ZipFile(directory / name) as z:
            check(sorted(z.namelist()) == sorted({"manifest.json", assembly} | assets.keys())
                  and all(i.file_size <= 64 * 1024**2 and not stat.S_ISLNK(i.external_attr >> 16)
                          for i in z.infolist()), "Unexpected package entry")
            check(parse(z.read("manifest.json")) == manifest and z.read(assembly).startswith(b"MZ")
                  and all(z.read(k) == p.read_bytes() for k, p in assets.items()), "Manifest or asset changed")
        pins[ident] = pin
    return data, json.dumps(pins, sort_keys=True, indent=2).encode()


def check_clients(directory, catalogs):
    def embedded(host, target):
        market, pins = catalogs[target]
        check(market in host and (pins in host or pins.replace(b"\n", b"\r\n") in host), "Missing embedded " + target + " pins / catalog")

    wpf = (directory / WPF).read_bytes()
    check(wpf.startswith(b"MZ"), "Invalid WPF client")
    embedded(wpf, "wpf")
    for name in v14.WINDOWS | {n for n in v14.MAC if n.endswith(".zip")}:
        with ZipFile(directory / name) as z:
            names = z.namelist()
            check(len(names) == len(set(names)) and not any(
                ".." in n.split("/") or n.startswith("/") or "\\" in n or n.lower().endswith((".tipclx", ".jar"))
                for n in names), "Unexpected host archive contents")
            win = name in v14.WINDOWS
            prefix = "" if win else name[:-4] + ".app/Contents/MacOS/"
            exe = z.read(prefix + ("TipCL.App.exe" if win else "TipCL.App"))
            if win:
                offset = int.from_bytes(exe[60:64], "little")
                machine = b"\x64\x86" if "x64" in name else b"\x64\xaa"
                check(exe[:2] == b"MZ" and exe[offset:offset+6] == b"PE\0\0" + machine, "Windows RID")
            else:
                cpu = 0x01000007 if "x64" in name else 0x0100000c
                check(exe[:4] == b"\xcf\xfa\xed\xfe" and int.from_bytes(exe[4:8], "little") == cpu, "macOS RID")
            embedded(z.read(prefix + "TipCL.Core.dll"), "avalonia")
    # The native build jobs separately mount/probe the packaged clients.
    for name in v14.MAC:
        if name.endswith(".dmg"):
            with (directory / name).open("rb") as f:
                f.seek(-512, os.SEEK_END)
                check(f.read(4) == b"koly", "Invalid macOS disk image")
    with (directory / "TipCL-linux-x64.AppImage").open("rb") as f:
        head = f.read(11)
        check(head[:4] == b"\x7fELF" and head[8:] == b"AI\x02", "Invalid Linux AppImage")
    with (directory / "tipcl_1.4.0_amd64.deb").open("rb") as f:
        check(f.read(21) == b"!<arch>\ndebian-binary", "Invalid Debian archive")


def build_notes(run, tooling):
    return f"""TipCL 1.4.0 | 同版本附件更新 / same-version rebuild

本次九扩展启动器由以下已测试源码构建，应用版本不变：
https://github.com/{REPO}/tree/{SOURCE}
Source tree: {TREE}
原标签 {TAG} 与 GitHub 自动生成的源码包仍指向旧版六扩展代码：
https://github.com/{REPO}/tree/{OLD}
Packaging tooling: https://github.com/{REPO}/tree/{tooling}
Build: https://github.com/{REPO}/actions/runs/{run}

已安装 1.4.0 不会自动升级，请手动下载对应平台的新版启动器。
本次扩展包版本为 {PACK_VERSION}（不是启动器版本），默认不启用。旧版 1.0.0、1.0.1 文件及目录保留给旧启动器，不可混用。
离线安装请先断开旧目录，再选 {CATALOG["avalonia"]}（跨平台版）或
{CATALOG["wpf"]}（传统 Windows 版），与对应平台 {PACK_VERSION} 扩展包放在同一目录。
旧设置保留，替换的扩展需要重新启用。若并行使用新旧客户端，请分别设置 TIPCL_HOME。

The release tag still denotes the original source; refreshed launchers use the source commit above.
Only package metadata is stamped {PACK_VERSION}; the application remains 1.4.0. Re-download manually.
Use the build-specific catalog above with its matching {PACK_VERSION} packs and disconnect any older catalog.
Reinstall and explicitly enable updated packs. Use separate TIPCL_HOME folders for side-by-side use.
SHA256SUMS covers all other published assets, including the preserved 1.0.0 and 1.0.1 catalogs and files.
""".encode()


def aggregate(rows):
    check(rows.keys() == STAGED - {SUMS}, "Wrong stage set")
    hashes = {n: v[1] for n, v in rows.items()}
    hashes.update({n: ORIGINAL[n][2] for n in HISTORICAL})
    check(hashes.keys() == FINAL - {SUMS}, "Incomplete checksum set")
    return lines(hashes)


def verify(directory, run, tooling, create=False):
    check(re.fullmatch("[1-9][0-9]{0,19}", str(run)) and re.fullmatch("[a-f0-9]{40}", tooling),
          "Invalid workflow provenance")
    rows = files(directory, RAW if create else STAGED)
    check(rows[COMPONENT] == ORIGINAL[COMPONENT][1:], "Optional converter changed")
    v14.verify_converter(directory / COMPONENT)
    check(all(rows[n][1] != ORIGINAL[n][2] for n in CLIENTS), "An old host slipped into the refresh")
    catalogs = {t: check_packs(directory, t, run, rows) for t in TARGETS}
    check_clients(directory, catalogs)
    notes = build_notes(run, tooling)
    rows[NOTES] = [len(notes), digest(notes)]
    sums = aggregate({k: v for k, v in rows.items() if k != SUMS})
    if create:
        for name, b in ((NOTES, notes), (SUMS, sums)):
            with (directory / name).open("xb") as out:
                out.write(b)
    check((directory / NOTES).read_bytes() == notes and (directory / SUMS).read_bytes() == sums,
          "Wrong public provenance or aggregate")
    rows[SUMS] = [len(sums), digest(sums)]
    return rows


def prepare(directory):
    env = os.environ
    check(env["GITHUB_REPOSITORY"] == REPO and env["GITHUB_EVENT_NAME"] == "push"
          and env["GITHUB_REF"] == "refs/heads/" + BRANCH
          and env["GITHUB_SHA"] == v14.head(), "Not an official preparation push")
    main_gates()
    check(release() == ORIGINAL, "Original release changed before preparation")
    rows = verify(directory, env["GITHUB_RUN_ID"], env["GITHUB_SHA"], create=True)
    with open(env["GITHUB_OUTPUT"], "a", encoding="utf-8") as f:
        print("name=" + STAGE + rows[SUMS][1], file=f)
    print("Read-only verified build: 32 staged files, 35 prior files plus unchanged converter, 66 checksums.")
    print("Future WPF SHA-256 (not active):", rows[WPF][1])


if __name__ == "__main__":
    args = sys.argv[1:]
    if len(args) == 2 and args[0] == "prepare":
        prepare(Path(args[1]))
    elif len(args) == 2 and args[0] == "original":
        check_original(Path(args[1]))
        print("Original v1.4.0: all 46 asset hashes and 30 legacy package pins match.")
    elif len(args) == 4 and args[0] == "verify":
        print(STAGE + verify(Path(args[1]), args[2], args[3])[SUMS][1])
    else:
        raise SystemExit("prepare DIR | original DIR | verify DIR RUN_ID TOOLING_COMMIT")
