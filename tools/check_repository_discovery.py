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
    "reports/save-refactor/S07ReceiptProbe",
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
        for directory in GENERATED_DIRS:
            sentinel = fixture / directory / "run" / "sentinel.txt"
            sentinel.parent.mkdir(parents=True)
            sentinel.write_text("Generated test output\n", encoding="utf-8")

        visible, trace = discover(fixture, debug=True)
        for directory in GENERATED_DIRS:
            if f"ignoring ./{directory}: Ignore(" not in trace:
                raise SystemExit(f"rg did not prune generated directory: {directory}")
        if visible != {".rgignore"}:
            raise SystemExit("Unexpected fixture paths in rg discovery:\n" + "\n".join(sorted(visible)))

    print(f"PASS: {len(tracked)} tracked paths visible, {len(GENERATED_DIRS)} generated directories pruned")


if __name__ == "__main__":
    main()
