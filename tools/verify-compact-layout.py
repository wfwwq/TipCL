#!/usr/bin/env python3
"""Exercise the actual compact pack, all desktop routes and restart/rollback on Avalonia.

Uses the launcher's synthetic fixture, visual-tour network guard and a new temp
home. Never point it at a user profile. Build the matching catalog first with
tools/package-extensions.py avalonia. No third-party Python dependencies.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
PACK = "tipcl.simple-layout"
ROUTES = ("launch", "library", "instance", "download", "settings",
          "account", "multiplayer", "ai", "tasks", "plugins")
SWITCH = "SwitchSimpleLayout"


# Check rendered content as well as shell mode. A visible mode switch alone
# does not prove that a provider reached the active page.
CONTROLS = {
    "launch": ("CompactLaunchTools", "SimpleLaunchDetails"),
    "library": ("ManageGameDirectories", "SimpleImports"),
    "instance": ("ManageVersionMore",),
    "download": ("SimpleVersionFilter",),
    "settings": ("SimpleSettingsQuick", "SimpleSettings_game", "SimpleSettingsTools"),
    "account": ("SimpleAccountMethods",),
    "multiplayer": ("CompactNetworkSettings", "CompactNetworkInfo"),
    "ai": ("SimpleAssistantStatus", "SimpleAiMore"),
    "tasks": ("SimpleListHeader", "SimpleTaskDownload"),
}


def verify_controls(folder, screenshot):
    route = screenshot.stem.removesuffix("-full")
    compact = folder.name in {"compact", "narrow"} and not screenshot.stem.endswith("-full")
    tree = screenshot.with_suffix(".tree.txt").read_text(encoding="utf-8")
    context = f"{folder.name}/{screenshot.name}"
    for control in CONTROLS.get(route, ()):
        require((f"#{control} " in tree) == compact, f"{context}: unexpected {control} state")
    if route == "launch":
        require("#HomeCard_hero " in tree, f"{context}: missing launch card")
        require(("#HomeCard_news " in tree) != compact, f"{context}: wrong first-run cards")
    if route == "plugins":
        require("wfwwq/TipCL · v" in tree and "从文件安装" in tree, f"{context}: missing extension catalog")


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def verify(host, catalog, out):
    command = ["dotnet", str(host)] if host.suffix.lower() == ".dll" else [str(host)]
    metadata = read(catalog)
    require(metadata["target"] == "avalonia" and host.is_file(), "Use an Avalonia host and matching catalog")
    item, = [p for p in metadata["packs"] if p["id"] == PACK]
    path = catalog.with_name(item["file"])
    require(not path.is_symlink() and digest(path) == item["sha256"], "Pack checksum mismatch")
    out.mkdir(parents=True, exist_ok=False)
    results = {"pack": digest(path), "host": digest(host), "routes": list(ROUTES), "runs": {}}
    with tempfile.TemporaryDirectory(prefix="tcl-") as td:
        temp = Path(td)
        home = temp / "home"
        home.mkdir()
        env = dict(os.environ, TIPCL_HOME=str(home), TIPCL_NO_GAMEDIR_SCAN="1", TIPCL_SAFE_MODE="0")

        def run(*args):
            proc = subprocess.run([*command, *map(str, args)], cwd=temp, env=env, timeout=180,
                                  text=True, capture_output=True, encoding="utf-8", errors="replace")
            if proc.returncode:
                print("\n".join(line for line in proc.stdout.splitlines() if "FAIL" in line))
                raise RuntimeError(f"{args[0]} failed: {proc.returncode}\n{proc.stderr[-800:]}")
            return proc.stdout

        def state(installed, enabled):
            rows = [json.loads(line) for line in run("--extensions", "doctor").splitlines() if line.strip()]
            row, = [r for r in rows if r["Id"] == PACK]
            require(row["Installed"] == installed and row["Enabled"] == row["Active"] == enabled
                    and not row["RestartRequired"] and not row["Problem"], "Unexpected pack state")
            require(all(not r["Installed"] for r in rows if r != row), "Unrelated pack installed")

        def tour(name, steps, fixture=False, narrow=False):
            script = temp / "tour.json"
            script.write_text(json.dumps({
                "width": 720 if narrow else 1080, "height": 480 if narrow else 680,
                "theme": "dark" if narrow else "light", "fixture": fixture,
                "settleMs": 125, "steps": steps
            }), encoding="utf-8")
            folder = out / name
            run("--visual-tour", script, folder)
            report = read(folder / "tour-result.json")
            summary = report["summary"]
            require(summary["ok"] == summary["ran"] == len(steps) and summary["fail"] == 0,
                    f"{name}: unsuccessful tour; inspect {folder}")
            require(not report["shellOpensSuppressed"], f"{name}: unplanned external action")
            for step in report["steps"]:
                if step["Shot"]:
                    screenshot = folder / step["Shot"]
                    require(screenshot.stat().st_size > 10240, f"{screenshot.name}: blank screenshot?")
                    verify_controls(folder, screenshot)
            results["runs"][name] = summary
            print(name, summary, flush=True)

        def mode(compact):
            if compact is None:
                return [{"op": "expect", "name": SWITCH, "absent": True}]
            return [{"op": "expect", "name": SWITCH},
                    {"op": "expect", "text": "简洁" if compact else "完整"}]

        def pages(compact, alternate=False):
            steps = []
            for route in ROUTES:
                steps += [{"op": "navigate", "page": route}, *mode(compact), {"op": "shot", "name": route}]
                if alternate:
                    steps += [toggle, *mode(False), {"op": "shot", "name": route + "-full"},
                              toggle, *mode(True)]
            return steps

        def saved():
            return read(home / "config.json").get("ui_prefs", {}).get("simple_layout")

        toggle = {"op": "click", "name": SWITCH}
        tour("standard", pages(None), fixture=True)
        config = read(home / "config.json")
        accounts = read(home / "accounts.json")
        state(False, False)
        run("--extensions", "install", path)
        state(True, False)
        run("--extensions", "enable", PACK)
        state(True, True)
        tour("compact", [*pages(True, alternate=True), toggle, *mode(False)])
        require(saved() is False, "Full layout choice was not saved")
        tour("restart", [*mode(False), toggle, *mode(True),
                         {"op": "navigate", "page": "tasks"},
                         {"op": "click", "name": "SimpleTaskDownload"},
                         {"op": "expect", "name": "SimpleVersionFilter"}])
        require(saved() is True, "Compact layout choice was not saved")
        tour("narrow", pages(True), narrow=True)
        run("--extensions", "disable", PACK)
        state(True, False)
        tour("disabled", pages(None))
        run("--extensions", "enable", PACK)
        tour("reactivated", mode(True))
        run("--extensions", "uninstall", PACK)
        state(False, False)
        tour("removed", mode(None))
        after = read(home / "config.json")
        for key in ("instances_dir", "default_instance", "ui_notes", "auto_check_update"):
            require(config.get(key) == after.get(key), "Changed profile value: " + key)
        require(read(home / "accounts.json") == accounts, "Account data changed")
        require(saved() is True, "Uninstall unexpectedly forgot the layout choice")
        results["verified"] = True
        (out / "summary.json").write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=Path, default=ROOT / "src/TipCL.App/bin/Release/net8.0/TipCL.App.dll")
    parser.add_argument("--catalog", type=Path, default=ROOT / "dist/extensions/avalonia/catalog-avalonia.json")
    parser.add_argument("--out", type=Path, required=True, help="New directory for private QA screenshots and reports")
    args = parser.parse_args()
    verify(args.host.resolve(), args.catalog.resolve(), args.out.resolve())
