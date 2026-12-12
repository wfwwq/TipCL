"""Offline regression tests: these calls must never reach GitHub."""
import importlib.util
from pathlib import Path
from zipfile import ZipFile
import subprocess
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("release", Path(__file__).with_name("release-v14.py"))
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)
MAIN = "refs/heads/main"
FEATURE = "refs/heads/refactor/optional-extensions"
RC = "refs/heads/release/v1.4.0-rc"
SHA = "0" * 40


class ReleaseGuard(unittest.TestCase):
    def test_normal_push_or_main_merge_only_builds(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(release, "ROOT", Path(tmp)):
            for ref in (MAIN, RC):
                self.assertEqual(release.candidate(ref, "push", SHA, {}), (SHA, False))

    def test_non_release_feature_pushes_are_not_candidates(self):
        for ref in (FEATURE, "refs/heads/refactor/private-source-port"):
            with self.assertRaises(RuntimeError):
                release.candidate(ref, "push", SHA, {})

    def test_dispatch_must_intentionally_name_main_head(self):
        payload = {"inputs": {"candidate_sha": SHA}}
        with tempfile.TemporaryDirectory() as tmp, patch.object(release, "ROOT", Path(tmp)):
            self.assertEqual(release.candidate(MAIN, "workflow_dispatch", SHA, payload), (SHA, True))
            for ref, revision in ((MAIN, "1" * 40), (FEATURE, SHA), (RC, SHA)):
                with self.assertRaises(RuntimeError):
                    release.candidate(ref, "workflow_dispatch", revision, payload)

    def test_activation_targets_tested_parent_or_stops_before_api(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(release, "ROOT", Path(tmp)):
            def git(*args):
                subprocess.run(["git", "-c", "user.name=CI", "-c", "user.email=ci@example.invalid", *args],
                               cwd=tmp, check=True, stdout=subprocess.PIPE)

            git("init", "-q")
            git("commit", "-q", "--allow-empty", "-m", "reviewed candidate")
            parent = release.head()
            marker = Path(tmp) / release.MARKER
            marker.parent.mkdir(parents=True)
            marker.write_bytes((parent + "\n").encode())
            git("add", release.MARKER)
            git("commit", "-q", "-m", "activate")
            first = release.head()
            event = dict(before=parent, forced=False, created=False)
            self.assertEqual(release.candidate(MAIN, "push", first, event), (parent, True))
            for ref, payload in ((FEATURE, event), (RC, event), (MAIN, dict(event, forced=True)),
                                 (MAIN, dict(event, before=SHA))):
                with self.assertRaises(RuntimeError):
                    release.candidate(ref, "push", first, payload)
            marker.write_bytes(b"wrong\n")
            git("commit", "-qa", "--amend", "--no-edit")
            with self.assertRaises(RuntimeError):
                release.candidate(MAIN, "push", release.head(), event)
            marker.write_bytes((parent + "\n").encode())
            (Path(tmp) / "extra").write_bytes(b"extra")
            git("add", "extra", release.MARKER)
            git("commit", "-q", "--amend", "--no-edit")
            with self.assertRaises(RuntimeError):
                release.candidate(MAIN, "push", release.head(), event)

    def test_all_required_main_pushes_are_checked_on_the_same_sha(self):
        rows = [dict(id=i, head_sha=SHA, head_branch="main", event="push", path=path,
                     repository={"full_name": release.REPO}, status="completed", conclusion="success")
                for i, path in enumerate(sorted(release.REQUIRED), 1)]
        data = dict(total_count=len(rows), workflow_runs=rows)
        chosen = next(row for row in rows if row["path"] == release.WORKFLOW)
        self.assertEqual(release.select_run(data, SHA), str(chosen["id"]))
        for field, value in (("conclusion", "failure"), ("conclusion", "cancelled"), ("head_sha", "1" * 40),
                             ("head_branch", "preview"), ("event", "pull_request"), ("status", "in_progress")):
            with patch.dict(chosen, {field: value}), self.assertRaises(RuntimeError):
                release.select_run(data, SHA)
        rows.append(dict(chosen))
        with self.assertRaises(RuntimeError):
            release.select_run(data, SHA)

    def test_existing_tag_or_advanced_branch_is_not_mutated(self):
        with patch.object(release, "api", side_effect=[{"object": {"sha": "1" * 40}}]), \
                self.assertRaisesRegex(RuntimeError, "main advanced"):
            release.deployment(SHA, SHA)
        with patch.object(release, "api", side_effect=[{"object": {"sha": SHA}}, [{"ref": "refs/tags/v1.4.0"}]]), \
                self.assertRaisesRegex(RuntimeError, "already exists"):
            release.deployment(SHA, SHA)

    def test_converter_inventory_and_pins_fail_closed(self):
        self.assertEqual(32, release.ASSET_COUNT)
        self.assertIn(release.CONVERTER, release.SINGLE)
        host = (release.ROOT / "src/TipCL.Core/Launcher/BedrockConversion.cs").read_text(encoding="utf8")
        stage = (release.ROOT / "tools/stage-bedrock-converter.py").read_text(encoding="utf8")
        for value in (release.CONVERTER_JAR, release.CONVERTER_REV, release.CONVERTER_HASH, str(release.CONVERTER_SIZE)):
            self.assertIn(value, host)
            self.assertIn(value, stage)
        with tempfile.TemporaryDirectory() as tmp:
            fake = Path(tmp) / release.CONVERTER
            with ZipFile(fake, "w") as archive:
                archive.writestr("tools/bedrock-converter/" + release.CONVERTER_JAR, b"not a converter")
            with self.assertRaisesRegex(RuntimeError, "inventory"):
                release.verify_converter(fake)

    def test_asset_digest_and_completeness_before_publication(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(release, "BUNDLE", Path(tmp)):
            assets = []
            for i in range(release.ASSET_COUNT):
                path = Path(tmp) / str(i)
                path.write_bytes(path.name.encode())
                assets.append(dict(name=path.name, state="uploaded", size=path.stat().st_size,
                                   digest="sha256:" + release.sha(path)))
            data = dict(tag_name=release.TAG, target_commitish=SHA, draft=True, prerelease=False, assets=assets)
            release.inspect_release(data, SHA, True)
            for field, value in (("digest", None), ("digest", "sha256:" + "0" * 64),
                                 ("size", 0), ("state", "starter")):
                with patch.dict(assets[0], {field: value}), self.assertRaises(RuntimeError):
                    release.inspect_release(data, SHA, True)
            assets.pop()
            with self.assertRaises(RuntimeError):
                release.inspect_release(data, SHA, True)


if __name__ == "__main__":
    unittest.main()
