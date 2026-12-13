#!/usr/bin/env python3
"""Single-target, compensating asset exchange. Never modifies Git, tags, or release metadata.

Only the specific release/IDs in refresh140-original.json, the fixed successful
staging run, an independent verified original backup and a separate exact
owner push can authorize the privileged operation. See refresh140-operations.md.
"""
from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
import importlib.util
import json
import os
from pathlib import Path
import re
import secrets
import signal
import stat
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from zipfile import ZipFile

spec = importlib.util.spec_from_file_location("checked", Path(__file__).with_name("refresh140.py"))
r = importlib.util.module_from_spec(spec)
spec.loader.exec_module(r)
check = r.check
STAGING = "db32cc1a67dd5ce5a75f7952e85928fa54730279"
STAGING_TREE = "6588b4639073e1490d11aad5efc5cdddec32a8a8"
BUILD = 49046725347
ACTOR_ID = 336064844
REPO_ID = 1431953312
MARKER = ".github/releases/v1.4.0-refresh.approved.json"
WORKFLOW = ".github/workflows/apply-1.4.0.yml"
CONTROLLER = {WORKFLOW, "tools/refresh140-swap.py", "tools/test-refresh140-swap.py",
              "tools/refresh140-operations.md"}
DIST = r.ROOT / "dist/swap"
STAGE, BACKUP = DIST / "new", DIST / "original"
ADDED = r.STAGED - set(r.ORIGINAL)
OVERWRITE = r.CLIENTS | {r.SUMS}
FRESH = ADDED | OVERWRITE
LOCKED = r.KEEP
CONTROL = {"release": r.RELEASE, "tag": r.TAG, "tagCommit": r.OLD, "source": r.SOURCE,
           "staging": STAGING, "run": BUILD, "originalSums": r.ORIGINAL_SUMS,
           "action": "replace-assets-keep-tag-and-legacy-pins",
           "artifact": 16648080624, "bytes": 400921781,
           "archiveSha256": "582a1804e1fe1f82a9edf6ce17a9a15131f68ea0a10d11cdea50445b65dccc57",
           "sums": "f080001925dc965014cd5e04cc5a72261f616dcb861b98f26d203905754d9cab",
           "wpf": "911cc810272779af00aa5f32ffd422be041bc69b81978b5eaca2f33b59dfd8e5"}
HASH = re.compile("[a-f0-9]{64}")
PROD = "refs/heads/" + r.BRANCH


def approval(raw, parent):
    p = r.parse(raw)
    check(set(p) == set(CONTROL) | {"parent"}
          and all(p[k] == v for k, v in CONTROL.items()) and p["parent"] == parent
          and re.fullmatch("[a-f0-9]{40}", parent)
          and type(p["artifact"]) is int and 0 < p["artifact"] < 10**19
          and type(p["bytes"]) is int and 320_000_000 < p["bytes"] < 550_000_000
          and all(HASH.fullmatch(p[k]) and len(set(p[k])) > 2 for k in ("archiveSha256", "sums", "wpf"))
          and p["sums"] != r.ORIGINAL_SUMS and p["wpf"] != r.ORIGINAL[r.WPF][2], "Approval mismatch")
    return p


def event_gate():
    env = os.environ
    check(env.get("GITHUB_ACTIONS") == "true" and env["GITHUB_REPOSITORY"] == r.REPO
          and env["GITHUB_EVENT_NAME"] == "push" and env["GITHUB_REF"] == PROD
          and env["GITHUB_ACTOR_ID"] == str(ACTOR_ID) and env["GITHUB_RUN_ATTEMPT"] == "1"
          and env["GITHUB_WORKFLOW_REF"] == f"{r.REPO}/{WORKFLOW}@{PROD}"
          and env["GITHUB_WORKFLOW_SHA"] == env["GITHUB_SHA"] == r.v14.head(),
          "Wrong workflow, branch, actor, rerun or checkout")
    proof = r.parse(Path(env["GITHUB_EVENT_PATH"]).read_bytes())
    base, tip = proof["before"], env["GITHUB_SHA"]
    check(proof["forced"] is False and proof["created"] is False and proof["deleted"] is False
          and proof["after"] == tip and proof["ref"] == PROD and proof["sender"]["id"] == ACTOR_ID,
          "Not a direct non-forced owner push")
    git = r.v14.git
    for commit, previous, paths in ((tip, base, {MARKER}), (base, STAGING, CONTROLLER)):
        check(git("rev-list", "--parents", "-1", commit).decode().split() == [commit, previous],
              "Not a single-parent activation")
        diff = git("diff-tree", "--no-commit-id", "-r", "--no-renames", "--name-status", previous, commit)
        check(sorted(diff.decode().splitlines()) == sorted("A\t" + n for n in paths)
              and all(git("ls-tree", commit, "--", n).startswith(b"100644 blob ") for n in paths),
              "Activation must be marker-only after reviewed tooling")
    check(git("rev-parse", STAGING + "^{tree}").decode().strip() == STAGING_TREE, "Staging changed")
    return approval(git("show", tip + ":" + MARKER), base)


def check_identity():
    r.refs()
    check(r.api("git/ref/heads/" + r.BRANCH)["object"]["sha"] == os.environ["GITHUB_SHA"],
          "Maintenance branch advanced")


def check_artifact(a, p):
    run = a["workflow_run"]
    check(a["id"] == p["artifact"] and a["expired"] is False and a["size_in_bytes"] == p["bytes"]
          and a["digest"] == "sha256:" + p["archiveSha256"] and a["name"] == r.STAGE + p["sums"]
          and run["id"] == BUILD and run["repository_id"] == run["head_repository_id"] == REPO_ID
          and run["head_sha"] == STAGING and run["head_branch"] == r.BRANCH,
          "Unapproved or expired candidate")


def guards():
    p = event_gate()
    r.main_gates()
    check_identity()
    run = r.api(f"actions/runs/{BUILD}")
    r.check_run(run, r.WORKFLOW, STAGING, r.BRANCH, BUILD)
    check(run["actor"]["id"] == ACTOR_ID, "Unexpected build actor")
    check_artifact(r.api(f"actions/artifacts/{p['artifact']}"), p)
    check(r.release() == r.ORIGINAL, "Not the exact approved original inventory")
    return p


def unpack(zip_path, directory, names, expected_length, expected_hash):
    check(zip_path.is_file() and not zip_path.is_symlink() and zip_path.stat().st_size == expected_length
          and r.sha(zip_path) == expected_hash, "Artifact ZIP length/digest mismatch")
    directory.mkdir(mode=0o700, parents=True, exist_ok=False)
    with ZipFile(zip_path) as z:
        check(sorted(z.namelist()) == sorted(names) and sum(i.file_size for i in z.infolist()) < 600_000_000,
              "Ambiguous or oversized ZIP")
        for i in z.infolist():
            check(0 < i.file_size <= 150 * 1024**2 and not stat.S_ISLNK(i.external_attr >> 16)
                  and not i.is_dir() and i.filename == Path(i.filename).name, "Unsafe ZIP entry")
            with (directory / i.filename).open("xb") as out:
                out.write(z.read(i))


def verify_local(directory, p):
    rows = r.verify(directory, BUILD, STAGING)
    check(rows[r.SUMS][1] == p["sums"] and rows[r.WPF][1] == p["wpf"], "Candidate digest mismatch")
    check(rows[r.COMPONENT] == r.ORIGINAL[r.COMPONENT][1:], "Converter must not be replaced")
    return rows


class ReleaseRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, url):
        u = urlsplit(url)
        check(u.scheme == "https" and u.hostname in {"release-assets.githubusercontent.com",
              "objects.githubusercontent.com"} and u.port in (None, 443) and not u.username
              and not u.password and not u.fragment, "Unexpected public download redirect")
        # Never forward API credentials or use a signed URL as a log message.
        return Request(url, headers={"Cache-Control": "no-cache"})


def public_copy(name, size, digest, destination=None):
    """Exercise the actual canonical launcher URLs anonymously; do not accept cached old bytes."""
    for delay in (0, 2, 5, 12):
        time.sleep(delay)
        try:
            req = Request(r.URL + name, headers={"Cache-Control": "no-cache", "Pragma": "no-cache"})
            with build_opener(ReleaseRedirect).open(req, timeout=100) as response:
                check(response.status == 200, "Public asset unavailable")
                data = response.read(size + 1)
            if len(data) == size and sha256(data).hexdigest() == digest:
                if destination:
                    with (destination / name).open("xb") as f:
                        f.write(data)
                return
        except (URLError, TimeoutError, ConnectionError):
            pass
    raise RuntimeError("Public download digest mismatch: " + name)


def public_set(records, destination=None):
    def verify(name):
        public_copy(name, *records[name][1:], destination)
    with ThreadPoolExecutor(max_workers=3) as pool:
        list(pool.map(verify, sorted(records)))


def snapshot():
    """Contents:read only. The snapshot is uploaded independently before write permission exists."""
    p = guards()
    BACKUP.mkdir(parents=True, exist_ok=False)
    # Download the original ZIP with the read-only job token. Check the server
    # digest, size, flat entry set and every client/pack before granting write.
    archive = DIST / "candidate.zip"
    with archive.open("xb") as out:
        subprocess.run(["gh", "api", f"repos/{r.REPO}/actions/artifacts/{p['artifact']}/zip"],
                       stdout=out, stderr=subprocess.DEVNULL, check=True, timeout=600)
    unpack(archive, STAGE, r.STAGED, p["bytes"], p["archiveSha256"])
    verify_local(STAGE, p)
    print("Verified approved ZIP and all 32 staged files, including both catalogs and embedded pins.")
    public_set(r.ORIGINAL, BACKUP)
    r.check_original(BACKUP)
    check(r.release() == r.ORIGINAL, "Concurrent asset change")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf8") as output:
        print(f"artifact={p['artifact']}", file=output)
    print("All 46 original files and 30 compatibility pins were verified.")


def body_match(actual, expected):
    return actual.keys() == expected.keys() and all(actual[n][1:] == expected[n][1:] for n in actual)


def mutate(url, method, data, mime, status):
    """One request only. Never replay an ambiguous write or follow a redirect."""
    req = Request(url, data=data, method=method, headers={"Content-Type": mime,
                  "Accept": "application/vnd.github+json", "Authorization": "Bearer " + os.environ["GH_TOKEN"]})
    try:
        with build_opener(r.NoRedirect).open(req, timeout=180) as resp:
            check(resp.status == status, "Bad response status")
            return r.parse(resp.read(300000)) if status != 204 else None
    except HTTPError as exc:
        raise RuntimeError(f"Release asset {method} failed with HTTP {exc.code}") from None


class Service:
    inventory = staticmethod(r.release)
    refs = staticmethod(check_identity)
    public = staticmethod(public_set)

    def send(self, asset, name, path):
        check(re.fullmatch(r"[A-Za-z0-9_-][A-Za-z0-9_.-]{0,179}", name), "Bad asset name")
        if asset is None:
            url = f"https://uploads.github.com/repos/{r.REPO}/releases/{r.RELEASE}/assets?name={name}"
            return mutate(url, "POST", path.read_bytes(), "application/octet-stream", 201)
        return mutate(r.API + f"releases/assets/{asset}", "PATCH",
                      json.dumps({"name": name}).encode(), "application/json", 200)

    def delete(self, asset):
        mutate(r.API + f"releases/assets/{asset}", "DELETE", None, "application/json", 204)

    @staticmethod
    def pause():
        # Space content changes to stay within GitHub secondary limits. Paired
        # renames are adjacent to keep the brief canonical-name gap very short.
        time.sleep(1.3)


class Exchange:
    """A write-ahead name/ID ledger. Ownership never follows a filename alone."""
    def __init__(self, service, rows):
        check(rows.keys() == r.STAGED and rows[r.COMPONENT] == r.ORIGINAL[r.COMPONENT][1:], "Bad candidate")
        self.service = service
        self.rows = rows
        self.current = dict(r.ORIGINAL)
        self.new_ids = {}
        self.holds = {}
        self.prefix = "refresh140-" + secrets.token_hex(8)
        self.pending = {n: f"{self.prefix}-{i:02d}.pending" for i, n in enumerate(sorted(FRESH))}
        self.rollback = {n: f"{self.prefix}-{r.ORIGINAL[n][0]}.prior" for n in OVERWRITE}

    def compare(self):
        # Reads alone may be retried. Never repeat an ambiguous mutation.
        for delay in (0, 1, 3):
            if delay:
                time.sleep(delay)
            if self.service.inventory() == self.current:
                return
        raise RuntimeError("Concurrent release edit; refusing unowned changes")

    @staticmethod
    def match(result, name, pair):
        return result and result["name"] == name and result["state"] == "uploaded" and (
            result["size"], result["digest"]) == (pair[0], "sha256:" + pair[1])

    def upload(self, name, public, pair, restoring=False):
        check(public not in self.current, "Refuse to overwrite an existing name")
        folder = BACKUP if restoring else STAGE
        reply = self.service.send(None, public, folder / name)
        check(self.match(reply, public, pair) and reply["id"] not in {v[0] for v in self.current.values()},
              "Unexpected upload result")
        self.current[public] = [reply["id"], *pair]
        if not restoring:
            self.new_ids[name] = reply["id"]

    def move(self, old, new, owner):
        check(new not in self.current and self.current[old][0] == owner, "Wrong rename owner")
        reply = self.service.send(owner, new, None)
        check(self.match(reply, new, self.current[old][1:]) and reply["id"] == owner,
              "Unexpected rename result")
        self.current[new] = self.current.pop(old)

    def remove(self, name, asset):
        check(self.current[name][0] == asset and (asset in self.new_ids.values()
              or (name in self.holds and self.holds[name] == asset)), "Refuse unrelated deletion")
        self.compare()
        self.service.delete(asset)
        del self.current[name]
        self.service.pause()

    def hold(self, name):
        original = r.ORIGINAL[name]
        check(self.current[name] == original, "Original drifted: " + name)
        self.holds[self.rollback[name]] = original[0]
        self.move(name, self.rollback[name], original[0])

    def promote(self, name):
        self.move(self.pending[name], name, self.new_ids[name])

    def canonical(self):
        out = {n: r.ORIGINAL[n] for n in LOCKED}
        out.update({n: [self.new_ids[n], *self.rows[n]] for n in FRESH})
        return out

    def stage(self):
        self.service.refs()
        self.compare()
        print("Stage namespace for recovery:", self.prefix, flush=True)
        for name in sorted(FRESH):
            self.upload(name, self.pending[name], self.rows[name])
            print("Staged", self.new_ids[name], self.pending[name], name, flush=True)
            self.service.pause()
        self.compare()
        self.service.public({temp: self.current[temp] for temp in self.pending.values()})
        self.service.refs()
        self.compare()

    def exchange(self):
        # Additive URLs first. Neither old catalogs nor legacy packages ever move.
        for name in sorted(ADDED):
            self.promote(name)
            self.service.pause()
        self.compare()
        self.service.public({name: self.current[name] for name in ADDED})
        self.service.refs()
        self.compare()
        print("Public generation-3 paths verified. Starting canonical-name switch.", flush=True)
        # Withdraw obsolete checksum labels before switching covered data. Place
        # the new aggregate only when all canonical names match the new bytes.
        self.hold(r.SUMS)
        self.service.pause()
        for name in sorted(r.CLIENTS - {r.WPF}) + [r.WPF]:
            self.compare()
            self.hold(name)
            self.promote(name)
            self.service.pause()
        self.compare()
        self.promote(r.SUMS)
        self.compare()
        expected = self.canonical()
        check(all(self.current[n] == row for n, row in expected.items()), "Hybrid release")
        self.service.public(expected)
        self.service.refs()
        self.compare()
        # The first irreversible operation occurs only after all 67 canonical
        # public URLs matched. Deleted originals are recoverable from BACKUP.
        print("All 67 canonical URLs verified; removing superseded assets by ID.", flush=True)
        for hold, asset in sorted(self.holds.items()):
            self.remove(hold, asset)
        self.compare()
        check(self.current == expected, "Unexpected final inventory")

    def restore(self):
        # Reconcile ambiguous replies by ID. A lost upload response can only own
        # its random temporary name with the exact expected digest and size.
        live = self.service.inventory()
        check(all(live.get(k) == r.ORIGINAL[k] for k in LOCKED), "Locked legacy item changed")
        for name, pending in self.pending.items():
            if name not in self.new_ids and pending in live and live[pending][1:] == self.rows[name]:
                self.new_ids[name] = live[pending][0]
        for actual, record in live.items():
            owner = next((n for n, i in self.new_ids.items() if record[0] == i), None)
            if owner is not None:
                check(actual in (owner, self.pending[owner]) and record[1:] == self.rows[owner],
                      "Unrelated upload changed")
            else:
                old = next((n for n, v in r.ORIGINAL.items() if v == record), None)
                check(old is not None and actual in (old, self.rollback.get(old)), "Unrecognized asset")
        self.current = dict(live)
        self.compare()
        # If necessary, remove the new aggregate from the canonical URL first.
        for name in [r.SUMS, r.WPF] + sorted(r.CLIENTS - {r.WPF}):
            if name in self.current and self.current[name][0] == self.new_ids.get(name):
                self.move(name, self.pending[name], self.new_ids[name])
            if name != r.SUMS:
                self.restore_file(name)
        self.restore_file(r.SUMS)
        restored = {n: self.current[n] for n in r.ORIGINAL}
        check(body_match(restored, r.ORIGINAL), "Original content not restored")
        self.service.public(restored)
        for source, asset in self.new_ids.items():
            location = next((k for k, row in self.current.items() if row[0] == asset), None)
            if location is not None:
                self.remove(location, asset)
        self.compare()
        check(body_match(self.current, r.ORIGINAL), "Original inventory not restored")
        print("Restored original 46 files. Recreated assets, if any, have new GitHub IDs.")

    def restore_file(self, name):
        if self.current.get(name) == r.ORIGINAL[name]:
            return
        saved = self.rollback[name]
        if saved in self.current:
            self.move(saved, name, r.ORIGINAL[name][0])
        else:
            check(self.holds.get(saved) == r.ORIGINAL[name][0], "An unowned file is missing")
            self.upload(name, name, r.ORIGINAL[name][1:], restoring=True)
        self.service.pause()

    def run(self):
        self.service.refs()
        self.compare()
        try:
            self.stage()
            self.exchange()
        except BaseException:
            print("Switch incomplete: reconciling IDs with the verified backup.", flush=True)
            self.restore()
            raise
        print("Verified all 67 canonical assets. Release/tag unchanged; WPF feed NOT changed.")
        print("TipCL.exe SHA256", self.rows[r.WPF][1])
        print("SHA256SUMS SHA256", self.rows[r.SUMS][1])


def apply():
    p = guards()
    r.check_original(BACKUP)
    rows = verify_local(STAGE, p)

    def terminate(*_):
        raise InterruptedError("Attempt rollback on termination")
    signal.signal(signal.SIGTERM, terminate)
    Exchange(Service(), rows).run()


if __name__ == "__main__":
    arg = sys.argv[1:]
    if arg == ["snapshot"]:
        snapshot()
    elif arg == ["apply"]:
        apply()
    else:
        raise SystemExit("snapshot | apply (only in the pinned one-shot workflow)")
