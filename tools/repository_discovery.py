"""Discover Unity assets under the repository's ripgrep rules."""

from pathlib import Path
import subprocess


def source_files(root, folder, suffix, *, recursive=False):
    relative = folder.relative_to(root)
    if not relative.is_relative_to(Path("Game/Assets")) or ".." in relative.parts:
        raise ValueError("Choose a source directory under Game/Assets.")

    # Start at the always-searchable Unity project root, above any ignored asset subtree.
    # Filter afterwards so a positive --glob cannot re-include excluded files.
    result = subprocess.run(
        ["rg", "--no-config", "--files", "--hidden", "--null", "--", "Game"],
        cwd=root,
        stdout=subprocess.PIPE,
    )
    if result.returncode == 1:
        return []
    result.check_returncode()

    files = (Path(value) for value in result.stdout.decode("utf-8").split("\0") if value)
    return sorted(
        root / path
        for path in files
        if path.suffix == suffix
        and (path.is_relative_to(relative) if recursive else path.parent == relative)
    )
