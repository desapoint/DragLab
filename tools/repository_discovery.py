"""Discover source files under the repository's ripgrep rules."""

from pathlib import Path
import argparse
import json
import subprocess


CHECKPOINT_RECEIPT = Path("reports/phases/3h/checkpoint-integrity.txt")


def repository_files(root, *starts):
    # Start at a searchable ancestor. Filter the returned paths without rg include globs.
    result = subprocess.run(
        ["rg", "--no-config", "--files", "--hidden", "--null", "--", *(starts or (".",))],
        cwd=root,
        stdout=subprocess.PIPE,
    )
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
        for path in repository_files(root, "Game/Assets")
        if path.suffix == suffix
        and (path.is_relative_to(relative) if recursive else path.parent == relative)
    )


def checkpoint_files(root, *starts):
    # Git may ignore extra untracked files that .rgignore reopens for tracked evidence.
    # Check only paths rg already found, so Git never has to walk excluded outputs.
    # The integrity receipt stays outside the archive it verifies.
    paths = sorted(path.as_posix() for path in repository_files(root, *starts)
                   if path != CHECKPOINT_RECEIPT and (root / path).is_file())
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
    parser = argparse.ArgumentParser(description="Print the checkpoint source inventory as JSON.")
    parser.add_argument("--small", action="store_true", help="Only search the smaller phase archive roots.")
    starts = ("Game", "docs", "tools") if parser.parse_args().small else ()
    print(json.dumps(checkpoint_files(Path(__file__).resolve().parents[1], *starts)))
