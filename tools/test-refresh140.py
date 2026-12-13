"""Offline checks for the generation split and locked public inventory."""
import importlib.util
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

spec = importlib.util.spec_from_file_location("refresh", Path(__file__).with_name("refresh140.py"))
r = importlib.util.module_from_spec(spec)
spec.loader.exec_module(r)


class Refresh(unittest.TestCase):
    def test_uniform_aggregate_preserves_legacy_paths(self):
        rows = {k: [1, "b" * 64] for k in r.STAGED - {r.SUMS}}
        result = r.aggregate(rows)
        self.assertEqual(len(result.splitlines()), 66)
        self.assertNotIn(b".sha256", result)
        self.assertTrue(all((r.ORIGINAL[k][2] + "  " + k + "\n").encode() in result for k in r.HISTORICAL))
        self.assertTrue(all(("-1.0.2-" in k) and (k not in r.ORIGINAL) for k in r.PACKS))
        self.assertEqual(len(r.HISTORICAL), 35)
        self.assertEqual(len(r.KEEP), 36)
        self.assertEqual(len(r.FINAL), 67)
        for k in r.HISTORICAL | {"TipCL.exe.sha256"}:
            with self.assertRaises(RuntimeError):
                r.aggregate(dict(rows, **{k: [3, "a" * 64]}))
        for k in r.STAGED - {r.SUMS}:
            with self.assertRaises(RuntimeError):
                r.aggregate({n: v for n, v in rows.items() if n != k})

    def test_tag_version_and_id_guard(self):
        original = dict(id=r.RELEASE, tag_name=r.TAG, target_commitish=r.OLD, draft=False,
                        prerelease=False, immutable=False, published_at="2026-12-12T06:44:59Z",
                        assets=[dict(name=n, id=v[0], size=v[1], digest="sha256:" + v[2], state="uploaded",
                                     browser_download_url=r.URL + n) for n, v in r.ORIGINAL.items()])
        self.assertEqual(r.inventory(original), r.ORIGINAL)
        for k, v in dict(id=2, target_commitish=r.SOURCE, tag_name="v1.4.1", draft=True, prerelease=True,
                         immutable=True, assets=original["assets"] * 2).items():
            with self.assertRaises(RuntimeError):
                r.inventory(dict(original, **{k: v}))
        for k, expected in r.FEEDS.items():
            self.assertEqual(r.digest((r.ROOT / k).read_bytes().replace(b"\r\n", b"\n")), expected)
        self.assertEqual(r.parse((r.ROOT / "update.json").read_bytes())["sha256"], r.ORIGINAL[r.WPF][2])
        old = (r.ROOT / "shared/Extensions/PreviousPackBuild.cs").read_text(encoding="utf8")
        for name in r.HISTORICAL:
            if "-1.0.0-" in name and name.endswith(".tipclx"):
                self.assertIn(r.ORIGINAL[name][2], old)

    def test_no_duplicate_metadata_or_reused_public_file(self):
        with self.assertRaises(RuntimeError):
            r.parse(b'{"id":1,"id":2}')
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / r.WPF).write_bytes(b"host")
            r.files(root, {r.WPF})
            (root / "stale.sha256").write_bytes(b"stale")
            with self.assertRaises(RuntimeError):
                r.files(root, {r.WPF})

    def test_precise_main_run_required(self):
        row = dict(id=37, path="file", head_sha=r.SOURCE, head_branch="main", event="push",
                   status="completed", conclusion="success", repository={"full_name": r.REPO},
                   head_repository={"full_name": r.REPO})
        r.check_run(row, "file", r.SOURCE, "main", 37)
        for k, v in dict(id=38, path="other", head_sha=r.OLD, head_branch=r.BRANCH, event="pull_request",
                         conclusion="failure", head_repository={"full_name": "other/TipCL"}).items():
            with self.assertRaises(RuntimeError):
                r.check_run(dict(row, **{k: v}), "file", r.SOURCE, "main", 37)


if __name__ == "__main__":
    unittest.main()
