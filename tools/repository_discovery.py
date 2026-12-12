"""Discover source files under the repository's ripgrep rules."""

from pathlib import Path
import argparse
import json
import subprocess


CHECKPOINT_RECEIPT = Path("reports/phases/3h/checkpoint-integrity.txt")
SMALL_CHECKPOINT_ROOTS = {"Game", "docs", "tools"}


def _repository_files(root, *, prune_artifacts=False):
    # Start at the repository root so top-level exclusions apply too.
    rules = root / ".rgignore"
    if not rules.is_file():
        raise FileNotFoundError(f"Repository discovery requires {rules}")
    command = ["rg", "--no-config", "--files", "--hidden", "--null"]
    if prune_artifacts:
        command += ["--glob", "!/art/", "--glob", "!/reports/"]
    result = subprocess.run(
        [*command, "--", "."],
        cwd=root,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    )
    # Ripgrep can emit a partial list and still return success after an ignore
    # parse error. Reject the inventory before it becomes test or archive input.
    if result.stderr:
        diagnostic = result.stderr.decode("utf-8", errors="replace").strip()
        raise RuntimeError(f"Repository discovery failed in {root}:\n{diagnostic}")
    if result.returncode == 1:
        return []
    result.check_returncode()
    return [Path(value) for value in result.stdout.decode("utf-8").split("\0") if value]


def source_files(root, folder, suffix, *, recursive=False):
    relative = folder.relative_to(root)
    if not relative.is_relative_to(Path("Game/Assets")) or ".." in relative.parts:
        raise ValueError("Choose a source directory under Game/Assets.")

    return sorted(
        root / path
        for path in _repository_files(root, prune_artifacts=True)
        if path.suffix == suffix
        and (path.is_relative_to(relative) if recursive else path.parent == relative)
    )


def checkpoint_files(root, *, small=False):
    # Git may ignore extra untracked files that .rgignore reopens for tracked evidence.
    # Check only paths rg already found, so Git never has to walk excluded outputs.
    # The integrity receipt stays outside the archive it verifies.
    paths = sorted(path.as_posix() for path in _repository_files(root, prune_artifacts=small)
                   if (not small or path.parts[0] in SMALL_CHECKPOINT_ROOTS)
                   and path != CHECKPOINT_RECEIPT and (root / path).is_file())
    if not paths:
        return []
    result = subprocess.run(
        ["git", "check-ignore", "--stdin", "-z"],
        cwd=root,
        input=b"".join(path.encode("utf-8") + b"\0" for path in paths),
        stdout=subprocess.PIPE,
    )
    if result.returncode != 1:
        result.check_returncode()
    ignored = set(result.stdout.decode("utf-8").split("\0"))
    return [path for path in paths if path not in ignored]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Print a repository source inventory.")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--small", action="store_true", help="Only search the smaller phase archive roots.")
    mode.add_argument("--unity-assets", nargs=2, metavar=("FOLDER", "SUFFIX"),
                      help="Print Unity-relative asset paths, one per line, from a repository-relative source folder.")
    options = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    if options.unity_assets:
        folder, suffix = options.unity_assets
        assets = source_files(root, root / folder, suffix, recursive=True)
        if not assets:
            parser.error(f"No searchable {suffix} assets in {folder}")
        for asset in assets:
            print(asset.relative_to(root / "Game").as_posix())
    else:
        print(json.dumps(checkpoint_files(root, small=options.small)))
