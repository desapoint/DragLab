#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Focused Editor checks for the shared typed save-owner lease.</summary>
    public static class CheckoutOwnerLeaseChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        enum FakeState { Idle, InFlightUnknown, DefiniteTerminal, CommittedAwaitingHandling }

        // This is deliberately only a cooperative lease-protocol fixture. It never
        // claims to be the checkout or refill SQLite writer.
        sealed class FixtureOperation : ITypedOwnerOperation
        {
            FakeState state;
            public bool HasPending => state != FakeState.Idle;
            public bool HasCommittedOutcome => state == FakeState.CommittedAwaitingHandling;
            internal void RetainUnknown() => state = FakeState.InFlightUnknown;
            internal void CompleteTerminal() => state = FakeState.DefiniteTerminal;
            internal void CompleteCommitted() => state = FakeState.CommittedAwaitingHandling;

            public bool Acknowledge(bool ownerHandled, out string error)
            {
                if (state == FakeState.InFlightUnknown)
                { error = "Unknown result remains retained."; return false; }
                if (state == FakeState.Idle)
                { error = "No result is retained."; return false; }
                if (state == FakeState.CommittedAwaitingHandling && !ownerHandled)
                { error = "Committed result requires owner handling."; return false; }
                state = FakeState.Idle;
                error = null;
                return true;
            }
        }

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("S07 owner lease checks require batch Editor outside Play Mode.");
            string run = Argument(args, "--draglab-s07-lease-run");
            string source = Path.GetFullPath(Argument(args, "--draglab-s07-lease-source"));
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= "diagnostic-".Length ||
                run != Path.GetFileName(run) || run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide --draglab-s07-lease-run diagnostic-<name>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07LEASE", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new S07 owner lease diagnostic directory.");
            Directory.CreateDirectory(root);

            string save = Path.Combine(root, "lease-fixture.sqlite3");
            string priorPath = ProfileStore.VerificationPath;
            var report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            int count = 0;
            void Check(bool value, string label)
            {
                if (!value) throw new InvalidDataException("S07 shared owner lease check failed: " + label);
                count++;
                report.AppendLine("PASS " + label);
            }
            bool ThrowsInvalidOperation(Action action)
            {
                try { action(); return false; }
                catch (InvalidOperationException) { return true; }
            }

            ProfileStore.TypedOwnerLease activeLease = null;
            FixtureOperation activeOperation = null;
            PlayerProfile owner = null;
            try
            {
                using (var original = new SqliteNative(source, true))
                {
                    Check(original.Scalar("PRAGMA user_version") == "3",
                        "fixture source is the pinned schema 3 S06 scaled-save database");
                    original.Backup(save);
                }
                ProfileStore.VerificationPath = save;
                owner = ProfileStore.Load();
                Check(ProfileStore.TryGetCommandOwner(owner, out var originalBinding, out var originalReceipt) && owner.SelectedCar != null,
                    "exact schema 3 held fixture loads as a registered selected owner");
                string durableCommit = Meta(save, "commit_id");
                string durableDigest = Meta(save, "records_digest");
                Check(owner.inventory?.cart?.lines != null && owner.inventory.cart.lines.Count > 0,
                    "source fixture retains the held checkout cart used by leased quote admission");

                var staleOwner = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(owner));
                string beforeJson = JsonUtility.ToJson(owner);
                long beforeCommit = owner.storageCommit;
                long beforeRevision = owner.revision;
                var rows = owner.inventory.cart.lines.Select(line => line.Copy()).ToArray();
                var policy = ValuationPolicy.Defaults();
                long acceptedTick = Math.Max(owner.lastEconomyUtcTicks, 1) + 10;
                var quote = TypedCheckoutQuote.Issue(owner, rows, acceptedTick, 300, policy);

                var rejectedOperation = new FixtureOperation();
                bool rejected = ProfileStore.TryBeginTypedOperation(owner, rejectedOperation,
                    (ProfileStore.TypedOwnerLease lease, TypedSaveSlotBinding binding, out string error) =>
                    { activeLease = lease; error = "fixture rejected before dispatch"; return false; },
                    out activeLease, out var rejectedError);
                Check(!rejected && activeLease == null && !rejectedOperation.HasPending &&
                    rejectedError == "fixture rejected before dispatch",
                    "definite pre-dispatch callback rejection releases the lease immediately");
                owner = ProfileStore.Load();
                Check(ProfileStore.TryGetCommandOwner(owner, out _, out _),
                    "owner can be rebound after definite pre-dispatch rejection");

                var throwingOperation = new FixtureOperation();
                bool threwBeforeDispatch = ProfileStore.TryBeginTypedOperation(owner, throwingOperation,
                    (ProfileStore.TypedOwnerLease lease, TypedSaveSlotBinding binding, out string error) => throw new InvalidOperationException("fixture factory exception"),
                    out var throwingLease, out _);
                Check(!threwBeforeDispatch && throwingLease == null && !throwingOperation.HasPending,
                    "pre-dispatch callback exception releases an operation that retained no work");
                owner = ProfileStore.Load();
                Check(ProfileStore.TryGetCommandOwner(owner, out originalBinding, out originalReceipt),
                    "owner can be rebound after pre-dispatch exception");

                staleOwner = JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(owner));
                beforeJson = JsonUtility.ToJson(owner);
                beforeCommit = owner.storageCommit;
                beforeRevision = owner.revision;
                rows = owner.inventory.cart.lines.Select(line => line.Copy()).ToArray();
                acceptedTick = Math.Max(owner.lastEconomyUtcTicks, 1) + 10;
                quote = TypedCheckoutQuote.Issue(owner, rows, acceptedTick, 300, policy);
                activeOperation = new FixtureOperation();
                bool admitted = ProfileStore.TryBeginTypedOperation(owner, activeOperation,
                    (ProfileStore.TypedOwnerLease lease, TypedSaveSlotBinding binding, out string error) =>
                    {
                        error = null;
                        activeLease = lease;
                        bool preparing = ProfileStore.TryGetPreparingCommandOwner(owner, lease, out var preparedBinding, out var preparedReceipt);
                        Check(preparing && preparedBinding.Equals(binding) && preparedBinding.Equals(originalBinding) &&
                            preparedReceipt.CommitId == originalReceipt.CommitId && preparedReceipt.Generation == originalReceipt.Generation,
                            "begin callback can read only its exact registered owner token and binding");
                        Check(!ProfileStore.TryGetPreparingCommandOwner(staleOwner, lease, out _, out _) &&
                            !ProfileStore.TryGetCommandOwner(staleOwner, out _),
                            "wrong profile reference cannot borrow the preparing lease");
                        Check(!ProfileStore.TryGetCommandOwner(owner, out _),
                            "ordinary owner lookup stays fenced during begin preparation");

                        var reentrant = new FixtureOperation();
                        bool nested = ProfileStore.TryBeginTypedOperation(owner, reentrant,
                            (ProfileStore.TypedOwnerLease nestedLease, TypedSaveSlotBinding nestedBinding, out string nestedError) => { nestedError = null; return true; },
                            out activeLease, out _);
                        Check(!nested && activeLease == null && !reentrant.HasPending &&
                            ProfileStore.TryGetPreparingCommandOwner(owner, lease, out _, out _),
                            "reentrant begin with the same output slot cannot replace or clear the preparing owner lease");

                        var payment = quote.AcceptLeased(owner, lease, rows, acceptedTick, policy);
                        Check(payment != null && payment.Rows.Count == rows.Length && payment.CarId == owner.SelectedCar.instanceId,
                            "leased checkout quote admission produces a private payable candidate");
                        Check(JsonUtility.ToJson(owner) == beforeJson && owner.cash == JsonUtility.FromJson<PlayerProfile>(beforeJson).cash,
                            "leased quote admission neither debits nor publishes to the live owner");
                        activeOperation.RetainUnknown();
                        error = "fixture transport completion unknown";
                        return false;
                    }, out activeLease, out var beginError);
                Check(!admitted && activeLease != null && activeOperation.HasPending &&
                    beginError == "fixture transport completion unknown",
                    "callback returning false after retention preserves the exact lease and unknown operation");
                AssertFenced(owner, activeLease, activeOperation, Check, ThrowsInvalidOperation);
                Check(!activeOperation.Acknowledge(false, out _) && activeOperation.HasPending &&
                    !ProfileStore.ReleaseTypedLease(activeLease),
                    "unknown outcome cannot be retired by acknowledgement or lease release");

                activeOperation.CompleteTerminal();
                Check(activeOperation.Acknowledge(false, out var terminalError) && terminalError == null &&
                    ProfileStore.ReleaseTypedLease(activeLease),
                    "definite non-commit terminal acknowledgement releases the shared owner lease");
                Check(!ProfileStore.TryGetPreparingCommandOwner(owner, activeLease, out _, out _),
                    "exited lease token cannot authorize a later preparing-owner lookup");
                activeLease = null;
                activeOperation = null;

                owner = ProfileStore.Load();
                Check(owner.storageCommit == beforeCommit && owner.revision == beforeRevision &&
                    JsonUtility.ToJson(owner) == beforeJson && ProfileStore.TryGetCommandOwner(owner, out _, out _),
                    "ordinary reload after terminal acknowledgement reuses unchanged durable owner state");

                activeOperation = new FixtureOperation();
                bool retainedThenThrew = ProfileStore.TryBeginTypedOperation(owner, activeOperation,
                    (ProfileStore.TypedOwnerLease lease, TypedSaveSlotBinding binding, out string error) =>
                    {
                        activeLease = lease;
                        activeOperation.RetainUnknown();
                        throw new IOException("fixture callback threw after retaining transport work");
                    }, out activeLease, out var retainedException);
                Check(!retainedThenThrew && activeLease != null && activeOperation.HasPending &&
                    retainedException != null,
                    "callback exception after retention preserves the unknown operation and lease");
                Check(!activeOperation.Acknowledge(false, out _) && !ProfileStore.ReleaseTypedLease(activeLease),
                    "retained exception outcome remains fenced until a definite terminal result");
                activeOperation.CompleteTerminal();
                Check(activeOperation.Acknowledge(false, out _) && ProfileStore.ReleaseTypedLease(activeLease),
                    "exceptional operation releases only after explicit definite terminal acknowledgement");
                activeLease = null;
                activeOperation = null;
                owner = ProfileStore.Load();

                var commitOperation = new FixtureOperation();
                activeOperation = commitOperation;
                bool commitStarted = ProfileStore.TryBeginTypedOperation(owner, commitOperation,
                    (ProfileStore.TypedOwnerLease lease, TypedSaveSlotBinding binding, out string error) => { error = null; activeLease = lease; commitOperation.RetainUnknown(); return true; },
                    out activeLease, out _);
                Check(commitStarted && activeLease != null && commitOperation.HasPending,
                    "second operation acquires the reusable owner after reload");
                commitOperation.CompleteCommitted();
                Check(commitOperation.HasCommittedOutcome && ThrowsInvalidOperation(() => { var ignored = ProfileStore.Load(); }),
                    "ordinary load remains fenced even when a commit outcome awaits owner handling");
                Check(!commitOperation.Acknowledge(false, out _) && commitOperation.HasCommittedOutcome,
                    "committed result cannot be acknowledged before owner handling");
                Check(commitOperation.Acknowledge(true, out var committedError) && committedError == null &&
                    ProfileStore.ReleaseTypedLease(activeLease),
                    "handled committed outcome releases its lease after owner publication boundary");
                Check(owner.storageCommit == beforeCommit && Meta(save, "commit_id") == durableCommit &&
                    Meta(save, "records_digest") == durableDigest && File.Exists(save),
                    "fixture completion is transport simulation only and does not claim a real SQL writer commit");
                Check(!ProfileStore.TryGetPreparingCommandOwner(owner, activeLease, out _, out _),
                    "committed exited token is stale after lease release");
                activeLease = null;

                string marker = "S07 shared checkout owner lease RESULT PASS count=" + count.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker);
                Debug.Log(marker);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 shared checkout owner lease RESULT FAIL count=" + count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally
            {
                // Keep Editor static ownership clean after an assertion or callback failure.
                if (activeLease != null && activeOperation != null)
                {
                    try
                    {
                        ProfileStore.AbandonControlledRecoveryLoad(activeLease);
                        activeOperation.CompleteTerminal();
                        if (activeOperation.Acknowledge(false, out _)) ProfileStore.ReleaseTypedLease(activeLease);
                    }
                    catch { }
                }
                ProfileStore.VerificationPath = priorPath;
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                File.WriteAllText(Path.Combine(root, "checkout-owner-lease-checks.txt"), report.ToString(), Utf8);
            }
        }

        static void AssertFenced(PlayerProfile owner, ProfileStore.TypedOwnerLease lease, FixtureOperation operation,
            Action<bool, string> check, Func<Action, bool> throwsInvalidOperation)
        {
            string before = JsonUtility.ToJson(owner);
            check(!ProfileStore.TrySave(owner) && JsonUtility.ToJson(owner) == before,
                "ordinary save is rejected while an operation is retained");
            check(!ProfileStore.TryReset(owner, out var reset) && ReferenceEquals(reset, owner),
                "reset is rejected without replacing the retained owner");
            check(!ProfileStore.TryCheckpoint(owner, null, out _),
                "race checkpoint enqueue is rejected while an operation is retained");
            string slot = ProfileStore.SelectedSlot;
            check(throwsInvalidOperation(() => ProfileStore.UseSlot("s07-other")) && ProfileStore.SelectedSlot == slot,
                "save-slot selection cannot change while the lease is retained");
            string path = ProfileStore.VerificationPath;
            check(throwsInvalidOperation(() => ProfileStore.VerificationPath = Path.Combine(Path.GetDirectoryName(path), "other.sqlite3")) &&
                ProfileStore.VerificationPath == path,
                "verification save selection cannot change while the lease is retained");
            check(throwsInvalidOperation(() => { var ignored = ProfileStore.Load(); }),
                "ordinary selected-owner load is fenced while the lease is retained");
            check(lease != null && operation.HasPending && !ProfileStore.TryGetCommandOwner(owner, out _),
                "retained operation remains pending and hides ordinary command-owner authority");
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                throw new ArgumentException("Missing " + name + " value.");
            return args[index + 1];
        }

        static string Meta(string path, string key)
        {
            using (var db = new SqliteNative(path, true))
                return db.Scalar("SELECT value FROM state_meta WHERE name=?", key);
        }
    }
}
#endif
