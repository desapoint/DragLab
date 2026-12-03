"""Replay checkout with real Windows input using nine pinned current-format seeds."""

import argparse
import csv
from datetime import datetime, timezone
import hashlib
import math
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys

from check_parts_browser_frames import inspect, load_frames


ROOT = Path(__file__).resolve().parents[1]
SEED_ROOT = ROOT / "reports/save-refactor/S07SCALED"
REPLAY_ROOT = ROOT / "reports/player-fixtures"
PLAYER = ROOT / "Game/Builds/Windows/DragLab.exe"
ASSEMBLY = PLAYER.parent / "DragLab_Data/Managed/Assembly-CSharp.dll"
ENTRY = "--draglab-s07-scaled-checkout"
WARM = "--draglab-s07-checkout-warm"
WORKLOADS = tuple(f"{cars}cars-{spares}spares" for cars in (1, 5, 20) for spares in (0, 24, 96))
FIXTURE_FILES = {
    "save-slot-1.v4.sqlite3": "sqliteSha256",
    "save-slot-1.v4.sqlite3.bak": "backupSha256",
    "driving-settings.json": "settingsSha256",
}
PHASES = tuple("scaled-checkout/" + name for name in (
    "parts-navigation", "cart-open", "quote-review", "confirm-pending-ack", "post-success-inventory",
))
WARM_PHASES = tuple(phase.replace("scaled-checkout/", "warm-checkout/", 1) for phase in PHASES[1:])
PHASE_PATTERN = re.compile(
    r"SCALED_PHASE phase=(\S+) firstFrame=(\d+) readyFrame=(\d+) tailFrame=(\d+) status=PASS"
)
PHASE_BEGIN = re.compile(r"SCALED_PHASE_BEGIN phase=(\S+) firstFrame=(\d+)")
LIMIT_MS = 50
ACCEPT_WORK = ("AcceptFreshness", "AcceptTotal", "AcceptPayment", "Accept")
CHECKOUT_WORK = ("QuoteIssue", *ACCEPT_WORK, "HeldDealerPresence", "AssembleWorker", "OwnerValuesWorker",
                 "QuoteRecheck", "OwnerPatch", "QueueCommit", "Publish")


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def local_path(path):
    for entry in (path, *path.parents):
        if not entry.is_relative_to(ROOT):
            break
        info = entry.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError(f"Replay paths cannot contain links or junctions: {entry}")
    return path


def load_manifest(archive, expected_hash):
    manifest = local_path(archive / "manifest.csv")
    if sha256(manifest) != expected_hash:
        raise ValueError("Seed manifest SHA-256 differs from the supplied pin")
    with manifest.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream)
        if not {"workload", *FIXTURE_FILES.values()} <= set(reader.fieldnames or ()):
            raise ValueError("Missing workload or fixture hashes in the seed manifest")
        rows = list(reader)
    by_workload = {row["workload"]: row for row in rows}
    if len(rows) != len(WORKLOADS) or set(by_workload) != set(WORKLOADS):
        raise ValueError("Seed manifest must contain each 1/5/20-car by 0/24/96-spare workload once")
    return by_workload


def copy_seed(archive, workload, row, fixture):
    source = local_path(archive / workload)
    for name, column in FIXTURE_FILES.items():
        original = local_path(source / name)
        database = name != "driving-settings.json"
        if database:
            require_checkpointed(original)
        expected = row[column]
        if not expected or not re.fullmatch(r"[0-9a-fA-F]{64}", expected) or sha256(original) != expected.lower():
            raise ValueError(f"Seed SHA-256 does not match the manifest: {original}")
        copied = fixture / name
        shutil.copyfile(original, copied)
        if sha256(copied) != expected.lower():
            raise ValueError(f"Copied seed differs from its pinned input: {copied}")
        if database:
            require_checkpointed(original)


def require_checkpointed(database):
    wal = database.with_name(database.name + "-wal")
    journal = database.with_name(database.name + "-journal")
    if (wal.exists() and local_path(wal).stat().st_size != 0) or journal.exists():
        raise ValueError(f"Seed database has uncheckpointed changes: {database}")


def measure_timeline(rows, verification, workload, *, warm=False):
    lines = verification.read_text(encoding="utf-8-sig").splitlines()
    marker = "WARM_CHECKOUT" if warm else "SCALED_CHECKOUT"
    phase_prefix = "warm-checkout" if warm else "scaled-checkout"
    phase_names = WARM_PHASES if warm else PHASES
    begin = f"{marker}_REPLAY_BEGIN workload={workload} "
    preflight = f"{marker}_PREFLIGHT status=PASS schema=4 workload={workload} "
    durable = f"{marker}_DURABLE workload={workload} "
    terminal = re.compile(rf"{marker}_REPLAY_COMPLETE workload={workload} phaseCount={len(phase_names)} terminal=SUCCESS frame=(\d+)")
    final_frames = [int(match[1]) for line in lines if (match := terminal.fullmatch(line))]
    saved_paths = [line.removeprefix(preflight + "savePath=").split(" cartActive=true ", 1)[0]
                   for line in lines if line.startswith(preflight + "savePath=") and " cartActive=true " in line]
    if (sum(line.startswith(begin) for line in lines) != 1 or len(saved_paths) != 1 or
            Path(saved_paths[0]) != verification.parent / "save-slot-1.v4.sqlite3" or
            sum(line.startswith(durable) and " receiptCount=1 hold=Released " in line for line in lines) != 1 or
            len(final_frames) != 1 or not any(re.fullmatch(r"Checks: [1-9]\d* / runtime errors: 0", line) for line in lines)):
        raise ValueError("Missing native start, preflight, exact payment proof, successful terminal frame, or clean result")

    phases = [match.groups() for line in lines if (match := PHASE_PATTERN.fullmatch(line)) and match[1].startswith(phase_prefix + "/")]
    if tuple(phase[0] for phase in phases) != phase_names:
        raise ValueError("Missing, duplicate, failed, or out-of-order checkout phase markers")
    phase_starts = [match.groups() for line in lines if (match := PHASE_BEGIN.fullmatch(line)) and match[1].startswith(phase_prefix + "/")]
    if phase_starts != [(name, first) for name, first, _, _ in phases]:
        raise ValueError("Checkout phase starts differ from their measured intervals")

    def event_frame(event, suffix, field="frame"):
        if warm and event in ("CONFIRM", "PENDING", "ACK"):
            operations = [line.removeprefix(durable + "operation=").split(" ", 1)[0]
                          for line in lines if line.startswith(durable + "operation=")]
            if len(operations) != 1 or not operations[0]:
                raise ValueError("Expected one durable warm checkout operation")
            field = f"operation={re.escape(operations[0])} {field}"
        pattern = re.compile(rf"{marker}_{event} workload={workload} {field}=(\d+){suffix}")
        found = [int(match[1]) for line in lines if (match := pattern.fullmatch(line))]
        if len(found) != 1:
            raise ValueError(f"Expected exactly one checkout {event} marker")
        return found[0]

    frames = {row["frame"]: row for row in rows}
    captured = []
    prior_tail = int(phases[0][1])
    for name, first, ready, tail in phases:
        first, ready, tail = int(first), int(ready), int(tail)
        if first != prior_tail or ready <= first or tail - ready < 7 or tail > rows[-1]["frame"]:
            raise ValueError(f"Invalid interaction or tail bounds for {name}")
        interval = [frames.get(frame) for frame in range(first + 1, tail + 1)]
        if any(row is None or row["phase"] != name for row in interval):
            raise ValueError(f"Frame probe does not cover the reported interval for {name}")
        captured.extend(interval)
        prior_tail = tail
    confirm = event_frame("CONFIRM", "")
    pending = event_frame("PENDING", " state=Pending", field="observed=true frame")
    acknowledged = event_frame("ACK", " state=Succeeded cartCount=0")
    _, first, ready, _ = phases[-2]
    if not int(first) < confirm < pending < acknowledged <= int(ready):
        raise ValueError("Checkout confirmation, pending and acknowledgement do not fit their measured phase")
    proof_phase = phase_prefix + "-proof"
    proof = event_frame("PROOF_BEGIN", "", field=f"phase={proof_phase} frame")
    if proof != prior_tail or final_frames[0] < proof + 2 or rows[-1]["frame"] < final_frames[0]:
        raise ValueError("Frame probe omitted the final two frames after the measured intervals")
    if any(frames.get(frame, {}).get("phase") != proof_phase for frame in range(proof + 1, final_frames[0] + 1)):
        raise ValueError("The SQLite proof is absent from its own post-interaction phase")
    if [row for row in rows if row["phase"].startswith(phase_prefix + "/")] != captured:
        raise ValueError("The frame probe contains checkout-labelled samples outside the measured intervals")
    if warm:
        cold_end = re.compile(rf"SCALED_CHECKOUT_REPLAY_COMPLETE workload={workload} phaseCount={len(PHASES)} terminal=SUCCESS frame=(\d+)")
        cold_frames = [int(match[1]) for line in lines if (match := cold_end.fullmatch(line))]
        warm_start = int(phases[0][1])
        if len(cold_frames) != 1 or warm_start <= cold_frames[0] or any(
            frames.get(frame, {}).get("phase") != "warm-checkout-setup" for frame in range(cold_frames[0] + 1, warm_start + 1)
        ):
            raise ValueError("Warm checkout setup is missing, overlaps the cold replay, or includes interaction frames")
    return captured


def measure_checkout_work(path, cold, warm=None):
    groups = (cold,) if warm is None else (cold, warm)
    measured = {row["frame"]: row for group in groups for row in group}
    with path.open(encoding="utf-8-sig", newline="") as stream:
        work = list(csv.DictReader(stream))
    if tuple(row.get("phase") for row in work) != CHECKOUT_WORK * len(groups):
        raise ValueError("Missing, repeated, or out-of-order checkout work timing samples")
    timings = [[] for group in groups]
    operation_ids = [set() for group in groups]
    accept_frames = [set() for group in groups]
    previous_frame = 0
    for index, row in enumerate(work):
        phase = row["phase"]
        group = index // len(CHECKOUT_WORK)
        try:
            # FramePacingProbe samples the previous Unity frame at the start of Update.
            frame = int(row["frame"]) + 1
            sample = measured.get(frame)
            elapsed = float(row["elapsedMs"])
            allocated = int(row["mainThreadAllocatedBytes"])
            operation_id = int(row["operation"])
        except (KeyError, TypeError, ValueError) as error:
            raise ValueError("Malformed checkout work sample") from error
        prefix = "scaled-checkout/" if group == 0 else "warm-checkout/"
        expected_phase = prefix + ("quote-review" if phase == "QuoteIssue" else "confirm-pending-ack")
        worker = phase in ("AssembleWorker", "OwnerValuesWorker")
        if (sample is None or sample["phase"] != expected_phase or frame < previous_frame or
                not math.isfinite(elapsed) or elapsed < 0 or
                (not worker and allocated < 0) or (worker and (allocated != -1 or elapsed <= 0)) or row.get("success") != "1"):
            raise ValueError(f"Checkout work is outside the measured window or did not complete: {row}")
        if phase in ACCEPT_WORK:
            accept_frames[group].add(frame)
        elif phase != "QuoteIssue":
            operation_ids[group].add(operation_id)
        previous_frame = frame
        timing = f"{elapsed:.3f}ms"
        timings[group].append(f"{phase}={timing}@observed:{frame}" if worker else f"{phase}={timing}/{allocated}B@{frame}")
    if any(len(ids) != 1 or min(ids) <= 0 for ids in operation_ids) or len(set.union(*operation_ids)) != len(groups):
        raise ValueError("Checkout preparation and publication belong to different operations")
    if any(len(frames) != 1 for frames in accept_frames):
        raise ValueError("Freshness, payable total, and replay must complete within the same owner-thread frame")
    return [" ".join(group) for group in timings]


def run_player(fixture, workload, log, timeout, attribution, warm, *, parts_attribution=False):
    args = [str(PLAYER), "-force-d3d11", "-screen-fullscreen", "0", "-screen-width", "1280", "-screen-height", "720",
            "-logFile", str(log), "--draglab-verify", str(fixture), "--draglab-verify-current-save", str(fixture),
            "--draglab-native-menu-verify", "--draglab-frame-probe", ENTRY, workload]
    if attribution:
        args.append("--draglab-checkout-work-probe")
    if parts_attribution:
        args.append("--draglab-parts-work-probe")
    if warm:
        args.append(WARM)
    # Retain the process handle, so even timeout cleanup only stops our test player.
    with subprocess.Popen(args, cwd=PLAYER.parent) as process:
        try:
            exit_code = process.wait(timeout=timeout)
            if exit_code != 0:
                raise ValueError(f"Native player exited with code {exit_code}")
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=10)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("seed_archive", type=Path)
    parser.add_argument("--manifest-sha256", required=True)
    parser.add_argument("--workload", action="append", choices=WORKLOADS)
    parser.add_argument("--timeout", type=int, default=240)
    parser.add_argument("--attribution", action="store_true", help="Record nested checkout work alongside frame times")
    parser.add_argument("--parts-attribution", action="store_true", help="Record nested Parts refresh work alongside frame times")
    parser.add_argument("--warm", action="store_true", help="Replay a second checkout in the same player after explicit fixture setup")
    args = parser.parse_args()
    workloads = args.workload or WORKLOADS
    expected_hash = args.manifest_sha256.lower()
    if not re.fullmatch(r"[0-9a-f]{64}", expected_hash) or not 30 <= args.timeout <= 3600 or len(set(workloads)) != len(workloads):
        parser.error("Provide a SHA-256 pin, a timeout in 30–3600 seconds, and no duplicate workloads")
    archive = args.seed_archive.absolute()
    if archive.parent != SEED_ROOT or ".." in archive.parts:
        parser.error(f"Use one seed run directly under {SEED_ROOT}")
    try:
        manifest = load_manifest(archive, expected_hash)
        binary = local_path(ASSEMBLY).read_bytes()
        if ENTRY.encode("utf-16-le") not in binary or (args.warm and WARM.encode("utf-16-le") not in binary):
            raise ValueError("Build the development player with the scaled checkout entry point first")
        package = {path: sha256(local_path(path)) for path in (PLAYER, ASSEMBLY)}
        output = local_path(REPLAY_ROOT) / datetime.now(timezone.utc).strftime("s07-scaled-%Y%m%d-%H%M%S%f")
        output.mkdir()
    except (OSError, ValueError) as error:
        parser.exit(2, f"Replay preflight failed: {error}\n")

    def record(line):
        with (output / "runner-results.txt").open("a", encoding="utf-8") as stream:
            stream.write(line + "\n")
        print(line, flush=True)

    record(f"Output {output}")
    record(f"Seed manifest {expected_hash} {archive / 'manifest.csv'}")
    for path, digest in package.items():
        record(f"Package file {digest} {path}")
    failed = False
    for workload in workloads:
        case = output / workload
        fixture = case / "fixture"
        fixture.mkdir(parents=True)
        try:
            copy_seed(archive, workload, manifest[workload], fixture)
            record(f"START {workload}")
            run_player(fixture, workload, case / "player.log", args.timeout, args.attribution, args.warm,
                       parts_attribution=args.parts_attribution)
            if args.parts_attribution and not (fixture / "parts-frame-work.csv").is_file():
                raise ValueError("The Parts work probe did not record its samples")
            rows = load_frames(fixture / "frame-pacing.csv")
            all_report, _ = inspect(rows, ("",), LIMIT_MS)
            (case / "all-frames.md").write_text(all_report, encoding="utf-8")
            captured = measure_timeline(rows, fixture / "verification.txt", workload)
            report, over_limit = inspect(captured, ("scaled-checkout/",), LIMIT_MS)
            (case / "checkout-frames.md").write_text(report, encoding="utf-8")
            peak = max(row["frameMs"] for row in captured)
            record(f"{'FRAME FAIL' if over_limit else 'PASS'} {workload} {len(captured)} checkout frames; peak {peak:.3f} ms")
            failed |= over_limit
            warm = None
            if args.warm:
                warm = measure_timeline(rows, fixture / "verification.txt", workload, warm=True)
                report, over_limit = inspect(warm, ("warm-checkout/",), LIMIT_MS)
                (case / "warm-checkout-frames.md").write_text(report, encoding="utf-8")
                peak = max(row["frameMs"] for row in warm)
                record(f"{'WARM FRAME FAIL' if over_limit else 'WARM PASS'} {workload} {len(warm)} checkout frames; peak {peak:.3f} ms")
                failed |= over_limit
            if args.attribution:
                for label, timing in zip(("ATTRIBUTION", "WARM ATTRIBUTION"),
                                         measure_checkout_work(fixture / "checkout-work.csv", captured, warm)):
                    record(f"{label} {workload} {timing}")
        except (OSError, ValueError, subprocess.TimeoutExpired) as error:
            record(f"REPLAY FAIL {workload} {error}")
            failed = True
    for path, digest in package.items():
        if not path.is_file() or sha256(path) != digest:
            record(f"PACKAGE CHANGED during replay: {path}")
            failed = True
    manifest_path = archive / "manifest.csv"
    if not manifest_path.is_file() or sha256(manifest_path) != expected_hash:
        record("SEED MANIFEST CHANGED during replay")
        failed = True
    record(f"RESULT {'FAIL' if failed else 'PASS'} workloads={len(workloads)}")
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
