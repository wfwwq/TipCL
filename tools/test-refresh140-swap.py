"""No network, credentials or deploys. Model every individual write and a lost response."""
from contextlib import redirect_stdout
import importlib.util
from io import StringIO
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

spec = importlib.util.spec_from_file_location("swap", Path(__file__).with_name("refresh140-swap.py"))
s = importlib.util.module_from_spec(spec)
spec.loader.exec_module(s)
r = s.r
CANDIDATE = {n: [1, r.digest(n.encode())] for n in r.STAGED}
CANDIDATE[r.COMPONENT] = r.ORIGINAL[r.COMPONENT][1:]
PARENT = "4" * 40
APPROVAL = dict(s.CONTROL, parent=PARENT)


class Fake:
    def __init__(self, fault=None):
        self.live = dict(r.ORIGINAL)
        self.writes, self.deletes, self.checked = 0, 0, []
        self.fault = fault
        self.counter = 10000000000

    def inventory(self):
        return dict(self.live)

    def fail(self, point):
        if self.fault == point:
            self.fault = None
            raise OSError("simulated interruption")

    def refs(self):
        self.fail(("gate", len(self.checked)))

    def pause(self):
        pass

    def public(self, rows):
        for key in rows:
            assert rows[key] == self.live[key]
        self.checked.append(set(rows))
        self.fail(("public", len(self.checked)))

    def start(self):
        self.writes += 1
        self.fail(("before", self.writes))

    def finish(self):
        assert all(self.live.get(k) == r.ORIGINAL[k] for k in s.LOCKED)
        self.fail(("lost", self.writes))

    def send(self, asset, name, path):
        self.start()
        assert name not in self.live
        if asset is None:
            self.counter += 1
            asset = self.counter
            if path.parent == s.BACKUP:
                pair = r.ORIGINAL[path.name][1:]
            else:
                assert path.parent == s.STAGE
                pair = CANDIDATE[path.name]
        else:
            old = next(k for k, v in self.live.items() if v[0] == asset)
            pair = self.live.pop(old)[1:]
        self.live[name] = [asset, *pair]
        self.finish()
        return dict(state="uploaded", id=asset, name=name, size=pair[0], digest="sha256:" + pair[1])

    def delete(self, asset):
        self.start()
        original_ids = {v[0] for v in r.ORIGINAL.values()}
        if asset in original_ids:
            assert r.FINAL in self.checked and self.live.keys() >= r.FINAL
            assert all(self.live[n][1:] == CANDIDATE[n] for n in CANDIDATE)
        old = next(k for k, v in self.live.items() if v[0] == asset)
        self.live.pop(old)
        self.deletes += 1
        self.finish()


class Transaction(unittest.TestCase):
    def test_success_and_every_interrupted_write_even_after_mutation(self):
        service = Fake()
        with redirect_stdout(StringIO()):
            s.Exchange(service, CANDIDATE).run()
        self.assertEqual((service.writes, service.deletes), (82, 10))
        self.assertEqual([len(v) for v in service.checked], [31, 21, 67])
        self.assertEqual(service.live.keys(), r.FINAL)
        self.assertFalse(any(k.endswith(".sha256") for k in service.live))
        self.assertEqual(len(s.LOCKED), 36)
        self.assertTrue(all(service.live[n] == r.ORIGINAL[n] for n in s.LOCKED))
        for i in range(1, service.writes + 1):
            for phase in ("before", "lost"):
                with self.subTest(index=i, state=phase):
                    self.check_recovery((phase, i))

    def check_recovery(self, fault):
        service = Fake(fault)
        with redirect_stdout(StringIO()), self.assertRaisesRegex(OSError, "simulated"):
            s.Exchange(service, CANDIDATE).run()
        self.assertTrue(s.body_match(service.live, r.ORIGINAL))
        # No delete was attempted before the verified public canonical pass.
        if service.deletes == 0 or r.FINAL not in service.checked:
            self.assertEqual(service.live, r.ORIGINAL)

    def test_failed_anonymous_pin_checks_and_identity_drift(self):
        for step in range(1, 4):
            for phase in ("public", "gate"):
                with self.subTest(phase=phase, step=step):
                    self.check_recovery((phase, step))

    def test_reject_unknown_id_inventory_or_divergent_converter(self):
        for bad in ("extra", r.WPF, r.COMPONENT):
            f = Fake()
            f.live[bad] = [777, 12, "b" * 64]
            with patch.object(s.time, "sleep"), self.assertRaises(RuntimeError):
                s.Exchange(f, CANDIDATE).run()
            self.assertEqual(0, f.writes)
        with self.assertRaises(RuntimeError):
            s.Exchange(Fake(), dict(CANDIDATE, **{r.COMPONENT: [7, "d" * 64]}))

    def test_marker_scope_cannot_be_a_second_release(self):
        self.assertEqual(s.approval(json.dumps(APPROVAL), PARENT), APPROVAL)
        for k, v in dict(run=99, source=r.OLD, tag="v1.4.1", release=0, staging="b" * 40,
                         parent="c" * 40, wpf=r.ORIGINAL[r.WPF][2], sums=r.ORIGINAL_SUMS,
                         artifact=1234567, bytes=3, action="publish", url="https://example.invalid").items():
            with self.subTest(key=k), self.assertRaises(RuntimeError):
                s.approval(json.dumps(dict(APPROVAL, **{k: v})), PARENT)
        with patch.dict(os.environ, {"GITHUB_ACTIONS": "false"}), self.assertRaises(RuntimeError):
            s.event_gate()

    def test_only_a_dedicated_marker_commit_from_the_reviewed_controller_can_pass(self):
        tip = "7" * 40
        with tempfile.TemporaryDirectory() as tmp:
            event = Path(tmp) / "push.json"
            event.write_text(json.dumps(dict(forced=False, created=False, deleted=False, before=PARENT,
                                             after=tip, ref=s.PROD, sender={"id": s.ACTOR_ID})))
            env = dict(GITHUB_ACTIONS="true", GITHUB_REPOSITORY=r.REPO, GITHUB_REF=s.PROD, GITHUB_EVENT_NAME="push",
                       GITHUB_ACTOR_ID=str(s.ACTOR_ID), GITHUB_RUN_ATTEMPT="1", GITHUB_EVENT_PATH=str(event),
                       GITHUB_WORKFLOW_REF=f"{r.REPO}/{s.WORKFLOW}@{s.PROD}", GITHUB_WORKFLOW_SHA=tip, GITHUB_SHA=tip)
            extra = set()

            def git(cmd, *args):
                if cmd == "rev-list":
                    return (args[-1] + " " + {tip: PARENT, PARENT: s.STAGING}[args[-1]]).encode()
                if cmd == "diff-tree":
                    paths = {s.MARKER} | extra if args[-1] == tip else s.CONTROLLER
                    return "\n".join("A\t" + p for p in paths).encode()
                if cmd == "ls-tree":
                    return b"100644 blob "
                if cmd == "show":
                    return json.dumps(APPROVAL).encode()
                if cmd == "rev-parse":
                    return (s.STAGING_TREE if args[0].endswith("^{tree}") else tip).encode()
                raise AssertionError("Unexpected Git command")

            with patch.dict(os.environ, env), patch.object(r.v14, "git", git):
                self.assertEqual(APPROVAL, s.event_gate())
                for key, value in dict(GITHUB_RUN_ATTEMPT="2", GITHUB_REF="refs/heads/main",
                                       GITHUB_ACTOR_ID="1", GITHUB_WORKFLOW_SHA=PARENT).items():
                    with patch.dict(os.environ, {key: value}), self.assertRaises(RuntimeError):
                        s.event_gate()
                extra.add("update.json")
                with self.assertRaises(RuntimeError):
                    s.event_gate()

    def test_exact_artifact_only(self):
        a = dict(id=APPROVAL["artifact"], expired=False, size_in_bytes=APPROVAL["bytes"],
                 digest="sha256:" + APPROVAL["archiveSha256"], name=r.STAGE + APPROVAL["sums"],
                 workflow_run=dict(id=s.BUILD, head_sha=s.STAGING, head_branch=r.BRANCH,
                                   head_repository_id=s.REPO_ID, repository_id=s.REPO_ID))
        s.check_artifact(a, APPROVAL)
        for k, v in dict(id=1, expired=True, size_in_bytes=3, digest="sha256:" + r.ORIGINAL_SUMS,
                         name="other", workflow_run=dict(a["workflow_run"], head_sha=r.OLD)).items():
            with self.subTest(key=k), self.assertRaises(RuntimeError):
                s.check_artifact(dict(a, **{k: v}), APPROVAL)

    def test_candidate_zip_must_match_before_requesting_the_originals(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            with patch.object(s, "DIST", root), patch.object(s, "BACKUP", root / "old"), \
                 patch.object(s, "STAGE", root / "new"), patch.object(s, "guards", return_value=APPROVAL), \
                 patch.object(s.subprocess, "run") as download, patch.object(s, "public_set") as originals:
                with self.assertRaisesRegex(RuntimeError, "ZIP length/digest mismatch"):
                    s.snapshot()
                self.assertEqual(download.call_args.args[0],
                                 ["gh", "api", f"repos/{r.REPO}/actions/artifacts/{APPROVAL['artifact']}/zip"])
                originals.assert_not_called()
                self.assertFalse((root / "new").exists())

    def test_untrusted_archive_cannot_escape_staging(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            archive = root / "input.zip"
            with ZipFile(archive, "w") as z:
                z.writestr("../foreign", b"wrong")
            with self.assertRaises(RuntimeError):
                s.unpack(archive, root / "out", r.STAGED, archive.stat().st_size, r.sha(archive))
            self.assertFalse((root / "foreign").exists())


if __name__ == "__main__":
    unittest.main()
