"""Run the schema 8 purchase, recovery and reset sequence in a Windows development player."""

from contextlib import closing
from datetime import datetime
import hashlib
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[1]
PLAYER = ROOT / "Game/Builds/Windows/DragLab.exe"
ASSEMBLY = PLAYER.parent / "DragLab_Data/Managed/Assembly-CSharp.dll"


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def verify_database(file, generation):
    # Inspect the standalone database after the player exits. Refuse live
    # journals and avoid creating sidecars while checking the closed file.
    for suffix in ("-wal", "-journal"):
        journal = Path(str(file) + suffix)
        require(not journal.exists() or not journal.stat().st_size, f"Unsettled journal {journal}")
    with closing(sqlite3.connect(file.as_uri() + "?mode=ro&immutable=1", uri=True)) as db:
        def scalar(sql):
            return db.execute(sql).fetchone()[0]

        require(scalar("PRAGMA user_version") == 8 and scalar("PRAGMA integrity_check") == "ok"
                and not db.execute("PRAGMA foreign_key_check").fetchall(), f"Invalid database {file}")
        meta = dict(db.execute("SELECT name,value FROM state_meta"))
        require(int(meta["reset_generation"]) == generation, f"Incorrect reset generation in {file}")
        if generation == 0:
            require(scalar("SELECT count(*) FROM operation_receipts WHERE command_kind='PreparedEngineSwap'") == 1
                    and scalar("SELECT count(*) FROM economy_receipts WHERE operation='Buy engine'") == 1
                    and scalar("SELECT engine_assembly_id FROM car_engine_links") == "s10c-package-used/assembly",
                    f"Missing purchase or duplicate swap in {file}")
        else:
            require(scalar("SELECT count(*) FROM owned_car_core") == 0
                    and scalar("SELECT count(*) FROM owned_engine_core") == 0
                    and scalar("SELECT count(*) FROM operation_receipts") == 0
                    # New games contain dealer-owned hardware and loose units.
                    and scalar("SELECT count(*) FROM part_hardware h LEFT JOIN parts_dealer_listings d "
                               "ON d.part_id=h.part_id WHERE h.owned_order IS NOT NULL OR d.listing_id IS NULL") == 0
                    and scalar("SELECT count(*) FROM loose_part_units u LEFT JOIN parts_dealer_listings d "
                               "ON d.member_id=u.member_id WHERE u.owned_order IS NOT NULL OR d.listing_id IS NULL") == 0
                    and scalar("SELECT count(*) FROM economy_receipts") == 0,
                    f"Old garage survived reset in {file}")
        return tuple(meta[name] for name in ("commit_id", "ledger_revision", "reset_generation", "records_digest"))


def package():
    return [(p.name, hashlib.sha256(p.read_bytes()).hexdigest()) for p in (PLAYER, ASSEMBLY)]


def main():
    subprocess.run([sys.executable, "-B", "tools/check_repository_discovery.py"], cwd=ROOT, check=True)
    binaries = package()
    parent = ROOT / "reports/player-fixtures"
    fixture = parent / datetime.now().strftime("s10c-schema8-%Y%m%d-%H%M%S-%f")
    require(fixture.resolve().parent == parent and not fixture.exists(), "Require a fresh local fixture")
    fixture.mkdir(parents=True)
    print(f"Fixture {fixture}", flush=True)
    proof = fixture / "lifecycle.txt"
    proof.write_text("".join(f"{name} {digest}\n" for name, digest in binaries), encoding="utf-8")
    primary = fixture / "save-slot-1.v4.sqlite3"
    backup = Path(str(primary) + ".bak")
    original = fixture / "before-reset.sqlite3"
    for stage in ("purchase", "restore", "stale", "reopen"):
        report = fixture / "verification.txt"
        require(not report.exists() and package() == binaries, "Stale player or report")
        print(f"Launching {stage}", flush=True)
        process = subprocess.run([str(PLAYER), "-batchmode", "-nographics", "-logFile", str(fixture / (stage + ".log")),
                                  "--draglab-verify", str(fixture), "--draglab-verify-current-save", str(fixture),
                                  "--draglab-native-menu-verify", "--draglab-verify-schema8",
                                  "--draglab-schema8-lifecycle", stage], cwd=ROOT, timeout=480)
        text = report.read_text(encoding="utf-8-sig") if report.is_file() else ""
        print(text, flush=True)
        match = re.search(r"^Checks: (\d+) / runtime errors: 0$", text, re.MULTILINE)
        require(process.returncode == 0 and match and int(match[1]) == text.count("PASS: ") > 0 and "FAIL:" not in text,
                f"Player {stage} failed, see {fixture}")
        report.rename(fixture / (stage + ".txt"))
        generation = 0 if stage == "purchase" else 1
        result = verify_database(primary, generation)
        require(verify_database(backup, generation) == result, f"Stale recovery copy after {stage}")
        with proof.open("a", encoding="utf-8") as out:
            out.write(f"{stage} {match[1]} checks {result}\n")
        if stage == "restore":
            # Replay the known self-contained pre-reset file with the committed
            # floor still present. Leave the authenticated reset backup intact.
            require(primary.resolve().parent == fixture and original.resolve().parent == fixture and
                    not primary.samefile(backup), "Unexpected fixture files")
            require(verify_database(original, 0) != result, "Missing original garage")
            # Unity's last read can leave an empty WAL and its shared memory
            # index. verify_database rejected nonempty journals above. Keep
            # these sidecars with the archived reset file, never the old save.
            for suffix in ("-wal", "-shm", "-journal", ""):
                source = Path(str(primary) + suffix)
                if source.exists():
                    require(source.resolve().parent == fixture, "Unexpected fixture sidecar")
                    source.rename(fixture / ("after-reset.sqlite3" + suffix))
            shutil.copyfile(original, primary)
        if stage == "purchase":
            shutil.copyfile(backup, original)
            # The player has exited. Damage one economic row in this fresh test
            # primary only, preserving its header, owner clocks and recovery copy.
            require(primary.resolve().parent == fixture and not primary.samefile(backup), "Unexpected fixture alias")
            with closing(sqlite3.connect(primary.as_uri() + "?mode=rw", uri=True)) as db:
                require(db.execute("UPDATE profile_economy SET cash=cash+1 WHERE singleton=1").rowcount == 1,
                        "Missing disposable economy row")
                db.commit()
    require(package() == binaries, "Build changed during lifecycle")
    print(f"PASS {proof}")


if __name__ == "__main__":
    main()
