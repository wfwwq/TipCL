#!/usr/bin/env python3
"""Fault-inject isolated copies of both built test hosts. No application or user data is touched."""
import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PLANS = ("settings-search", "update-notice", "language", "first-run", "game-location", "appearance")
CASES = {
    "avalonia": {
        "ColdReviewedZipUsesOnlyItsOwnRulesAndFailsClosed": 5,
        "AppearanceRulesRefreshTheThemePickerAndRenderTheSelectedPalette": 1,
        "LocationPreviewNeedsConfirmationAndRejectsARevokedChoice": 1,
        "LanguagePlanRebindsLivePreviewAndPersistsOnlyUserSelections": 1,
        "QuickSetupRequiresAPresetClickAndRevokingAnOpenWizardDoesNotSave": 1,
        "SettingsProviderSwitchInvalidatesOldClickAndQueuedFocusAndPreservesDraft": 1,
        "RealStartupSequenceHonorsConsentAndDiscardsRevokedOrDisabledResults": 1,
    },
    "wpf": {"ReviewedZipRemainsIndependentAtColdStartAndRevocation": 4},
}


def exercise(client, build, results):
    cases = dict(CASES[client], ReviewedPackageChoosesQuietHoursAndNotificationsIndependentlyOfStock=1,
                 ReviewedThemeRulesLimitBothStoredAndImportedPackagesAtColdStart=1,
                 ExistingOnlyLocationRulesSurviveRestartAndGuardBothWriteRoutes=1,
                 LanguagePackageControlsTheRealBridgeAfterRestartAndRevocation=4,
                 ReviewedWizardChangesTheFlowWithoutImplicitOrHiddenWrites=1)
    filters = "|".join("FullyQualifiedName~" + case for case in cases)
    with tempfile.TemporaryDirectory(prefix="tipcl-plans-") as tmp:
        root = Path(tmp)
        original = ROOT / ("windos" if client == "wpf" else "") / "tests/TipCL.Tests/bin" / build / "net8.0"
        folder = shutil.copytree(original, root / "runner")
        for name in PLANS:
            example = Path("plugins/examples") / ("rule-" + name)
            shutil.copytree(ROOT / example, root / example)
        for mode in ("missing", "corrupt", "publisher"):
            env = os.environ.copy()
            for name in PLANS:
                target = folder / "official-runtime" / (name + ".json")
                payload = (ROOT / "official" / name / "default.json").read_bytes()
                if mode == "missing":
                    if target.read_bytes() != payload:
                        raise RuntimeError("Built output differs from the checked-in default: " + name)
                    target.unlink()
                elif mode == "corrupt":
                    # Valid JSON and semantics, wrong digest. A syntax-only check must fail this case.
                    target.write_bytes(payload + b" ")
                else:
                    target.write_bytes(payload)
                env["TIPCL_TEST_" + name.replace("-", "_").upper()] = mode
            name = client + "-" + mode + ".trx"
            subprocess.run(["dotnet", "vstest", str(folder / "TipCL.Tests.dll"),
                            "--TestCaseFilter:" + filters, "--Logger:trx;LogFileName=" + name,
                            "--ResultsDirectory:" + str(results)], env=env, cwd=folder, check=True)
            trace = (results / name).read_bytes()
            runs = ET.fromstring(trace).findall(".//{*}UnitTestResult")
            counts = Counter(row.attrib["testName"].split("(")[0].split(".")[-1] for row in runs)
            if counts != cases or any(r.attrib["outcome"] != "Passed" for r in runs):
                raise RuntimeError("Wrong test count or result: " + repr(counts))
            print(json.dumps(dict(client=client, mode=mode, passed=len(runs),
                                  sha256=hashlib.sha256(trace).hexdigest())), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--results", type=Path, required=True, help="New output directory for TRX files")
    parser.add_argument("--build", choices=("Release", "Debug"), default="Release")
    parser.add_argument("--client", choices=CASES)
    args = parser.parse_args()
    args.results.mkdir(parents=True, exist_ok=False)
    for target in [args.client] if args.client else CASES:
        exercise(target, args.build, args.results.resolve())
