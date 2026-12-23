"""Check that repository discovery keeps tracked paths and prunes test output."""

import argparse
from pathlib import Path
import os
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from unittest.mock import patch

from repository_discovery import CHECKPOINT_RECEIPT, _repository_files, checkpoint_files, source_files


ROOT = Path(__file__).resolve().parents[1]
GENERATED_DIRS = (
    ".agents",
    ".aws",
    ".codex",
    "Game/Builds",
    "Game/Build",
    "Game/Library",
    "Game/.gradle",
    "Game/Il2CppOutputProject",
    "Game/TestResults",
    "Game/.dotnet",
    "Game/.cxx",
    "Game/.vscode",
    "tools/audio-workbench/node_modules",
    "tools/audio-workbench/.test-bin",
    "tools/audio-audition-matrix/.venv",
    "tools/audio-audition-matrix/bin",
    "tools/audio-audition-matrix/obj",
    "tools/audio-audition-matrix/TestResults",
    "tools/.pytest_cache",
    "reports/branch-audit/pricing",
    "reports/audio-previews/one-run",
    "reports/audio-pop-comparison/one-run",
    "reports/audio-matrix-20261015/effects-render-harness",
    "reports/audio-matrix-20261015/copied-audition",
    "reports/unity-audio-reference-20261021/inputs",
    "reports/unity-audio-reference-20261021/copied-capture",
    "reports/custom-audio-reference/inputs",
    "reports/audio-corrected-stats-20261021/reference/inputs",
    "reports/audio-replay-modes-20261021/copied-capture",
    "reports/audio-signal-diagnostics-20261021/copied-capture",
    "reports/race-audio-audition/copied-player",
    "reports/shared-backfire-audition-20261020/copied-audition",
    "reports/afterfire-envelope-preview-20261021/copied-capture",
    "reports/afterfire-bangs-20261021/copied-capture",
    "reports/afterfire-preset-fidelity-20261021/copied-capture",
    "reports/tempest-envelope-sequence-20261021/copied-capture",
    "reports/roster-cel-v1/copied-verification",
    "reports/player-fixtures",
    "reports/player-fixtures/s10b-setup-load-activation-fixture",
    "reports/player-fixtures/s10c-schema8-20261222-231226-533",
    "reports/player-fixtures/s10c-schema7-checkout-20261222-231226-533",
    "reports/player-fixtures/s10c-schema8-checkout-20261222-231226-533",
    "reports/save-refactor/S10C/selected-package-20261222-231226-533",
    "reports/scene-fixtures",
    "reports/interface-screenshots",
    "reports/interface-comparison",
    "reports/screenshot-tool-fixture",
    "reports/race-exit-regression",
    "reports/shop-responsive-20261019/copied-run",
    "reports/validation-batches",
    "reports/validation-batches/functional-20261215-120000-000-1/copied-project",
    "reports/audio-settings-fixtures/standalone-audio",
    "reports/copied-run/reports/audio-settings-fixtures",
    "reports/copied-run/reports/player-fixtures",
    "reports/copied-run/reports/scene-fixtures",
    "reports/copied-run/reports/interface-screenshots",
    "reports/copied-run/reports/interface-comparison",
    "reports/copied-run/reports/screenshot-tool-fixture",
    "reports/copied-run/reports/validation-batches",
    "reports/copied-run/reports/save-refactor/S06D2B1L1D",
    "reports/copied-run/reports/save-refactor/s06-scaled-save-fixtures",
    "reports/copied-run/reports/save-refactor/diagnostic-reader",
    "reports/copied-run/reports/phases/3h",
    "reports/copied-run/docs",
    "reports/copied-run/tools",
    "reports/copied-run/art",
    "reports/copied-run/.git",
    "reports/copied-run/.agents",
    "reports/copied-run/.codex",
    "reports/copied-run/.codex-remote-attachments",
    "reports/copied-run/.aws",
    "reports/condition-afterfire-20261021/reports/audio-previews",
    "reports/runtime-audio-20261020/reports/save-refactor/S07ReceiptProbe",
    "reports/copied-run/Game/Assets",
    "reports/copied-run/Game/Packages",
    "reports/copied-run/Game/ProjectSettings",
    "reports/copied-run/renamed-project/Assets",
    "reports/copied-run/renamed-project/Packages",
    "reports/copied-run/renamed-project/ProjectSettings",
    "reports/copied-run/renamed-project/Library/Bee/Il2CppOutputProject",
    "reports/copied-run/renamed-project/Temp",
    "reports/copied-run/renamed-project/Logs",
    "reports/copied-run/renamed-project/UserSettings",
    "reports/copied-run/renamed-project/Builds",
    "reports/another-run/renamed-project/Build",
    "reports/copied-run/renamed-project/build",
    "reports/copied-run/renamed-project/MemoryCaptures",
    "reports/copied-run/renamed-project/Recordings",
    "reports/copied-run/renamed-project/.utmp",
    "reports/copied-run/renamed-project/.cxx",
    "reports/copied-run/renamed-project/.gradle",
    "reports/copied-run/renamed-project/.venv",
    "reports/copied-run/Player/Il2CppOutputProject",
    "reports/copied-run/Player/DragLab-Diagnostics_Data/StreamingAssets",
    "reports/copied-run/Player/DragLab-Diagnostics_BackUpThisFolder_ButDontShipItWithYourGame",
    "reports/copied-run/Player/DragLab-Diagnostics_BurstDebugInformation_DoNotShip",
    "reports/copied-run/tools/.test-bin",
    "reports/copied-run/TestResults",
    "reports/copied-run/viewer/node_modules",
    "reports/save-refactor/S07ReceiptProbe",
    "reports/save-refactor/S07LIVE/diagnostic-s10b-schema7-fixture",
    "reports/save-refactor/S09C/engine-rebuild-migration-cutover-fixture",
    "reports/save-refactor/S09E/scoped-windows-20261207-022631142",
    "reports/save-refactor/S09E/inventory-sale-20261215-160000-000",
    "reports/save-refactor/S10A/tune-storage-20261215-120000-000",
    "reports/save-refactor/S10B/blueprint-codec-fixture",
    "reports/save-refactor/S10B/blueprint-codec-windows-fixture",
    "reports/save-refactor/S10B/blueprint-migration-fixture",
    "reports/save-refactor/S10B/blueprint-migration-windows-fixture",
    "reports/save-refactor/S10B/blueprint-writer-windows-fixture",
    "reports/save-refactor/S10B/blueprint-handoff-fixture",
    "reports/save-refactor/S10B/blueprint-handoff-windows-fixture",
    "reports/save-refactor/S10B/blueprint-handoff-cutover-fixture",
    "reports/save-refactor/S10B/setup-preview-staged-apply-fixture",
    "reports/save-refactor/S10B/setup-load-storage-fixture",
    "reports/save-refactor/S10B/setup-load-activation-fixture",
    "reports/save-refactor/S10C/vehicle-purchase-transfer-fixture",
    "reports/save-refactor/S10C/typed-market-layout-fixture",
    "reports/save-refactor/S10C/vehicle-purchase-market-fixture-20261214-131842417",
    "reports/save-refactor/S10C/vehicle-purchase-market-package-20261214-131842417",
    "reports/save-refactor/S10C/schema8-vehicle-codec-20261214-170904-371",
    "reports/save-refactor/S10C/schema8-codec-package-20261214-170904-371",
    "reports/save-refactor/S10C/schema8-migration-20261214-181244-018",
    "reports/save-refactor/S10C/schema8-migration-package-20261214-181244-018",
    "reports/save-refactor/S10C/schema8-reconcile-package-20261214-182015-228",
    "reports/save-refactor/S10C/schema8-writer-package-20261215-094516-334",
    "reports/save-refactor/S10C/schema8-migration-20261215-094516-334/writer",
    "reports/save-refactor/S10C/schema8-handoff-20261215-112900-150",
    "reports/save-refactor/S10C/schema8-handoff-package-20261215-112900-150",
    "reports/save-refactor/S10C/schema8-recovery-20261215-120000-000",
    "reports/save-refactor/S10C/schema8-recovery-package-20261215-120000-000",
    "reports/save-refactor/S10C/tune-apply-schema8-20261215-120000-000",
    "reports/save-refactor/S10C/tune-apply-package-20261215-120000-000",
    "reports/save-refactor/S10C/setup-load-storage-20261215-151600-000",
    "reports/save-refactor/S10C/setup-load-package-20261215-151600-000",
    "reports/save-refactor/S10C/schema8-inventory-sale-20261215-160000-000",
    "reports/save-refactor/S10C/inventory-sale-package-20261215-160000-000",
    "reports/save-refactor/S10C/schema8-rebuild-20261215-170000-000",
    "reports/save-refactor/S10C/rebuild-package-20261215-170000-000",
    "reports/save-refactor/S10C/schema8-checkout-20261216-010000-000",
    "reports/save-refactor/S10C/checkout-package-20261216-010000-000",
    "reports/save-refactor/S10C/schema8-hold-20261216-020000-000",
    "reports/save-refactor/S10C/hold-package-20261216-020000-000",
    "reports/save-refactor/S10C/schema8-move-20261216-030000-000",
    "reports/save-refactor/S10C/move-package-20261216-030000-000",
    "reports/save-refactor/S10C/schema8-member-20261217-010000-000",
    "reports/save-refactor/S10C/member-package-20261217-010000-000",
    "reports/save-refactor/S10C/schema8-refill-20261217-020000-000",
    "reports/save-refactor/S10C/refill-package-20261217-020000-000",
    "reports/save-refactor/S07AUX/diagnostic-schema8-refill-20261217/v3",
    "reports/save-refactor/S07LEASE/diagnostic-flush-20261219-010000-000-regressions",
    "reports/save-refactor/S10C/flush-package-20261219-010000-000",
    "reports/save-refactor/S10C/schema8-oil-20261220-010000-000",
    "reports/save-refactor/S10C/oil-package-20261220-010000-000",
    "reports/save-refactor/S10C/schema8-finish-20261221-010000-000",
    "reports/save-refactor/S10C/schema8-garage-20261221-010000-000",
    "reports/save-refactor/S10C/schema8-reservations-20261222-020000-000",
    "reports/save-refactor/S10C/schema8-jobs-20261222-020000-000",
    "reports/save-refactor/S10C/jobs-package-20261222-020000-000",
    "reports/save-refactor/S10C/schema8-engines-20261222-020000-000",
    "reports/save-refactor/S10C/engines-package-20261222-020000-000",
    "reports/save-refactor/S10C/garage-package-20261221-010000-000",
    "reports/save-refactor/S10C/finish-package-20261221-010000-000",
    "reports/save-refactor/S10C/schema8-race-20261221-010000-000",
    "reports/save-refactor/S10C/race-package-20261221-010000-000",
    "reports/save-refactor/S07LEASE/diagnostic-race-20261221-010000-000-regressions",
    "reports/save-refactor/S10C/schema8-fuel-20261217-030000-000",
    "reports/save-refactor/S10C/fuel-package-20261217-030000-000",
    "reports/v8-backfire-matrix-20261020/copied-run",
    "reports/bison-backfire-versions-20261020/copied-run",
    "reports/intake-levels-20261020/minus15db/copied-run",
)
VERSIONED_EVIDENCE = "reports/save-refactor/S06D2B1L1D/PHYSICAL_REACHABLE_MEMBERS.tsv"
MIXTURE_EVIDENCE = "reports/mixture-backfire-20261020/case-summary.csv"
CORRECTED_AUDIO_EVIDENCE = (
    "reports/audio-corrected-stats-20261021/reference/rebased-inputs-matrix.csv",
    "reports/audio-corrected-stats-20261021/diagnostics/verification.txt",
)
INTAKE_LEVEL_EVIDENCE = (
    "reports/intake-levels-20261020/minus15db/verification.txt",
    "reports/intake-levels-20261020/minus9db/verification.txt",
)
NESTED_EVIDENCE = (
    "reports/condition-afterfire-20261021/reports/audio-verification.txt",
    "reports/runtime-audio-20261020/reports/audio-verification.txt",
)
GENERATED_FILES = (
    "Game/Assets/Thumbs.db",
    "art/.DS_Store",
    "reports/afterfire-bangs-20261021/raw-replay.txt",
    "reports/afterfire-preset-fidelity-20261021/capture-manifest.json",
    "Game/Assets/Resources/PerformanceTestRunInfo.json",
    "Game/Assets/Resources/PerformanceTestRunInfo.json.meta",
    "Game/Assets/Resources/PerformanceTestRunSettings.json",
    "Game/Assets/Resources/PerformanceTestRunSettings.json.meta",
    "Game/sysinfo.txt",
    "Game/local-ide-settings.csproj.user",
    "Game/local-ide-settings.suo",
    "reports/unity-suite-results.csv",
    "reports/service-fluids/manual-batch.tsv.results.tsv",
    "reports/audio-pressure-batch.txt",
    "reports/race-timing-audit/failed-diagnostic.txt",
    "reports/part-statistics-fixes-20261021/remaining-regression-verification.txt",
    "reports/phases/3g/fresh-career-loss-diagnostic.txt",
    "reports/flywheel-manual-diagnostic.csv",
    "reports/flywheel-upgrade-diagnostic.csv",
    "reports/bench-abuse/juniper-failure.csv",
    "reports/bench-abuse/juniper-failure.json",
    "reports/bench-abuse/replay-original.json",
    "reports/bench-abuse/replay-decoded-start.json",
    "reports/phases/2a/baseline.csv",
    "reports/phases/2a/juniper-baseline.json",
    "reports/phases/2e/juniper-roundtrip-trace.csv",
    "reports/phases/2e/juniper-roundtrip-original.json",
    "reports/phases/2e/juniper-replay.json",
    "reports/phases/2h/juniper-asphalt-spin.csv",
    "reports/phases/2h/original.csv",
    "reports/phases/2h/decoded.csv",
    "reports/phases/2h/original.json",
    "reports/phases/2h/decoded.json",
    "reports/phases/2i/juniper-fuel.csv",
    "reports/phases/2j/juniper-compound-2-road.csv",
    "reports/phases/2j/juniper-tires.csv",
    "reports/phases/2j/burnout.json",
    "reports/phases/2j/physical-tire-failure.json",
    "reports/service-fluids/original.csv",
    "reports/service-fluids/replay.csv",
    "reports/exhaust-waveguide-20261022/reference-cases.json",
    "reports/v8-backfire-matrix-20261020/verification.txt",
    "reports/v8-backfire-matrix-20261020/independent-verification.txt",
    "reports/v8-backfire-matrix-20261020/upstream-verification.txt",
    "reports/v8-backfire-matrix-20261020/jobs.json",
    "reports/v8-backfire-matrix-20261020/csharp-manifest.json",
    "reports/bison-backfire-versions-20261020/manifest.json",
    "reports/natural-intake-20261020/manifest.json",
    "reports/intake-body-20261020/manifest.json",
    "reports/intake-rush-20261020/manifest.json",
    "reports/intake-levels-20261020/minus15db/manifest.json",
    "reports/intake-levels-20261020/minus27db/verification.txt",
    "reports/isolated-backfire-sources-20261020/exhaust-impulse.f64",
    "reports/exhaust-waveguide-20261022/impulse-48000-open-50.f64",
    "reports/audio-matrix-20261015/CurrentDsp.cs",
    "reports/audio-matrix-20261015/cases.json",
    "reports/unity-audio-reference-20261021/03-i4-turbo-hiss.audio-trace.json",
    "reports/unity-audio-reference-20261021/index.html",
    "reports/audio-replay-modes-20261021/03-i4-turbo-hiss.audio-trace.json",
    "reports/audio-replay-modes-20261021/03-i4-turbo-hiss.html",
    "reports/audio-signal-diagnostics-20261021/03-i4-turbo-hiss.browser-controls.json",
    "reports/audio-signal-diagnostics-20261021/03-i4-turbo-hiss.diagnostic-manifest.json",
    "reports/audio-corrected-stats-20261021/index.html",
    "reports/audio-corrected-stats-20261021/reference/03-i4-turbo-hiss.audio-trace.json",
    "reports/audio-corrected-stats-20261021/modes/03-i4-turbo-hiss.html",
    "reports/audio-corrected-stats-20261021/diagnostics/03-i4-turbo-hiss.browser-controls.json",
    "reports/audio-corrected-stats-20261021/diagnostics/03-i4-turbo-hiss.diagnostic-manifest.json",
    "reports/custom-audio-reference/03-i4-turbo-hiss.audio-trace.json",
    "reports/custom-audio-reference/inputs/03-i4-turbo-hiss.current-hardware.json",
    "reports/custom-audio-reference/inputs/03-i4-turbo-hiss.race.json",
    "reports/custom-audio-reference/03-i4-turbo-hiss.html",
    "reports/custom-audio-reference/index.html",
    "reports/custom-audio-reference/workbench.html",
    "reports/custom-audio-reference/web/03-i4-turbo-hiss.browser-controls.json",
    "reports/custom-audio-reference/web/03-i4-turbo-hiss.diagnostic-manifest.json",
    "reports/race-audio-live-prepare.log",
    "reports/race-audio-live-build.log",
    "reports/unity-audio-reference-export.log",
    "reports/afterfire-lab-v3-20261021/reference-48000-0.f32",
    "reports/afterfire-lab-v3-20261021/pressure-48000-0.f32",
    "reports/afterfire-lab-v3-20261021/reference-manifest.json",
    "reports/race-audio-audition/01-i3-na.race.json",
    "reports/shared-backfire-audition-20261020/index.html",
    "reports/afterfire-envelope-preview-20261021/receipt.json",
    "reports/tempest-envelope-sequence-20261021/after-context.f32",
    "reports/roster-cel-v1/checks.tsv.results.tsv",
    "reports/copied-run/after-context.f32",
    "reports/copied-run/preview.flac",
    "reports/copied-run/chapters.cue",
    "reports/copied-run/DragLab.exe",
    "reports/copied-run/UnityPlayer.dll",
    "reports/copied-run/Assembly-CSharp.pdb",
    "reports/copied-run/verification-progress.txt",
    "reports/copied-run/integration-progress.txt",
    "reports/copied-run/resume-progress.txt",
    "reports/axle-failures/trace.csv",
    "reports/axle-failures/free-shaft-trace.csv",
    "reports/mixture-backfire-20261020/26-launch-hard-ignition-events.json",
    "reports/mixture-backfire-20261020/manifest.json",
    "reports/phases/3g/quote-before.json",
    "reports/phases/3g/quote-normalized.json",
    "reports/phases/3g/repeated-loss-loss-profile.json",
)
ROSTER = Path("Game/Assets/DragLab/Resources/Sprites/Vehicles/roster")
ROSTER_ASSET = ROSTER / "model/body-paint.png"
REQUIRED_PATHS = (
    "AGENTS.md",
    "Game/Assets/TestFixture.cs",
    "Game/Assets/Vehicle.asset",
    "Game/Assets/Tests/NestedFixture.cs",
    ROSTER_ASSET.as_posix(),
    "Game/Packages/manifest.json",
    "Game/ProjectSettings/ProjectVersion.txt",
    "docs/objective.md",
    "tools/Test-Example.ps1",
    "tools/audio-workbench/DragLab_Audio_Workbench_DrivetrainFix.html",
    "reports/phases/2a/before/legacy-earned-profile-v1.json",
    "reports/career-path-progress.txt",
    "reports/bench-abuse/verification.txt",
    "reports/phases/2e/physical-verification.txt",
    "reports/phases/2h/verification.txt",
    "reports/phases/2j/failure-verification.txt",
    "reports/service-fluids/matrix.csv",
    "reports/exhaust-waveguide-20261022/reference-parity.txt",
    "reports/phases/3g/repeated-loss-loss-diagnostic.txt",
    "reports/save-refactor/fixtures/cart-preview-legacy-trace-v1.txt",
    VERSIONED_EVIDENCE,
    "reports/audio-previews/README.md",
    "reports/audio-pop-comparison/README.md",
    "reports/audio-matrix-20261015/README.md",
    "reports/audio-matrix-20261015/coverage-matrix.csv",
    "reports/unity-audio-reference-20261021/README.md",
    "reports/unity-audio-reference-20261021/SHA256SUMS.txt",
    "reports/unity-audio-reference-20261021/comparison-matrix.csv",
    "reports/audio-replay-modes-20261021/verification.txt",
    "reports/audio-signal-diagnostics-20261021/measurement-matrix.csv",
    "reports/audio-corrected-stats-20261021/CHANGES.md",
    "reports/audio-corrected-stats-20261021/modes/README.md",
    "reports/custom-audio-reference/verification.txt",
    *CORRECTED_AUDIO_EVIDENCE,
    "reports/race-audio-audition/wav-manifest.csv",
    "reports/shared-backfire-audition-20261020/coverage-matrix.csv",
    "reports/afterfire-envelope-preview-20261021/selected-reactions-matrix.csv",
    "reports/afterfire-bangs-20261021/source-verification.txt",
    "reports/afterfire-preset-fidelity-20261021/fidelity-verification.txt",
    "reports/tempest-envelope-sequence-20261021/independent-verification.txt",
    "reports/v8-backfire-matrix-20261020/csharp-verification.txt",
    "reports/v8-backfire-matrix-20261020/unity-verification.txt",
    "reports/bison-backfire-versions-20261020/CHANGES.md",
    "reports/bison-backfire-versions-20261020/verification.txt",
    "reports/natural-intake-20261020/verification.txt",
    "reports/intake-body-20261020/artifact-verification.txt",
    "reports/intake-rush-20261020/verification.txt",
    "reports/intake-levels-20261020/CHANGES.md",
    *INTAKE_LEVEL_EVIDENCE,
    "reports/isolated-backfire-sources-20261020/verification.txt",
    "reports/roster-cel-v1/build-manifest.txt",
    "reports/afterfire-lab-v3-20261021/javascript-reference.txt",
    "reports/axle-failures/verification.txt",
    MIXTURE_EVIDENCE,
    "reports/shop-responsive-20261019/CHANGES.md",
    "reports/shop-responsive-20261019/before-timings.txt",
    "reports/shop-responsive-20261019/after-timings.txt",
    *NESTED_EVIDENCE,
    "reports/copied-run/verification.txt",
)


def listed_paths(output):
    return {path.replace("\\", "/").removeprefix("./")
            for path in output.decode("utf-8").split("\0") if path}


def discover(root, *, debug=False):
    if not debug:
        return {path.as_posix() for path in _repository_files(root)}, ""
    # Start from a visible parent so rg can prune ignored directory entries.
    command = ["rg", "--no-config", "--files", "--hidden", "--null", "--debug", "--", "."]
    run = subprocess.run(command, cwd=root, capture_output=True, check=True)
    return listed_paths(run.stdout), run.stderr.decode("utf-8").replace("\\", "/")


def check_unity_input_manifest(fixture):
    # Invoke the real command from a copied working directory. It must take its
    # input inventory from the original tree where the helper is installed.
    copy = fixture / "reports/copied-run/Game"
    script = fixture / "tools/repository_discovery.py"
    shutil.copyfile(ROOT / "tools/repository_discovery.py", script)
    ignored = ROSTER / "temporary/generated.png"
    copied = (copy / ROSTER_ASSET.relative_to("Game")).with_name("copied-body-paint.png")
    for path in (fixture / ignored, copied):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("Must never become a test input\n", encoding="utf-8")
    with (fixture / ".rgignore").open("a", encoding="utf-8") as rules:
        rules.write(f"\n/{ignored.parent.as_posix()}/\n")
    result = subprocess.run([sys.executable, "-B", str(script), "--unity-assets", ROSTER.as_posix(), ".png"],
                            cwd=copy, capture_output=True, check=True, encoding="utf-8")
    if result.stdout.splitlines() != [ROSTER_ASSET.relative_to("Game").as_posix()]:
        raise SystemExit("Unity source manifest scanned copied or ignored assets.")


def check_tracked_paths(root):
    visible, _ = discover(root)
    tracked = listed_paths(subprocess.check_output(["git", "ls-files", "-z"], cwd=root))
    missing = sorted(tracked - visible)
    if missing:
        raise SystemExit("Tracked paths missing from rg discovery:\n" + "\n".join(missing))
    return len(tracked)


def check_launcher_preflights(root):
    powershell = shutil.which("powershell.exe") if sys.platform == "win32" else None
    if not powershell:
        raise SystemExit("The launcher check requires Windows PowerShell.")

    # Exercise the actual scripts from outside the fixture's repository root.
    tool_dir = root / "tools"
    tool_dir.mkdir(parents=True)
    launchers = (
        ("Invoke-Unity.ps1", "-Action", "SceneCheck", "-EditorPath", sys.executable),
        ("Run-Validation.ps1",),
        ("Test-RaceAudio.ps1",),
        ("Export-UnityAudioReference.ps1",),
        ("Test-SliceThreeIntegration.ps1", "-NativeOnly", "-SkipBuild"),
        ("Test-NativeMenu.ps1", "-TypedCheckoutOnly", "-Schema8", "-FixtureName", "s10c-schema8-checkout-fixture"),
        ("Save-PhaseCheckpoint.ps1", "-Phase", "3h"),
    )
    for name in ("check_repository_discovery.py", "repository_discovery.py",
                 *(launcher[0] for launcher in launchers)):
        shutil.copyfile(ROOT / "tools" / name, tool_dir / name)
    subprocess.run(["git", "init", "-q"], cwd=root, check=True)
    (root / "source.cs").touch()
    subprocess.run(["git", "add", "--", "source.cs"], cwd=root, check=True)

    # Keep an unexpected bypass from reaching an installed Unity editor.
    environment = {**os.environ, "LOCALAPPDATA": str(root / "no-installed-cli")}
    for rule, diagnostic in ((None, "Repository discovery requires"),
                             ("[broken-bracket\n", "[broken-bracket"),
                             ("/source.cs\n", "Tracked paths missing from rg discovery")):
        if rule is not None:
            (root / ".rgignore").write_text(rule, encoding="utf-8")
        for name, *arguments in launchers:
            command = [powershell, "-NoProfile", "-File", str(tool_dir / name), *arguments]
            rejected = subprocess.run(command, cwd=tool_dir, env=environment, capture_output=True, timeout=30)
            if (rejected.returncode == 0 or (root / "reports").exists()
                    or diagnostic.encode("utf-8") not in rejected.stderr
                    or b"Fix the discovery rules before" not in rejected.stderr):
                raise SystemExit(f"{name} did not stop on {diagnostic!r}:\n"
                                 + rejected.stderr.decode("utf-8", errors="replace"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--preflight", action="store_true", help="Only verify the live tracked inventory.")
    mode.add_argument("--with-launcher", action="store_true", help="Also exercise Windows validation and checkpoint scripts.")
    options = parser.parse_args()
    tracked_count = check_tracked_paths(ROOT)
    if options.preflight:
        print(f"PASS: {tracked_count} tracked paths visible to repository discovery")
        return
    rules_path = ROOT / ".rgignore"

    # Exercise the rules on a clean checkout even if it has no local run outputs.
    with TemporaryDirectory(prefix="draglab-discovery-") as temp:
        fixture = Path(temp)
        if options.with_launcher:
            check_launcher_preflights(fixture / "launcher-checkout")
            fixture = fixture / "discovery-rules-fixture"
            fixture.mkdir()
        with patch("repository_discovery.subprocess.run") as scan:
            try:
                checkpoint_files(fixture)
            except FileNotFoundError as error:
                if str(fixture / ".rgignore") not in str(error):
                    raise
            else:
                raise SystemExit("Source discovery accepted a checkout without .rgignore.")
            scan.assert_not_called()

        shutil.copyfile(rules_path, fixture / ".rgignore")
        subprocess.run(["git", "init", "-q"], cwd=fixture, check=True)
        for path in REQUIRED_PATHS:
            sentinel = fixture / path
            sentinel.parent.mkdir(parents=True, exist_ok=True)
            sentinel.write_text("Required test input or evidence\n", encoding="utf-8")
        for directory in GENERATED_DIRS:
            sentinel = fixture / directory / "run" / "sentinel.md"
            sentinel.parent.mkdir(parents=True, exist_ok=True)
            sentinel.write_text("Generated test output\n", encoding="utf-8")
        for path in GENERATED_FILES:
            sentinel = fixture / path
            sentinel.parent.mkdir(parents=True, exist_ok=True)
            sentinel.write_text("Generated test output\n", encoding="utf-8")

        # Probe the root search rules on their own so Git cannot mask a missing
        # directory prune or generated-file exclusion.
        visible, trace = discover(fixture, debug=True)
        for directory in GENERATED_DIRS:
            sentinel = (Path(directory) / "run" / "sentinel.md").as_posix()
            if sentinel in visible:
                raise SystemExit(f"Generated directory exposed source-like content: {sentinel}")
            if not any(f"ignoring ./{parent.as_posix()}: Ignore(" in trace
                       for parent in (Path(directory), *Path(directory).parents)):
                raise SystemExit(f"rg did not prune generated directory: {directory}")
            if f"ignoring ./{directory}/run/" in trace:
                raise SystemExit(f"rg visited files inside generated directory: {directory}")
        expected = {".rgignore", *REQUIRED_PATHS}
        missing = sorted(expected - visible)
        if missing:
            raise SystemExit("Required paths hidden by .rgignore:\n" + "\n".join(missing))
        leaked = set(GENERATED_FILES) & visible
        if leaked:
            raise SystemExit("Generated files exposed by .rgignore:\n" + "\n".join(sorted(leaked)))

        # Then cover the combined rules as they run in the real repository.
        shutil.copyfile(ROOT / ".gitignore", fixture / ".gitignore")
        visible, _ = discover(fixture)
        expected.add(".gitignore")
        if visible != expected:
            raise SystemExit(
                "Missing fixture paths:\n" + "\n".join(sorted(expected - visible))
                + "\nUnexpected fixture paths:\n" + "\n".join(sorted(visible - expected))
            )

        assets = fixture / "Game/Assets"
        ignored_source = assets / "Ignored.cs"
        ignored_folder = assets / "Generated/nested"
        ignored_folder.mkdir(parents=True)
        (ignored_folder / "Generated.cs").write_text("Generated C# source\n", encoding="utf-8")
        ignored_source.write_text("Generated C# source\n", encoding="utf-8")
        subprocess.run(
            ["git", "add", "--force", "--", VERSIONED_EVIDENCE, MIXTURE_EVIDENCE,
             *NESTED_EVIDENCE, *CORRECTED_AUDIO_EVIDENCE, *INTAKE_LEVEL_EVIDENCE],
            cwd=fixture, check=True,
        )
        extra_receipt = Path(VERSIONED_EVIDENCE).with_name("pre-query-domain-sha256.txt")
        (fixture / extra_receipt).write_text("Untracked local evidence\n", encoding="utf-8")
        receipt = fixture / CHECKPOINT_RECEIPT
        receipt.parent.mkdir(parents=True, exist_ok=True)
        receipt.write_text("Prior archive integrity receipt\n", encoding="utf-8")
        config = fixture / "personal-rg-config"
        config.write_text("--no-ignore\n--glob=*.cs\n", encoding="utf-8")
        with (fixture / ".rgignore").open("a", encoding="utf-8") as rules:
            rules.write("\n/Game/Assets/Ignored.cs\n/Game/Assets/Generated/\n")
        # Keep the ripgrep override in its subprocess. Rebuilding os.environ
        # on Windows can drop empty inherited Git config values.
        run = subprocess.run

        def run_with_rg_config(command, **options):
            if command[0] == "rg":
                options["env"] = {**os.environ, "RIPGREP_CONFIG_PATH": str(config)}
            return run(command, **options)

        with patch("repository_discovery.subprocess.run", side_effect=run_with_rg_config):
            direct = source_files(fixture, assets, ".cs")
            nested = source_files(fixture, assets, ".cs", recursive=True)
            vehicles = source_files(fixture, assets, ".asset")
            ignored = source_files(fixture, ignored_folder, ".cs", recursive=True)
            snapshot_paths = set(checkpoint_files(fixture))
            small_snapshot_paths = set(checkpoint_files(fixture, small=True))
        expected_nested = sorted([assets / "TestFixture.cs", assets / "Tests/NestedFixture.cs"])
        if (direct != [assets / "TestFixture.cs"] or nested != expected_nested
                or vehicles != [assets / "Vehicle.asset"] or ignored):
            raise SystemExit("Scoped source discovery ignored the repository rules or included the wrong paths.")
        expected_snapshot = expected | {config.name}
        if snapshot_paths != expected_snapshot:
            raise SystemExit(
                "Missing checkpoint paths:\n" + "\n".join(sorted(expected_snapshot - snapshot_paths))
                + "\nUnexpected checkpoint paths:\n" + "\n".join(sorted(snapshot_paths - expected_snapshot))
            )
        if small_snapshot_paths != {path for path in REQUIRED_PATHS
                                    if path.startswith(("Game/", "docs/", "tools/"))}:
            raise SystemExit("Small checkpoint inputs included paths outside its approved roots.")

        with (fixture / ".rgignore").open("a", encoding="utf-8") as rules:
            rules.write("\n/Game/Assets/\n")
        if source_files(fixture, assets, ".cs", recursive=True):
            raise SystemExit("Explicit asset root bypassed its repository ignore rule.")
        expected_without_assets = {path for path in snapshot_paths if not path.startswith("Game/Assets/")}
        if set(checkpoint_files(fixture)) != expected_without_assets:
            raise SystemExit("Checkpoint inputs disagreed with the asset root exclusion.")

        with (fixture / ".rgignore").open("a", encoding="utf-8") as rules:
            rules.write("\n!/Game/Assets/\n/Game/\n/docs/\n")
        if source_files(fixture, assets, ".cs", recursive=True):
            raise SystemExit("Source discovery bypassed the top-level Game exclusion.")
        expected_small_without_game = {path for path in REQUIRED_PATHS if path.startswith("tools/")}
        if set(checkpoint_files(fixture, small=True)) != expected_small_without_game:
            raise SystemExit("Small checkpoints bypassed a top-level directory exclusion.")

        shutil.copyfile(rules_path, fixture / ".rgignore")
        check_unity_input_manifest(fixture)

        # A bad glob must stop both consumers even if rg finds valid source.
        with (fixture / ".rgignore").open("a", encoding="utf-8") as rules:
            rules.write("\n[broken-bracket\n")
        for collect in (lambda: source_files(fixture, assets, ".cs"), lambda: checkpoint_files(fixture)):
            try:
                collect()
            except RuntimeError as error:
                if ".rgignore" not in str(error) or "[broken-bracket" not in str(error):
                    raise
            else:
                raise SystemExit("Source discovery accepted a partial inventory after an ignore error.")

    print(f"PASS: {tracked_count} tracked paths visible, "
          f"{len(GENERATED_DIRS)} generated directories pruned, {len(GENERATED_FILES)} generated files excluded")
    if options.with_launcher:
        print("PASS: Windows validation and checkpoint scripts rejected invalid repository discovery before output")


if __name__ == "__main__":
    main()
