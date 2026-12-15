"""Create a disposable schema-7 save with a genuine hot SQLite rollback journal."""

import argparse
from contextlib import closing
import hashlib
from pathlib import Path
import sqlite3
import subprocess
import sys


CRASH_WRITER = """
import os
import sqlite3
import sys

db = sqlite3.connect(sys.argv[1], isolation_level=None)
if db.execute("PRAGMA journal_mode=DELETE").fetchone()[0] != "delete":
    raise RuntimeError("The crash fixture requires DELETE journal mode.")
db.execute("PRAGMA synchronous=FULL")
db.execute("PRAGMA cache_size=3")
db.execute("PRAGMA cache_spill=ON")
db.execute("BEGIN IMMEDIATE")
# Spill uncommitted pages to the main database so stopping the process
# leaves work for native rollback. Closing db would clean up the journal.
db.execute("UPDATE state_records SET payload=payload || ' '")
os._exit(37)
"""
JOURNAL_MAGIC = bytes.fromhex("d9d505f920a163d7")
DRAGLAB_APPLICATION_ID = 0x444C4142


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def create(source, destination):
    source_journals = (Path(str(source) + suffix) for suffix in ("-wal", "-journal"))
    if not source.is_file() or any(path.is_file() and path.stat().st_size for path in source_journals):
        raise ValueError("Provide a schema-7 predecessor with no WAL frames or rollback journal.")
    if any(Path(str(destination) + suffix).exists() for suffix in ("", "-wal", "-shm", "-journal")):
        raise FileExistsError(destination)

    with closing(sqlite3.connect(source.as_uri() + "?mode=ro&immutable=1", uri=True)) as original:
        if original.execute("PRAGMA application_id").fetchone()[0] != DRAGLAB_APPLICATION_ID:
            raise ValueError("The source must be a DragLab save.")
        if original.execute("PRAGMA user_version").fetchone()[0] != 7:
            raise ValueError("The source must use schema 7.")
        if original.execute("SELECT COUNT(*) FROM pending_checkpoints").fetchone()[0] != 1:
            raise ValueError("The handoff fixture requires one real pending checkpoint.")
        with closing(sqlite3.connect(destination)) as copy:
            original.backup(copy)
            if copy.execute("PRAGMA journal_mode=DELETE").fetchone()[0] != "delete":
                raise RuntimeError("Could not seal the crash fixture.")

    before = digest(destination)
    result = subprocess.run([sys.executable, "-B", "-c", CRASH_WRITER, str(destination)], check=False)
    journal = Path(str(destination) + "-journal")
    if result.returncode != 37 or not journal.is_file() or journal.stat().st_size <= 512:
        raise RuntimeError("The killed writer did not leave a rollback journal.")
    with journal.open("rb") as recorded:
        if recorded.read(len(JOURNAL_MAGIC)) != JOURNAL_MAGIC or digest(destination) == before:
            raise RuntimeError("The killed writer did not spill pages with a hot journal.")
    print(f"Killed fixture process returned 37 and left a hot journal: {journal.stat().st_size} bytes, {digest(journal)}")
    print(destination)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    create(args.source.resolve(), args.destination.resolve())
