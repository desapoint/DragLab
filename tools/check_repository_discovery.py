"""Check that repository discovery keeps tracked paths and prunes test output."""

from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory


ROOT = Path(__file__).resolve().parents[1]
GENERATED_DIRS = (
    "Game/Builds",
    "Game/Library",
    "reports/branch-audit/pricing",
    "reports/player-fixtures",
    "reports/scene-fixtures",
    "reports/validation-batches",
    "reports/copied-run/reports/audio-settings-fixtures",
    "reports/copied-run/reports/player-fixtures",
    "reports/copied-run/reports/scene-fixtures",
    "reports/copied-run/reports/validation-batches",
    "reports/copied-run/Game/Library",
    "reports/copied-run/Game/Temp",
    "reports/copied-run/Game/Logs",
    "reports/copied-run/Game/UserSettings",
    "reports/copied-run/Game/Builds",
    "reports/save-refactor/S07ReceiptProbe",
)
REQUIRED_PATHS = (
    "Game/Assets/TestFixture.cs",
    "Game/Packages/manifest.json",
    "Game/ProjectSettings/ProjectVersion.txt",
    "reports/phases/2a/before/legacy-earned-profile-v1.json",
    "reports/save-refactor/fixtures/cart-preview-legacy-trace-v1.txt",
    "reports/save-refactor/S06D2B1L1D/PHYSICAL_REACHABLE_MEMBERS.tsv",
    "reports/copied-run/verification.txt",
)


def listed_paths(output):
    return {path.replace("\\", "/").removeprefix("./")
            for path in output.decode("utf-8").split("\0") if path}


def discover(root, *, debug=False):
    # Start from a visible parent so rg can prune ignored directory entries.
    command = ["rg", "--no-config", "--files", "--hidden", "--null"]
    if debug:
        command.append("--debug")
    run = subprocess.run([*command, "."], cwd=root, capture_output=True, check=True)
    return listed_paths(run.stdout), run.stderr.decode("utf-8").replace("\\", "/")


def main():
    tracked = listed_paths(subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT))
    visible, _ = discover(ROOT)
    missing = sorted(tracked - visible)
    if missing:
        raise SystemExit("Tracked paths missing from rg discovery:\n" + "\n".join(missing))

    # Exercise the rules on a clean checkout even if it has no local run outputs.
    with TemporaryDirectory(prefix="draglab-discovery-") as temp:
        fixture = Path(temp)
        shutil.copyfile(ROOT / ".rgignore", fixture / ".rgignore")
        # Use both rule sets, as rg does inside the repository.
        shutil.copyfile(ROOT / ".gitignore", fixture / ".gitignore")
        (fixture / ".git").mkdir()
        for path in REQUIRED_PATHS:
            sentinel = fixture / path
            sentinel.parent.mkdir(parents=True, exist_ok=True)
            sentinel.write_text("Required test input or evidence\n", encoding="utf-8")
        for directory in GENERATED_DIRS:
            sentinel = fixture / directory / "run" / "sentinel.txt"
            sentinel.parent.mkdir(parents=True)
            sentinel.write_text("Generated test output\n", encoding="utf-8")

        visible, trace = discover(fixture, debug=True)
        for directory in GENERATED_DIRS:
            if f"ignoring ./{directory}: Ignore(" not in trace:
                raise SystemExit(f"rg did not prune generated directory: {directory}")
        expected = {".gitignore", ".rgignore", *REQUIRED_PATHS}
        if visible != expected:
            raise SystemExit(
                "Missing fixture paths:\n" + "\n".join(sorted(expected - visible))
                + "\nUnexpected fixture paths:\n" + "\n".join(sorted(visible - expected))
            )

    print(f"PASS: {len(tracked)} tracked paths visible, {len(GENERATED_DIRS)} generated directories pruned")


if __name__ == "__main__":
    main()
