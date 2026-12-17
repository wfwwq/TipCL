"""Offline package regressions; use inert synthetic hosts, never binaries from Actions."""
from hashlib import sha256
import os
from pathlib import Path
import plistlib
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
import warnings
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
TOOL = ROOT / "tools/package-runtime.py"
POLICIES = {f"official-runtime/{p.parent.name}.json": p.read_bytes()
            for p in (ROOT / "official").glob("*/default.json")}


class PortablePackages(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory(prefix="tipcl portable ")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def stage(self, name):
        directory = self.root / name
        directory.mkdir()
        host = directory / name
        if name == "TipCL.exe":
            # Exercise WPF's compiled pin check without pretending the fixture is executable.
            pins = "".join(sha256(data).hexdigest() + Path(p).name for p, data in POLICIES.items())
            host.write_bytes(pins.encode("utf-16le"))
        else:
            host.write_bytes(b"synthetic standalone desktop host")
        (directory / "official-runtime").mkdir()
        for rel, data in POLICIES.items():
            (directory / rel).write_bytes(data)
        (directory / "smoke.png").write_bytes(b"do not ship")
        (directory / "host.pdb").write_bytes(b"do not ship")
        return host

    def invoke(self, host, *args, fail_message=None):
        command = [sys.executable, "-I", "-B", str(TOOL), str(host)]
        if host.name in ("TipCL.App", "TipCL.App.exe"):
            command.append("--single-file")
        result = subprocess.run([*command, *map(str, args)], cwd=self.root,
                                capture_output=True, text=True, timeout=30)
        if fail_message is None:
            self.assertEqual(0, result.returncode, result.stderr)
        else:
            self.assertNotEqual(0, result.returncode)
            self.assertIn(fail_message, result.stderr)
        return result

    def write_fixture(self, dest, files):
        with ZipFile(dest, "w") as archive, warnings.catch_warnings():
            warnings.filterwarnings("ignore", message="Duplicate name:")
            for name, data in files:
                archive.writestr(name, data)

    def test_windows_av_linux_av_and_wpf_share_exact_reproducible_package_shape(self):
        for name in ("TipCL.App.exe", "TipCL.App", "TipCL.exe"):
            with self.subTest(host=name):
                host = self.stage(name)
                zip_path = host.parent / "portable.zip"
                repeat = host.parent / "repeat.zip"
                # BuildCommon.ps1 relies on this existing compatibility option.
                flag = "--wpf-zip" if name == "TipCL.exe" else "--zip"
                dist = host.parent / "dist"
                dist.mkdir()
                self.invoke(host, flag, zip_path, "--copy-to", dist)
                for rel, expected in POLICIES.items():
                    self.assertEqual(expected, (dist / rel).read_bytes())
                self.invoke(host, "--zip", repeat)
                self.assertEqual(zip_path.read_bytes(), repeat.read_bytes())
                self.invoke(host, "--verify-zip", zip_path)
                with ZipFile(zip_path) as archive:
                    self.assertEqual({host.name, *POLICIES}, set(archive.namelist()))
                    self.assertEqual(host.read_bytes(), archive.read(host.name))
                    for rel, expected in POLICIES.items():
                        self.assertEqual(expected, archive.read(rel), rel)
                    if name == "TipCL.App":
                        self.assertEqual(0o755, archive.getinfo(name).external_attr >> 16 & 0o777)

    def test_verifier_rejects_exe_only_like_legacy_windows_package_and_wrong_roots(self):
        host = self.stage("TipCL.App.exe")
        package = self.root / "portable.zip"
        files = [(host.name, host.read_bytes())]
        for entries in [files, [(f"dist/{name}", data) for name, data in [*files, *POLICIES.items()]]]:
            self.write_fixture(package, entries)
            self.invoke(host, "--verify-zip", package, fail_message="Wrong portable ZIP inventory")

    def test_verifier_rejects_missing_extra_or_duplicate_entries_and_changed_bytes(self):
        host = self.stage("TipCL.App.exe")
        package = self.root / "portable.zip"
        first, data = next(iter(POLICIES.items()))
        rest = [(k, v) for k, v in POLICIES.items() if k != first]
        binary = (host.name, host.read_bytes())
        for files, reason in [
            ([], "Wrong portable ZIP inventory"),
            ([(first, data), (first, data)], "Duplicate entry in portable ZIP"),
            ([(first, data), ("smoke.png", b"file")], "Wrong portable ZIP inventory"),
            ([(first, data + b" ")], "Changed policy in ZIP"),
            ([(first, b" " + data[1:])], "Changed policy in ZIP"),
        ]:
            with self.subTest(reason=reason, files=len(files)):
                self.write_fixture(package, [binary, *rest, *files])
                self.invoke(host, "--verify-zip", package, fail_message=reason)
        self.write_fixture(package, [(host.name, b"X" + binary[1][1:]), *POLICIES.items()])
        self.invoke(host, "--verify-zip", package, fail_message="Different bytes in ZIP")

    def test_failed_staging_check_keeps_previous_archive_bytes(self):
        host = self.stage("TipCL.App.exe")
        package = self.root / "portable.zip"
        self.invoke(host, "--zip", package)
        before = package.read_bytes()
        missing = host.parent / next(iter(POLICIES))
        data = missing.read_bytes()
        missing.unlink()
        self.invoke(host, "--zip", package, fail_message="Unexpected or missing files")
        self.assertEqual(before, package.read_bytes())
        # Archive verification is read-only; it does not depend on the stage retaining its loose policies.
        self.invoke(host, "--verify-zip", package)
        missing.write_bytes(data + b" ")
        self.invoke(host, "--zip", package, fail_message="Changed policy")
        self.assertEqual(before, package.read_bytes())

    def test_wpf_still_refuses_host_without_compiled_plan_pins(self):
        host = self.stage("TipCL.exe")
        host.write_bytes(b"older build")
        package = self.root / "portable.zip"
        self.invoke(host, "--wpf-zip", package, fail_message="Missing host pin or filename")
        self.assertFalse(package.exists())


    def mac_fixture(self, arch):
        app = self.root / f"TipCL-osx-{arch}.app"
        contents = app / "Contents"
        bin_dir = contents / "MacOS"
        bin_dir.mkdir(parents=True)
        (contents / "Frameworks").mkdir()
        (contents / "Resources").mkdir()
        (contents / "Resources/tipcl.icns").write_bytes(b"icon fixture")
        (contents / "Info.plist").write_bytes(plistlib.dumps(
            {"CFBundleExecutable": "TipCL.App", "CFBundlePackageType": "APPL"}))
        host = bin_dir / "TipCL.App"
        host.write_bytes(b"inert Mach-O fixture")
        host.chmod(0o755)
        pins = "".join(sha256(data).hexdigest() + Path(rel).name for rel, data in POLICIES.items())
        (bin_dir / "TipCL.Core.dll").write_bytes(pins.encode("utf-16le"))
        (bin_dir / "official-runtime").mkdir()
        for name, data in POLICIES.items():
            (bin_dir / name).write_bytes(data)
        sig = contents / "_CodeSignature/CodeResources"
        sig.parent.mkdir()
        sig.write_bytes(b"inert signature-record fixture")
        return app

    def test_macos_two_arch_layouts_and_zips_keep_sidecars_and_signature_records(self):
        for arch in ("arm64", "x64"):
            with self.subTest(arch=arch):
                app = self.mac_fixture(arch)
                package = app.with_suffix(".zip")
                contents = {f.relative_to(app.parent).as_posix(): f.read_bytes()
                            for f in app.rglob("*") if f.is_file()}
                self.write_fixture(package, [*contents.items(), ("__MACOSX/._" + app.name, b"metadata fixture")])
                zip_before = package.read_bytes()
                self.invoke(app, "--layout", "macos-app")
                self.invoke(app, "--layout", "macos-app", "--verify-zip", package)
                self.assertEqual(zip_before, package.read_bytes())
                self.assertEqual(contents, {f.relative_to(app.parent).as_posix(): f.read_bytes()
                                            for f in app.rglob("*") if f.is_file()})

    def test_macos_rejects_wrong_policy_location_wrong_entry_point_or_tampered_archive(self):
        app = self.mac_fixture("arm64")
        commands = ("--layout", "macos-app")
        contents = app / "Contents"
        runtime = contents / "MacOS/official-runtime"
        for wrong in ["Resources", "Frameworks"]:
            alternate = contents / wrong / "official-runtime"
            runtime.rename(alternate)
            self.invoke(app, *commands, fail_message=f"not in {wrong}")
            alternate.rename(runtime)

        info = contents / "Info.plist"
        original = info.read_bytes()
        info.write_bytes(plistlib.dumps({"CFBundleExecutable": "unknown", "CFBundlePackageType": "APPL"}))
        self.invoke(app, *commands, fail_message="Wrong macOS bundle entry point")
        info.write_bytes(original)

        package = app.with_suffix(".zip")
        files = {f.relative_to(app.parent).as_posix(): f.read_bytes() for f in app.rglob("*") if f.is_file()}
        signature = app.name + "/Contents/_CodeSignature/CodeResources"
        policy = next(name for name in files if "/official-runtime/" in name)
        for wrong_files, reason in [
            ({k: v for k, v in files.items() if k != policy}, "Wrong macOS policy inventory"),
            ({**files, policy.replace("/MacOS/", "/Frameworks/"): files[policy]}, "not in Frameworks"),
            ({**files, signature: b"X" + files[signature][1:]}, "Different bytes in ZIP"),
        ]:
            self.write_fixture(package, wrong_files.items())
            self.invoke(app, *commands, "--verify-zip", package, fail_message=reason)

    @unittest.skipUnless(sys.platform.startswith("linux") and shutil.which("dpkg-deb"), "needs Linux dpkg-deb")
    def test_real_linux_staging_and_debian_archive_preserve_their_distinct_launch_paths(self):
        fixture = self.root / "linux source"
        tools = fixture / "tools"
        tools.mkdir(parents=True)
        for name in ["package-runtime.py", "package.sh", "deb.sh"]:
            shutil.copyfile(ROOT / "tools" / name, tools / name)
        shutil.copytree(ROOT / "tools/AppImage", tools / "AppImage")
        shutil.copytree(ROOT / "official", fixture / "official")
        shutil.copytree(ROOT / "shared/Extensions", fixture / "shared/Extensions")
        publish = fixture / "dist/TipCL-linux-x64"
        publish.parent.mkdir()
        shutil.copytree(self.stage("TipCL.App").parent, publish)
        host = (publish / "TipCL.App").read_bytes()
        env = dict(os.environ, TIPCL_NO_WARMUP="1")
        result = subprocess.run(["bash", str(tools / "package.sh"), "--appimage-only", "--appdir-only"],
                                cwd=fixture, env=env, capture_output=True, text=True, timeout=30)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        appdir = fixture / "dist/TipCL.AppDir"
        self.assertFalse((fixture / "dist/TipCL-linux-x64.AppImage").exists())
        self.assertEqual(host, (appdir / "usr/bin/TipCL").read_bytes())
        self.assertIn("usr/bin/TipCL", (appdir / "AppRun").read_text())
        self.invoke(appdir, "--layout", "linux-appdir")
        for name, expected in POLICIES.items():
            self.assertEqual(expected, (appdir / "usr/bin" / name).read_bytes())

        result = subprocess.run(["bash", str(tools / "deb.sh"), "--version", "0.0.1"],
                                cwd=fixture, env=env, capture_output=True, text=True, timeout=30)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        archive = fixture / "dist/tipcl_0.0.1_amd64.deb"
        root = self.root / "extracted deb"
        subprocess.run(["dpkg-deb", "-x", str(archive), str(root)], check=True, timeout=30)
        self.assertEqual(host, (root / "opt/TipCL/TipCL.App").read_bytes())
        self.assertIn("exec /opt/TipCL/TipCL.App", (root / "usr/bin/tipcl").read_text())
        self.invoke(root, "--layout", "linux-deb")
        for name, expected in POLICIES.items():
            self.assertEqual(expected, (root / "opt/TipCL" / name).read_bytes())
        (root / "opt/TipCL" / next(iter(POLICIES))).unlink()
        self.invoke(root, "--layout", "linux-deb", fail_message="Unexpected or missing files")


if __name__ == "__main__":
    unittest.main()
