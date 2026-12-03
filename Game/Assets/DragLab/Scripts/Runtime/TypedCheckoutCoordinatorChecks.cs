#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Adversarial scheduler and result checks for the retained typed checkout operation.</summary>
    public static class TypedCheckoutCoordinatorChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static int passed;

        sealed class FakeExecutor : ITypedCheckoutExecutor
        {
            internal CheckoutDurableBaseline Baseline;
            internal string ReadFailure;
            internal Func<TypedSaveSlotBinding, TypedCheckoutWriteCommand, TypedCheckoutWriteOutcome> CommitAction;
            internal Func<TypedSaveSlotBinding, TypedCheckoutWriteCommand, TypedCheckoutWriteOutcome> ReconcileAction;
            internal int Reads, Commits, Reconciles;
            internal TypedCheckoutWriteCommand LastCommit, LastReconcile;
            public CheckoutDurableBaseline ReadBaseline(TypedSaveSlotBinding binding, SqliteStateOwnerReceipt expected, CheckoutBaselineRequest request)
            { Interlocked.Increment(ref Reads); if (ReadFailure != null) throw new IOException(ReadFailure); return Baseline; }
            public TypedCheckoutWriteOutcome Commit(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command)
            { Interlocked.Increment(ref Commits); LastCommit = command; return CommitAction == null ? null : CommitAction(binding, command); }
            public TypedCheckoutWriteOutcome Reconcile(TypedSaveSlotBinding binding, TypedCheckoutWriteCommand command)
            { Interlocked.Increment(ref Reconciles); LastReconcile = command; return ReconcileAction == null ? null : ReconcileAction(binding, command); }
        }

        sealed class QueueHarness
        {
            internal readonly List<WaitCallback> Callbacks = new List<WaitCallback>();
            internal bool Refuse, ThrowOnQueue, RunBeforeReturn, Inline;
            internal bool Queue(WaitCallback callback)
            {
                Callbacks.Add(callback);
                if (Inline) callback(null);
                if (RunBeforeReturn) Run();
                if (ThrowOnQueue) throw new IOException("injected scheduler throw");
                return !Refuse;
            }
            internal void Run(int index = -1)
            {
                var callback = index < 0 ? Callbacks[Callbacks.Count - 1] : Callbacks[index];
                Task.Run(() => callback(null)).GetAwaiter().GetResult();
            }
        }

        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException("S07 coordinator check failed: " + label);
            passed++;
        }

        static readonly TypedSaveSlotBinding Binding = new TypedSaveSlotBinding(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "s07-coordinator.sqlite3")), "slot-1", 7);
        static readonly SqliteStateOwnerReceipt Receipt = new SqliteStateOwnerReceipt(12, 7, 4, 2, "physics-v1");
        static readonly CheckoutBaselineRequest Request = new CheckoutBaselineRequest("car-A", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<int>());

        static CheckoutDurableBaseline Baseline(TypedSaveSlotBinding binding = null, SqliteStateOwnerReceipt receipt = null,
            CheckoutBaselineRequest request = null)
        {
            binding = binding ?? Binding; receipt = receipt ?? Receipt; request = request ?? Request;
            return new CheckoutDurableBaseline(binding, receipt, request,
                new Dictionary<(string Table, string Key), TypedStateRecord>(),
                new SqliteEconomyState(900, receipt.LedgerRevision, 638000000000000000L).AsStateRecord(),
                0, null, -1, -1, -1, -1);
        }

        static TypedCheckoutWriteCommand Command()
        {
            var line = new PartCartLine { definitionId = "brake-set", quantity = 1, action = CartAction.Move,
                assetId = "asset-A", destination = InventoryKind.Storage, destinationId = SharedInventory.Storage };
            var accepted = new CheckoutReceiptIntentBody("car-A", "quote-A", 638000000000000100L,
                638000000000000200L, 0, CartRowsSnapshot.Capture(new[] { line }));
            var result = new CheckoutReceiptResultBody("car-A", "quote-A", 900, 900, 4, 5, 12, 13,
                new[] { new CheckoutReceiptLineOutcome(CartAction.Move, 0, 0, 0, 0, 0,
                    Array.Empty<string>(), Array.Empty<string>(), new[] { "asset-A" }) });
            var version = new StateCommandVersionFence(4, 12, 2);
            var intent = new TypedCheckoutReceiptIntent(new StateCommandIdentity("slot-1", 7, "op-A"), version,
                "physics-v1", accepted.IssuedTick, CheckoutReceiptIntentCodec.Encode(accepted));
            return new TypedCheckoutWriteCommand(Binding, intent, result,
                new SqliteEconomyState(900, 4, 638000000000000000L).AsStateRecord(), 0, null, -1,
                Array.Empty<CheckoutRowDelta>());
        }

        static TypedCheckoutCoordinator Begin(FakeExecutor executor, QueueHarness queue)
        {
            executor.Baseline = Baseline();
            var coordinator = new TypedCheckoutCoordinator(executor, queue.Queue);
            Check(coordinator.TryBegin(Binding, Receipt, Request, out _), "baseline operation accepted");
            queue.Run(); coordinator.Poll();
            Check(coordinator.PendingState == TypedCheckoutCoordinatorState.ReadyToPrepare, "detached baseline delivered to owner thread");
            return coordinator;
        }

        static void Scheduling()
        {
            var refusedQueue = new QueueHarness { Refuse = true };
            var refusedExecutor = new FakeExecutor { Baseline = Baseline() };
            var refused = new TypedCheckoutCoordinator(refusedExecutor, refusedQueue.Queue);
            Check(!refused.TryBegin(Binding, Receipt, Request, out _) && refused.PendingState == TypedCheckoutCoordinatorState.Idle,
                "refused baseline scheduling releases reservation");
            refusedQueue.Run(); refused.Poll();
            Check(refusedExecutor.Reads == 0 && !refused.HasPending, "a late callback after refusal cannot start storage work");

            var queue = new QueueHarness(); var executor = new FakeExecutor { Baseline = Baseline() };
            var c = new TypedCheckoutCoordinator(executor, queue.Queue);
            Check(c.TryBegin(Binding, Receipt, Request, out _), "queued baseline accepted");
            queue.Run(); queue.Run(); c.Poll();
            Check(executor.Reads == 1 && c.PendingState == TypedCheckoutCoordinatorState.ReadyToPrepare,
                "duplicate callback cannot execute the same baseline twice");

            var acceptedQueue = new QueueHarness { RunBeforeReturn = true, ThrowOnQueue = true };
            var acceptedExecutor = new FakeExecutor { Baseline = Baseline() };
            var accepted = new TypedCheckoutCoordinator(acceptedExecutor, acceptedQueue.Queue);
            Check(accepted.TryBegin(Binding, Receipt, Request, out _), "scheduler throw after callback acceptance keeps operation pending");
            accepted.Poll();
            Check(acceptedExecutor.Reads == 1 && accepted.PendingState == TypedCheckoutCoordinatorState.ReadyToPrepare,
                "accepted-then-throws callback safely publishes completion");

            var inlineQueue = new QueueHarness { Inline = true };
            var inlineExecutor = new FakeExecutor { Baseline = Baseline() };
            var inline = new TypedCheckoutCoordinator(inlineExecutor, inlineQueue.Queue);
            Check(!inline.TryBegin(Binding, Receipt, Request, out _), "inline baseline callback is refused before entering storage");
            inline.Poll();
            Check(inlineExecutor.Reads == 0 && inline.PendingState == TypedCheckoutCoordinatorState.Idle,
                "an inline callback cannot execute SQLite work on the owner thread");

            inlineQueue.Inline = false;
            inline = Begin(inlineExecutor, inlineQueue);
            inlineQueue.Inline = true;
            Check(!inline.TryCommit(Command(), out _) && inline.PendingState == TypedCheckoutCoordinatorState.ReadyToPrepare,
                "the ordinary commit entry point requires detached assembly even in the Editor");
            Check(!inline.TryCommitBaselineForChecks(Command(), out _) && inline.PendingState == TypedCheckoutCoordinatorState.ReadyToPrepare,
                "an inline write fails before dispatch and leaves a cancellable preparation");
            inlineQueue.Run();
            inline.Poll();
            Check(inlineExecutor.Commits == 0 && inline.TryCancelPreparation("inline scheduler", out _) && inline.Acknowledge(false, out _),
                "a late duplicate cannot start an inline-rejected commit or keep the owner pinned");

            var delayedQueue = new QueueHarness();
            var delayedExecutor = new FakeExecutor();
            var delayed = Begin(delayedExecutor, delayedQueue);
            Check(delayed.TryCommitBaselineForChecks(Command(), out _), "scheduler reports acceptance before delivery of the write callback");
            delayedQueue.Callbacks.Last()(null);
            delayedQueue.Run();
            delayed.Poll();
            Check(delayedExecutor.Commits == 0 && delayed.PendingState == TypedCheckoutCoordinatorState.Terminal &&
                delayed.Acknowledge(false, out _), "delayed owner-thread delivery proves no write and drains any duplicate");
        }

        static void CancellationDrains()
        {
            var queue = new QueueHarness(); var executor = new FakeExecutor { Baseline = Baseline() };
            var c = new TypedCheckoutCoordinator(executor, queue.Queue);
            Check(c.TryBegin(Binding, Receipt, Request, out _) && c.TryCancelPreparation("user cancelled", out _),
                "baseline cancellation marks the in-flight read");
            Check(!c.Acknowledge(true, out _) && c.HasPending, "cancelled read remains reserved until its callback drains");
            queue.Run(); c.Poll();
            Check(c.PendingState == TypedCheckoutCoordinatorState.Terminal && executor.Reads == 1,
                "late baseline callback drains into terminal cancellation");
            Check(c.Acknowledge(true, out _) && c.PendingState == TypedCheckoutCoordinatorState.Idle,
                "terminal cancellation releases only after callback drain");
        }

        static void WorkerReadFailureAndAuthentication()
        {
            var queue = new QueueHarness();
            var failedExecutor = new FakeExecutor { ReadFailure = "injected baseline worker failure" };
            var failed = new TypedCheckoutCoordinator(failedExecutor, queue.Queue);
            Check(failed.TryBegin(Binding, Receipt, Request, out _) && failed.PendingState == TypedCheckoutCoordinatorState.BaselineInFlight,
                "baseline worker failure fixture is accepted asynchronously");
            queue.Run();
            Check(failed.PendingState == TypedCheckoutCoordinatorState.BaselineInFlight,
                "worker completion is not observed before owner-thread polling");
            failed.Poll();
            Check(failed.PendingState == TypedCheckoutCoordinatorState.Terminal &&
                failed.PendingOutcome.Status == TypedCheckoutCommitStatus.Rejected && failedExecutor.Reads == 1,
                "baseline worker failure becomes a terminal no-write result after polling");
            Check(failed.Acknowledge(false, out _) && failed.PendingState == TypedCheckoutCoordinatorState.Idle,
                "failed baseline releases only after terminal acknowledgement");

            var mismatchedExecutor = new FakeExecutor
            {
                Baseline = Baseline(receipt: new SqliteStateOwnerReceipt(13, 7, 4, 2, "physics-v1"))
            };
            var mismatched = new TypedCheckoutCoordinator(mismatchedExecutor, queue.Queue);
            Check(mismatched.TryBegin(Binding, Receipt, Request, out _), "unauthenticated baseline fixture is queued");
            queue.Run();
            Check(mismatched.PendingState == TypedCheckoutCoordinatorState.BaselineInFlight,
                "baseline authentication is deferred until owner-thread polling");
            mismatched.Poll();
            Check(mismatched.PendingState == TypedCheckoutCoordinatorState.Terminal &&
                mismatched.PendingOutcome.Status == TypedCheckoutCommitStatus.Rejected && mismatchedExecutor.Reads == 1,
                "baseline with a mismatched owner receipt is rejected before assembly or commit");
            Check(mismatched.Acknowledge(false, out _) && mismatched.TryBegin(Binding, Receipt, Request, out _),
                "authenticated-baseline rejection releases the slot for a fresh retry");
            queue.Run(); mismatched.Poll();
            Check(mismatched.PendingState == TypedCheckoutCoordinatorState.Terminal,
                "retry still requires a baseline matching the original owner receipt");
            Check(mismatched.Acknowledge(false, out _), "retried authentication failure is explicitly acknowledged");
        }

        static void UnknownCommitAndReconcile()
        {
            var queue = new QueueHarness(); var executor = new FakeExecutor
            { Baseline = Baseline(), CommitAction = (_, __) => throw new IOException("commit worker threw") };
            var c = Begin(executor, queue); var command = Command();
            Check(c.TryCommitBaselineForChecks(command, out _), "valid command queued once");
            queue.Run(); c.Poll();
            Check(c.PendingState == TypedCheckoutCoordinatorState.OutcomeUnknown && ReferenceEquals(c.PendingCommand, command),
                "thrown commit becomes unknown and retains exact command");
            Check(!c.Acknowledge(true, out _) && !c.TryCancelPreparation("cancel", out _),
                "unknown outcome cannot be acknowledged or cancelled");
            Check(!c.TryCommitBaselineForChecks(command, out _), "unknown command cannot be retried as a fresh write");
            Check(c.TryReconcile(out _), "unknown command admits reconciliation");
            Check(executor.LastReconcile == null && executor.Reconciles == 0, "reconcile dispatch remains asynchronous");
            executor.ReconcileAction = (_, _) => new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Rejected, null, "cannot verify save");
            queue.Run(); c.Poll();
            Check(c.PendingState == TypedCheckoutCoordinatorState.OutcomeUnknown && ReferenceEquals(executor.LastReconcile, command),
                "a rejected lookup retains the exact original command and cannot release the owner");
            Check(c.TryReconcile(out _), "the unresolved request permits another receipt lookup");
            executor.ReconcileAction = (_, _) => new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.NotCommitted, null, "unproven");
            queue.Run(); c.Poll();
            Check(c.PendingState == TypedCheckoutCoordinatorState.OutcomeUnknown && c.TryReconcile(out _),
                "absence without the original durable commit remains unknown");
            executor.ReconcileAction = (_, _) => new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.NotCommitted, null, "receipt absent", 12);
            queue.Run(); c.Poll();
            Check(c.PendingState == TypedCheckoutCoordinatorState.Terminal && c.PendingOutcome.Status == TypedCheckoutCommitStatus.NotCommitted,
                "authoritative not-committed reconciliation is terminal");
            Check(c.Acknowledge(true, out _) && executor.Commits == 1 && executor.Reconciles == 3,
                "terminal reconciliation releases without issuing another commit");
        }

        static void UnknownMalformedReplies()
        {
            var wrongLine = new CheckoutReceiptLineOutcome(CartAction.Move, 0, 0, 0, 0, 0,
                Array.Empty<string>(), Array.Empty<string>(), new[] { "different-asset" });
            var wrongResult = new CheckoutReceiptResultBody("car-A", "quote-A", 900, 900, 4, 5, 12, 13, new[] { wrongLine });
            foreach (var reply in new TypedCheckoutWriteOutcome[] { null,
                new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Committed, null, null, 13),
                new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Committed, Command().Result, null, 14),
                new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Committed, wrongResult, null, 13) })
            {
                var queue = new QueueHarness(); var executor = new FakeExecutor { Baseline = Baseline(), CommitAction = (_, __) => reply };
                var c = Begin(executor, queue); var command = Command();
                Check(c.TryCommitBaselineForChecks(command, out _), "malformed reply command queued"); queue.Run(); c.Poll();
                Check(c.PendingState == TypedCheckoutCoordinatorState.OutcomeUnknown && ReferenceEquals(c.PendingCommand, command),
                    "null or malformed commit reply remains unknown with command retained");
            }
        }

        static void DurableReplay()
        {
            var queue = new QueueHarness();
            var executor = new FakeExecutor();
            var c = Begin(executor, queue);
            var command = Command();
            Check(c.TryCommitBaselineForChecks(command, out _), "command awaiting durable replay is queued");
            queue.Run(); c.Poll();
            Check(c.TryReconcile(out _), "missing commit response can request a receipt read");
            var replay = CheckoutReceiptResultCodec.Decode(CheckoutReceiptResultCodec.Encode(command.Result));
            executor.ReconcileAction = (_, _) => new TypedCheckoutWriteOutcome(TypedCheckoutCommitStatus.Replayed, replay, null, 15);
            queue.Run(); c.Poll();
            Check(c.PendingState == TypedCheckoutCoordinatorState.CommittedAwaitingHandling &&
                c.PendingOutcome.DurableCommit == 15 && c.PendingOutcome.Result.CommitAfter == 13,
                "exact replay retains its original result and reports the newer observed owner commit");
            Check(!c.Acknowledge(false, out _) && c.Acknowledge(true, out _) && !c.HasPending,
                "durable result remains retained until explicit owner handling");
        }

        public static void RunStandalone()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode || !args.Contains("-batchmode"))
                throw new InvalidOperationException("Run checkout coordinator checks in a batch Editor outside Play Mode.");
            string run = Argument(args, "--draglab-s07-coordinator-run");
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= 11 || run != Path.GetFileName(run) ||
                run.Contains("..") || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide --draglab-s07-coordinator-run diagnostic-<name>.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07COORDINATOR", run));
            if (Directory.Exists(root)) throw new IOException("Choose a new checkout coordinator run directory.");
            Directory.CreateDirectory(root);
            var report = new StringBuilder("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version + "\n");
            passed = 0;
            try
            {
                Scheduling();
                CancellationDrains();
                WorkerReadFailureAndAuthentication();
                UnknownCommitAndReconcile();
                UnknownMalformedReplies();
                DurableReplay();
                string marker = "S07 checkout coordinator RESULT PASS count=" + passed.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(marker); Debug.Log(marker);
            }
            catch (Exception error) { report.AppendLine("S07 checkout coordinator RESULT FAIL count=" + passed.ToString(CultureInfo.InvariantCulture)).AppendLine(error.ToString()); throw; }
            finally { File.WriteAllText(Path.Combine(root, "checkout-coordinator-checks.txt"), report.ToString(), Utf8); }
        }

        static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing " + name + ".");
            return args[index + 1];
        }
    }
}
#endif
