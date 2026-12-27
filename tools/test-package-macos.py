"""Offline package orchestration; no signing credentials, macOS tools or SDK required."""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile
import unittest


class MacPackaging(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.tools = self.root / "tools"
        self.tools.mkdir()
        self.dist = self.root / "dist"
        self.bin = self.root / "bin"
        self.bin.mkdir()
        shutil.copy(Path(__file__).with_name("package-macos.sh"), self.tools)
        (self.tools / "package-extensions.py").write_text("")
        project = self.root / "src/TipCL.App/TipCL.App.csproj"
        project.parent.mkdir(parents=True)
        project.write_text("<Project><Version>1.4.0</Version></Project>")
        self.stub("uname", 'echo "$TEST_OS"')
        self.stub("dotnet", 'while [ "$1" != -o ]; do shift; done; mkdir -p "$2"; touch "$2/TipCL.App" "$2/libtest.dylib"')
        self.stub("codesign", """
echo "codesign:$*" >> "$LOG"
for arg do case "$arg" in "$FAIL_AT"|*/"$FAIL_AT") exit 19;; esac; done
""")
        for tool in ("ditto", "hdiutil"):
            self.stub(tool, """
tool=${0##*/}
echo "$tool" >> "$LOG"
for last do :; done
printf partial > "$last"
[ "$tool" != "$FAIL_AT" ] || exit 23
printf "%s archive" "$tool" > "$last"
""")

    def stub(self, name, body):
        path = self.bin / name
        path.write_text("#!/bin/sh\nset -eu\n" + body + "\n")
        path.chmod(0o755)

    def package(self, os_name, fail_at="", rids=("osx-arm64",)):
        env = {**os.environ, "PATH": str(self.bin) + os.pathsep + os.environ["PATH"],
               "TEST_OS": os_name, "LOG": str(self.root / "tool.log"), "FAIL_AT": fail_at,
               "TMPDIR": str(self.root), "MACOS_SIGN_IDENTITY": "Fixture ID", "TIPCL_USE_RELEASE_PINS": ""}
        return subprocess.run(["bash", str(self.tools / "package-macos.sh"), *rids],
                              env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

    def test_non_mac_runtime_is_rejected_before_any_package_work(self):
        # An ordinary linux-x64 publish produces an executable, but it cannot run as a Mac app.
        for rids in (("linux-x64",), ("osx-arm64", "linux-x64")):
            with self.subTest(rids=rids):
                result = self.package("Linux", rids=rids)
                self.assertNotEqual(0, result.returncode, result.stdout)
                self.assertIn("linux-x64", result.stdout)
                self.assertFalse(self.dist.exists())

    def test_default_targets_still_package_both_mac_architectures(self):
        result = self.package("Linux", rids=())
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertEqual({"TipCL-osx-x64.app", "TipCL-osx-arm64.app"}, {p.name for p in self.dist.iterdir()})

    def test_linux_cross_publish_only_makes_app(self):
        result = self.package("Linux")
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertTrue(os.access(self.dist / "TipCL-osx-arm64.app/Contents/MacOS/TipCL.App", os.X_OK))
        self.assertEqual(["TipCL-osx-arm64.app"], sorted(p.name for p in self.dist.iterdir()))
        self.assertFalse((self.root / "tool.log").exists())

    def test_mac_archives_are_created_after_successful_signing(self):
        result = self.package("Darwin")
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertTrue((self.dist / "TipCL-osx-arm64.zip").is_file())
        self.assertTrue((self.dist / "TipCL-osx-arm64.dmg").is_file())
        trace = (self.root / "tool.log").read_text()
        self.assertIn("--sign Fixture ID", trace)
        self.assertLess(trace.index("--verify"), trace.index("ditto"))

    def test_archiver_failure_preserves_previous_archives_until_retry(self):
        self.dist.mkdir()
        zip_path = self.dist / "TipCL-osx-arm64.zip"
        dmg_path = self.dist / "TipCL-osx-arm64.dmg"
        for tool in ("ditto", "hdiutil"):
            with self.subTest(tool=tool):
                zip_path.write_bytes(b"previous zip")
                dmg_path.write_bytes(b"previous dmg")
                result = self.package("Darwin", tool)
                self.assertNotEqual(0, result.returncode, result.stdout)
                self.assertEqual(b"previous zip", zip_path.read_bytes())
                self.assertEqual(b"previous dmg", dmg_path.read_bytes())
                self.assertFalse(list(self.dist.glob(".archives-*")))
        result = self.package("Darwin")
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertEqual(b"ditto archive", zip_path.read_bytes())
        self.assertEqual(b"hdiutil archive", dmg_path.read_bytes())
        self.assertFalse(list(self.dist.glob(".archives-*")))

    def test_failed_repackage_preserves_previous_runnable_app(self):
        program = self.dist / "TipCL-osx-arm64.app/Contents/MacOS/TipCL.App"
        program.parent.mkdir(parents=True)
        program.write_bytes(b"previous working application")
        program.chmod(0o755)
        for failed in ("--verify", "ditto", "hdiutil"):
            with self.subTest(failed=failed):
                result = self.package("Darwin", failed)
                self.assertNotEqual(0, result.returncode, result.stdout)
                self.assertEqual(b"previous working application", program.read_bytes())
                self.assertTrue(os.access(program, os.X_OK))
                self.assertFalse(list(self.dist.glob(".package-*")))
        result = self.package("Darwin")
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertNotEqual(b"previous working application", program.read_bytes())
        self.assertTrue(os.access(program, os.X_OK))
        self.assertFalse(list(self.dist.glob(".package-*")))

    def assert_archive_obstruction(self, extension):
        program = self.dist / "TipCL-osx-arm64.app/Contents/MacOS/TipCL.App"
        program.parent.mkdir(parents=True)
        program.write_bytes(b"previous application")
        obstacle = self.dist / f"TipCL-osx-arm64.{extension}"
        obstacle.mkdir()
        marker = obstacle / "unrelated.txt"
        marker.write_bytes(b"preserve")
        other = self.dist / ("TipCL-osx-arm64.dmg" if extension == "zip" else "TipCL-osx-arm64.zip")
        other.write_bytes(b"previous archive")
        result = self.package("Darwin")
        self.assertNotEqual(0, result.returncode, result.stdout)
        self.assertEqual(b"previous application", program.read_bytes())
        self.assertEqual(b"previous archive", other.read_bytes())
        self.assertEqual([marker], list(obstacle.iterdir()))
        self.assertEqual(b"preserve", marker.read_bytes())
        obstacle.rename(obstacle.with_suffix(".aside"))
        self.assertEqual(0, self.package("Darwin").returncode)
        self.assertTrue(obstacle.is_file())

    def test_directory_at_zip_path_does_not_nest_the_zip(self):
        self.assert_archive_obstruction("zip")

    def test_directory_at_dmg_path_leaves_previous_zip_and_app(self):
        self.assert_archive_obstruction("dmg")

    def test_icon_worktree_is_removed_after_archiving(self):
        (self.tools / "AppImage").mkdir()
        (self.tools / "AppImage/tipcl.png").write_bytes(b"synthetic icon")
        self.stub("sips", 'for last do :; done; printf "icon" > "$last"')
        self.stub("iconutil", 'echo "iconset:$3" >> "$LOG"; printf "icns" > "$5"')
        result = self.package("Darwin")
        self.assertEqual(0, result.returncode, result.stdout)
        icon_dir = next(line.removeprefix("iconset:") for line in
                        (self.root / "tool.log").read_text().splitlines() if line.startswith("iconset:"))
        self.assertFalse(Path(icon_dir).exists())
        self.assertTrue((self.dist / "TipCL-osx-arm64.app/Contents/Resources/tipcl.icns").is_file())

    def test_signing_failure_never_archives(self):
        app = self.dist / "TipCL-osx-arm64.app"
        for error in (app.name + "/Contents/MacOS/libtest.dylib", app.name, "--verify"):
            with self.subTest(error=error):
                result = self.package("Darwin", error)
                self.assertNotEqual(0, result.returncode, result.stdout)
                self.assertFalse((self.dist / "TipCL-osx-arm64.zip").exists())
                self.assertFalse((self.dist / "TipCL-osx-arm64.dmg").exists())


if __name__ == "__main__":
    unittest.main()
