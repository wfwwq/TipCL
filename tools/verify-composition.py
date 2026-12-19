#!/usr/bin/env python3
"""Exercise a built desktop entry point across fresh processes in an isolated, synthetic home.

No build, network, live launcher data, game or marketplace. Optional output is a new inert ZIP.
The JSON result lists actual providers before/after/revoke for every contract.
"""
import argparse
import io
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1] / "bundles" / "desktop"
ROUTES = {"launch", "library", "instance", "account", "ai", "multiplayer", "settings",
          "tasks", "download", "plugins"}
SERVICES = {"download.search", "download.versions", "settings.search", "update.notice", "news", "download.transfer", "catalog",
            "auth.status", "instances", "saves", "playtime", "launch", "ai", "launch.workflow", "catalog.export", "modpack.export",
            "market.browse", "catalog.files", "catalog.favorites", "language", "first.run", "install.loader", "install.assets", "saves.backup",
            "saves.restore", "instances.copy", "instances.repair", "saves.import", "playtime.summary",
            "launch.account", "java.runtime", "crash.diagnosis", "game.location", "appearance", "saves.copy",
            "saves.remove", "catalog.manage", "saves.datapack", "mods.global", "saves.export", "saves.backup.remove"}
KEYS = ({"page." + k for k in ROUTES} | {"service." + k for k in SERVICES}
        | {"slot.launch.news", "slot.download.sources"})
IDS = ("default", "minimal", "replacement")


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def unique(pairs):
    result = {}
    for k, v in pairs:
        check(k not in result, "Duplicate JSON key: " + k)
        result[k] = v
    return result


def decode(data):
    return json.loads(data, object_pairs_hook=unique)


def profile(doc):
    check(doc["schema"] == 1, "Incompatible profile schema")
    active = {}
    for layer in doc["layers"]:
        for k, v in layer["select"].items():
            if v is None:
                active.pop(k, None)
            else:
                active[k] = v
    return active


def verify_locks():
    pins = {}
    choices = {}
    for name in IDS:
        data = (ROOT / (name + ".json")).read_bytes()
        pins[name] = hashlib.sha256(data).hexdigest()
        bindings = profile(decode(data))
        check(set(bindings) == KEYS and all(v.startswith("tipcl.") and v.endswith("@1.0.0")
                                          for v in bindings.values()), "Incomplete or unpinned " + name)
        choices[name] = {k: v.split("@")[0] for k, v in bindings.items()}
    for target, platforms in (("wpf", {"windows"}), ("avalonia", {"windows", "linux", "macos"})):
        lock = decode((ROOT / (target + ".lock.json")).read_bytes())
        check(lock["target"] == target and lock["schema"] == 1 and
              set(lock["platforms"]) == platforms and lock["profiles"] == pins, "Wrong " + target + " lock")
    return pins, choices


def exercise(host, target):
    pins, profiles = verify_locks()
    check(host.is_file(), "Build the desktop host first")
    check(target != "wpf" or os.name == "nt", "WPF process verification requires Windows")
    digest = hashlib.sha256(host.read_bytes()).digest()
    command = (["dotnet", str(host)] if host.suffix.lower() == ".dll" else [str(host)]) + ["--composition"]
    with tempfile.TemporaryDirectory(prefix="tipcl-composition-") as directory:
        home = Path(directory)
        env = dict(os.environ, TIPCL_HOME=str(home), TIPCL_NO_GAMEDIR_SCAN="1", TIPCL_SAFE_MODE="0",
                   DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")
        state = home / "composition.json"
        existing = {
            "config.json": b'{"ui_prefs":{"simple_layout":true},"community_source":"mcim","ui_nav_style":"grouped"}',
            "wpf-ui.json": b'{"SimpleLayout":true}',
            "ui_layout_v2.json": b'{"existing":"layout"}',
            ".minecraft/saves/probe/level.dat": b"synthetic",
            "plugin-data/original/retain": b"synthetic",
            "extensions/retain": b"synthetic"
        }
        for name, contents in existing.items():
            path = home / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(contents)

        def run(*args, code=0, safe=False):
            result = subprocess.run(command + [str(x) for x in args], env=dict(env, TIPCL_SAFE_MODE="1" if safe else "0"),
                                    capture_output=True, timeout=45, cwd=directory)
            check(result.returncode == code, f"{args[0]} returned {result.returncode}, expected {code}")
            return decode(result.stdout.decode("utf-8-sig")) if result.stdout.strip() else None

        def verify(name):
            status = run("doctor")
            check(status["target"] == target and status["healthy"] and status["active"] == name, "Wrong active bundle")
            check(status["platform"] == native_platform(), "Unexpected platform from loaded binary")
            check({p["id"]: p["sha256"] for p in status["profiles"]} == pins, "Unreviewed embedded bundle")
            check(status["selected"] == profiles[name], "Wrong effective bindings: " + name)
            active = {p["capability"]: p["version"] for p in status["providers"] if p["selected"]}
            check(set(active) == KEYS and set(active.values()) == {"1.0.0"}, "Provider version drift")
            runtime = status["runtime"]
            check(runtime["versionBrowse"] == "publisher" and
                  runtime["probeVersions"] == ["variant", "newer", "older"],
                  "Vanilla browser selected without executing its published ordering")
            for policy in ("marketBrowse", "globalMods", "catalogManagement", "firstRun", "gameLocation", "appearance", "language", "updateNotice", "settingsSearch", "launchDisplay", "launchWorkflow",
                           "loaderChoice", "assetOrder", "catalogFavorites", "catalogFiles", "catalogExport",
                           "saveBackup", "saveRestore", "instanceCopy", "instanceRepair", "worldImport", "worldCopy", "worldRemoval", "worldDatapack", "worldExport", "backupRemoval",
                           "launchAccount", "javaRuntime", "crashDiagnosis", "playtimeFormat", "playtimeSummary"):
                check(runtime[policy] == "publisher", f"Missing or rejected {policy} plan")
            check(runtime["launchRoutes"] == ([] if name == "default" else ["library", "download", "tasks"]),
                  "Actual page presentation did not switch")
            check(runtime["news"] == ("Official" if name == "default" else "CacheOnly"), "Wrong news policy")
            alternate = name == "replacement"
            check(runtime["search"] == ("Modrinth" if alternate else "Auto"), "Wrong search policy")
            check(runtime["searchPlan"] == ("source" if alternate else "publisher"), "Wrong catalogue search plan")
            check(runtime["probeWorkers"] == (1 if alternate else 4), "Actual transfer planner did not switch")
            check(runtime["probeOrder"] == (["root", "alpha", "zeta"] if alternate else ["root", "zeta", "alpha"]),
                  "Actual instance ordering did not switch")
            return status["selected"]

        before = verify("default")
        check(not state.exists(), "Reading a clean home created a profile")
        check(run("migrate")["migrated"], "First opt-in migration did not seed the profile")
        original = state.read_bytes()
        check(not run("migrate")["migrated"] and state.read_bytes() == original, "Migration is not idempotent")
        run("use", "minimal")
        minimal = verify("minimal")
        run("use", "replacement")
        replacement = verify("replacement")
        check(profile(run("export")) == profile(run("show", "replacement")), "Export did not round trip")
        saved = state.read_bytes()

        # Reopening in safe mode and malformed requests must never grant or rewrite anything.
        safe = run("safe")
        check(safe["selected"] == before and run("list", safe=True)["safeMode"], "Invalid safe fallback")
        check(safe["runtime"]["updateNotice"] == "off" and safe["healthy"] and not safe["missing"],
              "Intentional safe-mode suppression was reported as a missing provider")
        run("use", "default", code=1, safe=True)
        run("select", "page.launch", "tipcl.launch.quick@0.0.1", code=1)
        run("select", "page.launch", "community.unapproved", code=1)
        run("use", "../replacement", code=1)
        run("unknown", code=2)
        test_file = home / "import.json"
        for invalid in [b'{"schema":1,"layers":[],"script":"not-allowed"}',
                        b'{"schema":1,"layers":[],"layers":[]}', b'{"schema":2,"layers":[]}',
                        b'{"schema":1,"layers":[{"id":"unapproved","select":{"service.news":"community.unknown"}}]}',
                        b"x" * (128 * 1024 + 1)]:
            test_file.write_bytes(invalid)
            run("import", test_file, code=1)
        check(state.read_bytes() == saved, "Invalid changes overwrote the selected profile")

        run("revoke", "page.launch")
        run("revoke", "service.news")
        revoked = run("doctor")
        expected = dict(replacement)
        for cap in ["page.launch", "service.news"]:
            expected[cap] = before[cap]
        check(revoked["selected"] == expected and revoked["runtime"]["news"] == "Official"
              and not revoked["runtime"]["launchRoutes"], "Scoped revocation lost unrelated changes")
        run("select", "page.launch", "tipcl.launch.quick@1.0.0")
        run("select", "service.news", "tipcl.news.cached@1.0.0")
        verify("replacement")
        test_file.write_bytes(original)
        run("import", test_file)
        verify("default")

        # Simulate removal of an optional provider and a damaged profile in this disposable home only.
        pending = b'{"schema":1,"layers":[{"id":"test","select":{"page.launch":"community.missing","service.news":"tipcl.news.cached"}}]}'
        state.write_bytes(pending)
        report = run("doctor", code=1)
        check(report["pending"] == ["page.launch"] and report["selected"]["page.launch"] == before["page.launch"]
              and report["runtime"]["news"] == "CacheOnly" and state.read_bytes() == pending,
              "Unavailable provider did not fall back without rewriting")
        run("revoke", "page.launch")
        run("use", "default")
        restored = verify("default")
        state.write_bytes(b"invalid")
        broken = run("doctor", code=1)
        check(broken["safeMode"] and broken["selected"] == before, "Corrupt profile did not enter safe mode")
        run("migrate", code=1)
        run("use", "replacement", code=1)
        check(state.read_bytes() == b"invalid", "Corrupt input was silently overwritten")
        check(all((home / name).read_bytes() == contents for name, contents in existing.items()),
              "Legacy user data was modified")
        check(not list(home.rglob("*.tipclx")), "A profile installed a pack")
        check(hashlib.sha256(host.read_bytes()).digest() == digest, "Host binary changed during selection")
        return {"target": target, "pins": pins, "hostSha256": digest.hex(), "routes": len(ROUTES), "services": len(SERVICES),
                "slots": 2, "verified": True,
                "bindings": [{"capability": key, "before": before[key], "minimal": minimal[key],
                              "replacement": replacement[key], "revoked": revoked["selected"][key],
                              "restored": restored[key]} for key in sorted(KEYS)]}


def native_platform():
    platform = {"win32": "windows", "darwin": "macos", "linux": "linux"}.get(sys.platform)
    check(platform is not None, "No supported native desktop on this system")
    return platform


def probe_version_browse(host, target, mode):
    """Run the actual pre-GUI command against a prepared host without changing its files."""
    platform = native_platform()
    check(target != "wpf" or platform == "windows", "Native WPF process verification requires Windows")
    check(host.is_file(), "Supply the built native launcher or its Avalonia .dll with dependencies")
    launcher = ["dotnet", str(host)] if host.suffix.lower() == ".dll" else [str(host)]
    capability = "service.download.versions"
    app = ROOT.parent.parent
    sidecar = host.parent / "official-runtime" / "version-browse.json"
    publisher = (app / "official" / "version-browse" / "default.json").read_bytes()
    if mode == "missing":
        check(not os.path.lexists(sidecar), "The missing case needs a prepared host without the file")
        payload = None
    else:
        check(sidecar.is_file() and not sidecar.is_symlink(), "Expected a regular version browse file")
        data = sidecar.read_bytes()
        check((data == publisher) if mode == "publisher" else (data == publisher + b" "),
              "Supply the exact official file, or append one space in a disposable fault copy")
        payload = hashlib.sha256(data).hexdigest()
    binary = hashlib.sha256(host.read_bytes()).hexdigest()
    with tempfile.TemporaryDirectory(prefix="tipcl-versions-platform-") as directory:
        fixture = Path(directory)
        selection = fixture / "composition.json"
        config = fixture / "config.json"
        sentinel = b'{"auto_check_update":true,"default_instance":"untouched"}'
        config.write_bytes(sentinel)
        env = dict(os.environ, TIPCL_HOME=directory, TIPCL_NO_GAMEDIR_SCAN="1", TIPCL_SAFE_MODE="0",
                   TIPCL_NO_WARMUP="1", DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")

        def run(*args, status=0):
            result = subprocess.run(launcher + ["--composition", *args], env=env,
                                    capture_output=True, cwd=directory, timeout=45)
            check(result.returncode == status,
                  f"{args[0]} returned {result.returncode}, expected {status}")
            report = decode(result.stdout.decode("utf-8-sig"))
            check(report["target"] == target and report["platform"] == platform,
                  "Unexpected desktop/platform from actual entry point")
            return report

        def verify(report, available, pending=False):
            expected = ["variant", "newer", "older"] if available else ["older", "variant", "newer"]
            check(report["selected"].get(capability) == "tipcl.download.versions",
                  "Missing default or leaked community binding")
            check(report["runtime"]["versionBrowse"] == ("publisher" if available else "source") and
                  report["runtime"]["probeVersions"] == expected,
                  "The actual runtime ordering did not match the selected/fallback strategy")
            check(report["pending"] == ([capability] if pending else []), "Unexpected unresolved choice")
            check(report["missing"] == ([] if available or pending else [capability]),
                  "Wrong diagnostic for missing/tampered or deferred policy")
            check(report["healthy"] == (available and not pending), "Invalid composition health")

        available = mode == "publisher"
        verify(run("doctor", status=0 if available else 1), available)
        check(not selection.exists(), "Inspection created a profile")
        # Seed only a missing choice, not a fabricated receipt or approved package.
        request = json.dumps({"schema": 1, "layers": [
            {"id": "versions", "select": {capability: "community.unavailable@1.0.0"}}
        ]}).encode()
        selection.write_bytes(request)
        verify(run("doctor", status=1), False, pending=True)
        check(selection.read_bytes() == request, "Pending inspection changed the profile")
        safe = run("safe")
        check(safe["safeMode"], "Safe command did not enter safe mode")
        verify(safe, available)
        check(selection.read_bytes() == request, "Safe inspection changed the profile")
        verify(run("revoke", capability), available)
        verify(run("doctor", status=0 if available else 1), available)
        check(config.read_bytes() == sentinel and not (fixture / "plugins").exists(),
              "Version inspection changed configuration or installed a package")
    check(hashlib.sha256(host.read_bytes()).hexdigest() == binary, "Launcher bytes changed")
    check((not os.path.lexists(sidecar)) if payload is None else hashlib.sha256(sidecar.read_bytes()).hexdigest() == payload,
          "The fixture payload did not remain unchanged")
    return {"target": target, "platform": platform, "mode": mode, "hostSha256": binary,
            "versionBrowseSha256": payload, "nativeProcess": True, "nativeDesktopUi": False}


def probe_saves_preset(host, target, mode):
    """doctor must not call a preset healthy when its official display program is gone."""
    platform = native_platform()
    check(target != "wpf" or platform == "windows", "Native WPF process verification requires Windows")
    check(host.is_file(), "Supply the built native launcher or its Avalonia .dll with dependencies")
    launcher = ["dotnet", str(host)] if host.suffix.lower() == ".dll" else [str(host)]
    capability = "service.saves"
    catalog = host.parent / "official-runtime" / "save-catalog.json"
    if mode == "missing":
        check(not os.path.lexists(catalog), "The missing case needs a prepared host without the save catalog")
    else:
        check(catalog.is_file() and not catalog.is_symlink(), "Expected the official save catalog")
    binary = hashlib.sha256(host.read_bytes()).hexdigest()
    with tempfile.TemporaryDirectory(prefix="tipcl-saves-preset-") as directory:
        env = dict(os.environ, TIPCL_HOME=directory, TIPCL_NO_GAMEDIR_SCAN="1", TIPCL_SAFE_MODE="0",
                   DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")

        def run(*args, status=0):
            result = subprocess.run(launcher + ["--composition", *args], env=env,
                                    capture_output=True, cwd=directory, timeout=45)
            check(result.returncode == status,
                  f"{args[0]} returned {result.returncode}, expected {status}")
            report = decode(result.stdout.decode("utf-8-sig"))
            check(report["target"] == target and report["platform"] == platform,
                  "Unexpected desktop/platform from actual entry point")
            return report

        available = mode == "publisher"
        baseline = run("doctor", status=0 if available else 1)
        check(baseline["healthy"] == available, "Unexpected baseline composition health")
        check(baseline["runtime"]["saveCatalog"] == ("publisher" if available else "rescue"),
              "Baseline save catalog runtime kind is wrong")
        run("select", capability, "tipcl.saves.latest")
        report = run("doctor", status=0 if available else 1)
        check(report["selected"][capability] == "tipcl.saves.latest", "Preset selection did not stick")
        check(report["runtime"]["saveCatalog"] == ("preset" if available else "rescue"),
              "A preset without its official display program must report the rescue catalog")
        check(report["healthy"] == available,
              "A preset keeps inheriting a display program it does not own")
        check(report["missing"] == ([] if available else [capability]),
              "Wrong diagnostic for a preset without its official display program")
        run("revoke", capability)
        restored = run("doctor", status=0 if available else 1)
        check(restored["healthy"] == available and restored["runtime"]["saveCatalog"] == ("publisher" if available else "rescue"),
              "Revoking the preset did not restore the official catalog")
    check(hashlib.sha256(host.read_bytes()).hexdigest() == binary, "Launcher bytes changed")
    return {"target": target, "platform": platform, "mode": mode, "hostSha256": binary,
            "nativeProcess": True, "nativeDesktopUi": False}


def pack_verified(path, report):
    """Deliver only inert profiles from the verified checkout, never the fixture home."""
    target = report["target"]
    lock = (ROOT / (target + ".lock.json")).read_bytes()
    pins = decode(lock)["profiles"]
    check(pins == report["pins"], "Lock changed after verification")
    parts = {target + ".lock.json": lock,
             "host.sha256": (report["hostSha256"] + "\n").encode("ascii")}
    for name in IDS:
        data = (ROOT / (name + ".json")).read_bytes()
        check(hashlib.sha256(data).hexdigest() == pins[name], "Profile changed after verification")
        parts[name + ".json"] = data
    output = io.BytesIO()
    with ZipFile(output, "w") as archive:
        for name, data in sorted(parts.items()):
            item = ZipInfo(name)
            item.create_system = 3
            item.external_attr = 0o644 << 16
            archive.writestr(item, data, compress_type=ZIP_DEFLATED)
    with path.open("xb") as new_file:
        new_file.write(output.getvalue())


def tour(host, destination, report):
    """Prove a real mounted route, two slots and rollback in the same Avalonia window."""
    check(report["target"] == "avalonia", "Only the Avalonia host supports --visual-tour")
    script = Path(__file__).resolve().parent / "fixtures" / "composition-tour.json"
    check(script.is_file(), "Missing navigation fixture")
    destination = destination.resolve()
    destination.mkdir(exist_ok=False)
    with tempfile.TemporaryDirectory(prefix="tipcl-composition-ui-") as temp:
        home = Path(temp)
        (home / "config.json").write_bytes(b'{"homepage_mode":"blank","ui_dark":false,"first_run":false}')
        env = dict(os.environ, TIPCL_HOME=temp, TIPCL_NO_GAMEDIR_SCAN="1", TIPCL_SAFE_MODE="0",
                   DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")
        command = ["dotnet", str(host)] if host.suffix.lower() == ".dll" else [str(host)]

        def invoke(*args):
            proc = subprocess.run(command + [str(x) for x in args], cwd=temp, env=env,
                                  capture_output=True, timeout=150)
            check(proc.returncode == 0, "Composition tour command failed: " + args[0])
            if args[0] == "--composition":
                return decode(proc.stdout.decode("utf-8-sig"))

        # Re-import the exact inert archive a user receives, not application metadata.
        package = home / "example.zip"
        pack_verified(package, report)
        with ZipFile(package) as archive:
            check(set(archive.namelist()) == {name + ".json" for name in IDS} |
                  {"avalonia.lock.json", "host.sha256"}, "Unexpected archive member")
            check(archive.read("host.sha256").decode().strip() == report["hostSha256"], "Host drift")
            for name in IDS:
                contents = archive.read(name + ".json")
                check(hashlib.sha256(contents).hexdigest() == report["pins"][name], "Changed preset")
                (home / (name + ".json")).write_bytes(contents)

        status = invoke("--composition", "import", home / "replacement.json")
        check(status["active"] == "replacement", "Replacement import failed")
        invoke("--composition", "select", "slot.launch.news", "tipcl.launch.digest@1.0.0")
        invoke("--visual-tour", script, destination)
        result = decode((destination / "tour-result.json").read_bytes())
        summary = result["summary"]
        check(not result["parseProblems"] and summary == {"steps": 19, "ran": 19, "ok": 19, "fail": 0, "shots": 5},
              "Unexpected navigation or rollback results")
        expected = {row["capability"]: row["replacement"] for row in report["bindings"]}
        for key in ("page.launch", "slot.launch.news", "slot.download.sources"):
            expected[key] = next(row["before"] for row in report["bindings"] if row["capability"] == key)
        status = invoke("--composition", "doctor")
        check(status["selected"] == expected, "On-screen reset failed or changed an unrelated service")
        restored = invoke("--composition", "import", home / "default.json")
        check(restored["active"] == "default" and restored["healthy"], "Default import failed")
        check(hashlib.sha256(host.read_bytes()).hexdigest() == report["hostSha256"], "Host changed")
        return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", choices=("avalonia", "wpf"))
    parser.add_argument("--host", type=Path, help="Absolute or relative path to built .dll or native host")
    parser.add_argument("--check-locks", action="store_true", help="Data-only audit, not a substitute for the host run")
    parser.add_argument("--bundle-out", type=Path, help="Create an inert profile ZIP only after successful process tests")
    parser.add_argument("--tour", type=Path, help="New directory for the optional Avalonia navigation and rollback test")
    parser.add_argument("--versions-only", choices=("publisher", "missing", "corrupt"),
                        help="Run only the native version-browser process probe on a prepared stage")
    parser.add_argument("--saves-preset", choices=("publisher", "missing"),
                        help="Run only the preset-vs-official save display probe on a prepared stage")
    args = parser.parse_args()
    if args.versions_only and (args.check_locks or args.tour or args.bundle_out or not args.host or not args.target):
        parser.error("--versions-only requires a built --host and --target with no other mode")
    if args.versions_only:
        print(json.dumps(probe_version_browse(args.host.resolve(), args.target, args.versions_only), indent=2))
        return
    if args.saves_preset:
        if not args.host or not args.target:
            parser.error("--saves-preset requires a built --host and --target")
        print(json.dumps(probe_saves_preset(args.host.resolve(), args.target, args.saves_preset), indent=2))
        return
    if args.tour and (args.check_locks or args.target != "avalonia" or not args.host):
        parser.error("--tour requires --target avalonia and a built --host")
    if args.bundle_out and (args.check_locks or args.bundle_out.suffix.lower() != ".zip"):
        parser.error("--bundle-out requires a .zip filename and an actual host run")
    if args.check_locks:
        print(json.dumps({"sourceOnly": True, "pins": verify_locks()[0]}))
    elif args.host and args.target:
        report = exercise(args.host.resolve(), args.target)
        if args.tour:
            report["tour"] = tour(args.host.resolve(), args.tour, report)
        if args.bundle_out:
            pack_verified(args.bundle_out, report)
        print(json.dumps(report, indent=2))
    else:
        parser.error("Supply --host and --target (or --check-locks for the source-only check)")


if __name__ == "__main__":
    main()
