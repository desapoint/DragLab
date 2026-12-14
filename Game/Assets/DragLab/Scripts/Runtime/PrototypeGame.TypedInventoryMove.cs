using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal enum NativeInventoryMoveState { Idle, Pending, CheckSave, Recover, Reload, Failed, Succeeded }

    public sealed partial class PrototypeGame
    {
        TypedInventoryMoveOperation inventoryMoveOperation;
        InventoryPublication inventoryMovePublication;
        CartRowsSnapshot inventoryMoveCart;
        string inventoryMoveCartOwner;
        TypedSaveSlotBinding inventoryMoveReloadBinding;
        long inventoryMoveReloadEpoch;
        bool tuneApplyStatusVisible;
        internal NativeInventoryMoveState NativeInventoryMoveState { get; private set; }
        internal string NativeInventoryMoveStatus { get; private set; }
        internal bool NativeTuneApplyStatusVisible => tuneApplyStatusVisible;
        internal bool NativeInventoryMoveBlocksMutation => NativeInventoryMoveState == NativeInventoryMoveState.Pending ||
            NativeInventoryMoveState == NativeInventoryMoveState.CheckSave || NativeInventoryMoveState == NativeInventoryMoveState.Recover ||
            NativeInventoryMoveState == NativeInventoryMoveState.Reload;

        internal bool BeginNativeInventoryMove(StoredEnginePartMove move, PlayerProfile reviewed, long revision)
        {
            if (!CanBeginInventoryMove(reviewed, revision, requireEmptyCart: true)) return false;

            inventoryMoveOperation ??= new TypedInventoryMoveOperation();
            bool began = inventoryMoveOperation.TryBegin(profile, (binding, receipt) =>
            {
                if (!move.MatchesTopology(profile)) throw new InvalidOperationException("The selected part or engine changed.");
                var publication = new InventoryMovePublication(move, Build?.instanceId);
                if (!publication.MatchesLive(profile)) throw new InvalidOperationException("The reviewed engine or part condition changed.");
                var command = new TypedInventoryMoveWrite(binding, receipt, publication.CarId,
                    publication.Placement, publication.Rows, Guid.NewGuid().ToString("N"), RuntimeEntropy.UtcNow.Ticks);
                inventoryMovePublication = publication;
                return command;
            }, out var error);
            return FinishInventoryMoveSubmission(began, error, "Saving part move…");
        }

        internal bool BeginNativeMemberInstallation(IndividualMemberInstallation move, PlayerProfile reviewed, long revision)
        {
            if (move.Purchase?.IsPreview == true)
            {
                notice = "Confirm the replacement to prepare its purchase.";
                return false;
            }
            if (!CanBeginInventoryMove(reviewed, revision, requireEmptyCart: move.Engine != null)) return false;
            inventoryMoveOperation ??= new TypedInventoryMoveOperation();
            bool began = inventoryMoveOperation.TryBeginMemberInstallation(profile, (binding, receipt) =>
            {
                var publication = new MemberInstallationPublication(profile, move, Build?.instanceId);
                if (!publication.MatchesLive(profile)) throw new InvalidOperationException("The reviewed component or inventory changed.");
                var savedCart = profile.inventory.cart;
                if (publication.ConflictsWithCart(profile, cart, cartOwner) ||
                    CartReservations.Active(profile) && publication.ConflictsWithCart(profile, savedCart.lines, savedCart.carId))
                    throw new InvalidOperationException("The cart already uses one of these components or positions.");
                var command = new TypedMemberInstallationWrite(binding, receipt, publication.CarId,
                    publication.Placement, publication.Binding, publication.Rows, Guid.NewGuid().ToString("N"),
                    RuntimeEntropy.UtcNow.Ticks, publication.Purchase);
                inventoryMovePublication = publication;
                return command;
            }, out var error);
            return FinishInventoryMoveSubmission(began, error, "Saving component installation…");
        }

        internal bool BeginNativeEngineRebuild(PlayerProfile reviewed, long revision, bool collecting,
            Func<EngineRebuildPlan> prepare)
        {
            if (!CanBeginInventoryMove(reviewed, revision, requireEmptyCart: false, route: "Garage")) return false;
            inventoryMoveOperation ??= new TypedInventoryMoveOperation();
            bool began = inventoryMoveOperation.TryBeginEngineRebuild(profile, (binding, receipt) =>
            {
                var publication = new EngineRebuildPublication(prepare(), profile, Build?.instanceId, collecting);
                string change = publication.Plan.LiveChange(profile);
                if (change != null) throw new InvalidOperationException(change);
                var command = new TypedEngineRebuildWrite(binding, receipt, publication.Plan);
                inventoryMovePublication = publication;
                return command;
            }, out var error);
            return FinishInventoryMoveSubmission(began, error, collecting ? "Saving rebuilt engine…" : "Saving rebuild order…");
        }

        internal void RefreshRebuiltGarageCar(string carId)
        {
            if (screen == "Garage" && Build?.instanceId == carId) ShowGarageCar();
        }

        bool CanBeginInventoryMove(PlayerProfile reviewed, long revision, bool requireEmptyCart, string route = "Parts")
        {
            if (BlockForPendingSave()) return false;
            if (ReferenceEquals(profile, reviewed) && profile.revision == revision && screen == route &&
                (!requireEmptyCart || cart.Count == 0) && pendingAction == null && !PreferenceWriteLease.IsHeld &&
                !ResultSettlementPending && (race == null || liveRunClosed))
                return true;
            notice = route switch
            {
                "Garage" => "The garage changed. Review the rebuild again.",
                "Tuning" => "Tuning changed or another action is pending. Review the draft again.",
                _ => "The workshop or cart changed. Review the move again."
            };
            return false;
        }

        bool FinishInventoryMoveSubmission(bool began, string error, string pendingMessage)
        {
            if (!began && inventoryMoveOperation.Lease == null)
            {
                inventoryMovePublication = null;
                notice = error;
                return false;
            }
            inventoryMoveCart = CartRowsSnapshot.Capture(cart);
            inventoryMoveCartOwner = cartOwner;
            tuneApplyStatusVisible = inventoryMovePublication is TuneApplyPublication;
            setupLoadStatusVisible = inventoryMovePublication is SetupLoadPublication;
            SetInventoryMoveState(NativeInventoryMoveState.Pending, pendingMessage);
            return true;
        }

        void UpdateNativeInventoryMove()
        {
            if (NativeInventoryMoveState == NativeInventoryMoveState.Pending)
            {
                inventoryMoveOperation.Poll();
                if (inventoryMoveOperation.IsRunning) return;
                var outcome = inventoryMoveOperation.Outcome;
                switch (outcome.Status)
                {
                    case TypedInventoryMoveStatus.Committed:
                        if (ProfileStore.TryPublishInventoryMove(inventoryMoveOperation,
                            () => screen == inventoryMovePublication.Route && cartOwner == inventoryMoveCartOwner && inventoryMoveCart.MatchesRows(cart) &&
                                Build?.instanceId == inventoryMovePublication.CarId &&
                                (screen != "Garage" || !ResultSettlementPending && (race == null || liveRunClosed)) &&
                                inventoryMovePublication.MatchesLive(profile),
                            inventoryMovePublication.Apply, out var publishError))
                            CompleteInventoryMove(inventoryMovePublication.SuccessMessage(false));
                        else
                            SetInventoryMoveState(NativeInventoryMoveState.Recover, tuneApplyStatusVisible ?
                                "Tune and paint were saved. Recover the saved values to continue." : setupLoadStatusVisible ?
                                "The setup was saved. Recover the saved build to continue." : publishError);
                        break;
                    case TypedInventoryMoveStatus.Unknown:
                        SetInventoryMoveState(NativeInventoryMoveState.CheckSave,
                            "The " + inventoryMovePublication.OperationLabel + " could not be confirmed. Check the save before trying again.");
                        break;
                    default:
                        var lease = inventoryMoveOperation.Lease;
                        if (!inventoryMoveOperation.TryDismiss(out var dismissError))
                        {
                            NativeInventoryMoveStatus = dismissError;
                            break;
                        }
                        string operationLabel = inventoryMovePublication.OperationLabel;
                        inventoryMovePublication = null;
                        inventoryMoveCart = null;
                        inventoryMoveCartOwner = null;
                        if (outcome.Status == TypedInventoryMoveStatus.Stale)
                        {
                            inventoryMoveReloadBinding = new TypedSaveSlotBinding(lease.Path, lease.Slot, outcome.ExpectedOwner.Generation);
                            inventoryMoveReloadEpoch = lease.Epoch;
                            SetInventoryMoveState(NativeInventoryMoveState.Reload, "The save changed. Reload the garage to review the " + operationLabel + " again.");
                        }
                        else
                            SetInventoryMoveState(NativeInventoryMoveState.Failed, outcome.Error ?? "The " + operationLabel + " was rolled back. Try again.");
                        break;
                }
            }
            nativeMenu?.UpdateEngineInventoryMoveDialog();
            nativeMenu?.UpdateSetupLoadDialog();
        }

        internal void ResolveNativeInventoryMove()
        {
            if (NativeInventoryMoveState == NativeInventoryMoveState.CheckSave)
            {
                if (inventoryMoveOperation.TryCheckSave(out var error))
                    SetInventoryMoveState(NativeInventoryMoveState.Pending, "Checking the saved " + inventoryMovePublication.OperationLabel + "…");
                else
                    NativeInventoryMoveStatus = error;
            }
            else if (NativeInventoryMoveState == NativeInventoryMoveState.Recover)
                RecoverInventoryMove();
            else if (NativeInventoryMoveState == NativeInventoryMoveState.Reload)
                ReloadInventoryMoveOwner();
        }

        void RecoverInventoryMove()
        {
            var lease = inventoryMoveOperation.Lease;
            if (!ProfileStore.TryControlledRecoveryLoad(lease, out var recovered, out var receipt, out var error))
            {
                NativeInventoryMoveStatus = error;
                return;
            }
            var committed = inventoryMoveOperation.Outcome.NextOwner;
            bool matches;
            try
            {
                matches = inventoryMovePublication.MatchesRecovered(recovered, inventoryMoveOperation, receipt);
            }
            catch (Exception problem)
            {
                ProfileStore.AbandonControlledRecoveryLoad(lease);
                NativeInventoryMoveStatus = "Could not verify the saved " + inventoryMovePublication.OperationLabel + ". " + problem.Message;
                return;
            }
            if (!matches)
            {
                ProfileStore.AbandonControlledRecoveryLoad(lease);
                NativeInventoryMoveStatus = "The recovered save does not contain the verified " + inventoryMovePublication.OperationLabel + ".";
                return;
            }
            if (!ProfileStore.TryCompleteControlledRecovery(lease, recovered, receipt, committed.Generation,
                committed.CommitId, committed.LedgerRevision, out error))
            {
                NativeInventoryMoveStatus = error;
                return;
            }
            bool retainDraft = receipt.CommitId == committed.CommitId && inventoryMoveCartOwner == cartOwner &&
                inventoryMoveCart.MatchesRows(cart) && recovered.SelectedCar?.instanceId == inventoryMovePublication.CarId;
            UseRecoveredInventoryMoveOwner(recovered, retainDraft);
            CompleteInventoryMove(inventoryMovePublication.SuccessMessage(true));
        }

        void ReloadInventoryMoveOwner()
        {
            ProfileStore.CaptureSelectedContext(out var slot, out var path, out var epoch);
            var expected = inventoryMoveReloadBinding;
            if (epoch != inventoryMoveReloadEpoch || !expected.Matches(new TypedSaveSlotBinding(path, slot, expected.ResetGeneration)))
            {
                NativeInventoryMoveStatus = "The selected save changed. Reopen the game to review its workshop.";
                return;
            }
            PlayerProfile refreshed;
            try
            {
                refreshed = ProfileStore.Load(false);
                if (!ProfileStore.TryGetCommandOwner(refreshed, out var binding) || !expected.Matches(binding))
                    throw new InvalidOperationException("The current save could not be verified. Reopen the game to recover it.");
            }
            catch (Exception problem)
            {
                NativeInventoryMoveStatus = problem.Message;
                return;
            }
            UseRecoveredInventoryMoveOwner(refreshed);
            CompleteInventoryMove(tuneApplyStatusVisible ? "Garage reloaded. Review the tune again." : setupLoadStatusVisible ?
                "Garage reloaded. Review the setup again." : "Garage reloaded. Review the move again.");
        }

        void UseRecoveredInventoryMoveOwner(PlayerProfile recovered, bool retainDraft = false)
        {
            profile = recovered;
            settings = recovered.driving;
            if (retainDraft) return;
            cartOwner = null;
            cart.Clear();
            PrepareNativeCart();
        }

        void CompleteInventoryMove(string message)
        {
            if (inventoryMovePublication is SalePublication && screen == "Valuation")
            {
                EndNativeInventorySaleReview(valuationSaleQuote);
                valuationQuote = null;
                valuationSaleQuote = null;
                saleConfirmation = null;
                valuationStatus = message;
            }
            inventoryMovePublication = null;
            inventoryMoveCart = null;
            inventoryMoveCartOwner = null;
            inventoryMoveReloadBinding = null;
            InvalidateCheckoutViews();
            SetInventoryMoveState(NativeInventoryMoveState.Succeeded, message);
            if (tuneApplyStatusVisible || setupLoadStatusVisible) ResetTuneDraftAfterPublication();
        }

        void SetInventoryMoveState(NativeInventoryMoveState state, string status)
        {
            NativeInventoryMoveState = state;
            notice = NativeInventoryMoveStatus = status;
        }

        void ResetTuneDraftAfterPublication()
        {
            settings = profile.driving;
            saveDelay = 0;
            ShowGarageCar();
            var selected = profile.SelectedCar;
            draft = selected == null ? null : new TuneDraft(selected, profile.revision);
        }

        abstract class InventoryPublication
        {
            internal string CarId { get; }
            internal virtual string Route => "Parts";
            internal virtual string OperationLabel => "move";
            protected InventoryPublication(string carId) => CarId = carId;
            internal abstract bool MatchesLive(PlayerProfile owner);
            internal abstract bool MatchesRecovered(PlayerProfile owner, TypedInventoryMoveOperation operation,
                SqliteStateOwnerReceipt receipt);
            internal abstract void Apply();
            internal virtual string SuccessMessage(bool recovered) => recovered ? "Part move recovered." : "Part move saved.";

            protected static bool Same(TypedStateRecord expected, TypedStateRecord actual) => ReferenceEquals(expected, actual) ||
                expected != null && actual != null && expected.CanonicalBytes().AsSpan().SequenceEqual(actual.CanonicalBytes());
        }

        sealed class TuneApplyPublication : InventoryPublication
        {
            readonly PrototypeGame game;
            readonly TuneDraft acceptedDraft;
            readonly PreparedTuneApply plan;
            readonly PlayerProfile owner;
            readonly Tune acceptedValues;
            readonly string acceptedPaint;
            internal override string Route => "Tuning";
            internal override string OperationLabel => "tune Apply";

            internal TuneApplyPublication(PrototypeGame game, TuneDraft acceptedDraft, PreparedTuneApply plan, PlayerProfile owner)
                : base(plan.VehicleInstanceId)
            { this.game = game; this.acceptedDraft = acceptedDraft; this.plan = plan; this.owner = owner;
              acceptedValues = acceptedDraft.values.Copy(); acceptedPaint = acceptedDraft.paint; }

            internal override bool MatchesLive(PlayerProfile current)
                => ReferenceEquals(current, owner) && ReferenceEquals(game.draft, acceptedDraft) &&
                    acceptedDraft.vehicleInstanceId == CarId && acceptedDraft.revision == plan.ExpectedRevision &&
                    ReservedBuildValues.SameTuneValues(acceptedDraft.values, acceptedValues) &&
                    acceptedDraft.paint == acceptedPaint && plan.MatchesBefore(current);

            internal override bool MatchesRecovered(PlayerProfile current, TypedInventoryMoveOperation operation,
                SqliteStateOwnerReceipt receipt) => operation.VerifyRecoveredTuneApply(receipt);

            internal override void Apply() => plan.ApplyTo(owner);

            internal override string SuccessMessage(bool recovered)
                => recovered ? "Tune and paint recovered." : "Tune and paint saved.";
        }

        sealed class EngineRebuildPublication : InventoryPublication
        {
            readonly PlayerProfile owner;
            readonly bool collecting;
            internal EngineRebuildPlan Plan { get; }
            internal override string Route => "Garage";
            internal override string OperationLabel => collecting ? "rebuild collection" : "rebuild order";

            internal EngineRebuildPublication(EngineRebuildPlan plan, PlayerProfile owner, string selectedCarId, bool collecting)
                : base(selectedCarId)
            {
                Plan = plan;
                this.owner = owner;
                this.collecting = collecting;
            }

            internal override bool MatchesLive(PlayerProfile profile) => Plan.MatchesLive(profile);
            internal override bool MatchesRecovered(PlayerProfile profile, TypedInventoryMoveOperation operation,
                SqliteStateOwnerReceipt receipt) => operation.VerifyRecoveredEngineRebuild(receipt);
            internal override void Apply() => Plan.Apply(owner);
            internal override string SuccessMessage(bool recovered) => recovered ? "Rebuild save recovered." :
                collecting ? "Rebuilt engine collected." : "Engine rebuild ordered.";
        }

        sealed class InventoryMovePublication : InventoryPublication
        {
            readonly StoredEnginePartMove move;
            internal readonly TypedStateRecord Placement;
            internal readonly CheckoutRowDelta[] Rows;

            internal InventoryMovePublication(StoredEnginePartMove move, string carId) : base(carId)
            {
                this.move = move;
                Placement = TypedOwnerPlacementRecords.CaptureEnginePlacement(move.Engine);
                var rows = new List<CheckoutRowDelta>();
                foreach (var part in move.Parts)
                {
                    rows.Add(new CheckoutRowDelta(TypedPartRecord.CaptureHardware(part.Before, part.Order),
                        TypedPartRecord.CaptureHardware(part.After, part.Order)));
                    rows.Add(new CheckoutRowDelta(Component(part.Before), Component(part.After)));
                    Keep(rows, TypedPartRecord.CaptureCondition(part.Before.instanceId, part.Before.condition));
                    foreach (var member in TypedPartRecord.CaptureMembers(part.Before)) Keep(rows, member);
                }
                var before = Bindings(move.Engine.instanceId, move.BeforeBindings).ToDictionary(row => (row.TableName, row.RecordKey));
                var after = Bindings(move.Engine.instanceId, move.AfterBindings).ToDictionary(row => (row.TableName, row.RecordKey));
                foreach (var key in before.Keys.Union(after.Keys))
                {
                    before.TryGetValue(key, out var old);
                    after.TryGetValue(key, out var next);
                    rows.Add(new CheckoutRowDelta(old, next));
                }
                Rows = rows.ToArray();
            }

            internal override bool MatchesLive(PlayerProfile owner)
                => move.MatchesTopology(owner) && Matches(owner, after: false);

            internal override bool MatchesRecovered(PlayerProfile owner, TypedInventoryMoveOperation operation,
                SqliteStateOwnerReceipt receipt) => receipt.CommitId != operation.Outcome.NextOwner.CommitId || Matches(owner, after: true);

            internal override void Apply() => move.Apply();

            bool Matches(PlayerProfile owner, bool after)
            {
                int memberCount = 0;
                var physical = new Dictionary<(string Table, string Key), TypedStateRecord>();
                foreach (var part in move.Parts)
                {
                    if (part.Order >= owner.parts.Count) return false;
                    var item = owner.parts[part.Order];
                    if (item.instanceId != part.Before.instanceId) return false;
                    Add(TypedPartRecord.CaptureHardware(item, part.Order));
                    Add(Component(item));
                    Add(TypedPartRecord.CaptureCondition(item.instanceId, item.condition));
                    var members = TypedPartRecord.CaptureMembers(item);
                    memberCount += members.Length;
                    foreach (var row in members) Add(row);
                }

                var engine = owner.engines.Find(item => item.instanceId == move.Engine.instanceId);
                var bindings = after ? move.AfterBindings : move.BeforeBindings;
                if (engine == null || engine.slots.Count != bindings.Length ||
                    !Same(Placement, TypedOwnerPlacementRecords.CaptureEnginePlacement(engine)) ||
                    memberCount != Rows.Count(row => row.Key.TableName == "part_members"))
                    return false;
                foreach (var row in Bindings(engine.instanceId, engine.slots)) Add(row);
                foreach (var row in Rows)
                {
                    physical.TryGetValue((row.Key.TableName, row.Key.RecordKey), out var observed);
                    if (!Same(after ? row.After : row.Before, observed)) return false;
                }
                return true;

                void Add(TypedStateRecord row) => physical.Add((row.TableName, row.RecordKey), row);
            }

            static void Keep(List<CheckoutRowDelta> rows, TypedStateRecord record) => rows.Add(new CheckoutRowDelta(record, record));

            static TypedStateRecord Component(PartInstance part) =>
                new TypedStateRecord("components", part.instanceId, new[]
                {
                    TypedStateField.Text("id", part.instanceId), TypedStateField.Text("definition_id", part.definitionId),
                    string.IsNullOrEmpty(part.ownerId) ? TypedStateField.Null("owner_id") : TypedStateField.Text("owner_id", part.ownerId),
                    TypedStateField.Int64("location", (int)part.location)
                });

            static IEnumerable<TypedStateRecord> Bindings(string engineId, IReadOnlyList<SlotBinding> bindings)
            {
                var owner = TypedStateField.Text("owner_id", engineId);
                for (int index = 0; index < bindings.Count; index++)
                {
                    var binding = bindings[index];
                    yield return TypedOwnerPlacementRecords.CaptureBinding(engineId, binding, index);
                    var slot = TypedStateField.Text("slot", binding.slot);
                    yield return new TypedStateRecord("installed_slots", TypedStateEncoding.CompositeKey(owner, slot),
                        new[] { owner, slot, TypedStateField.Text("part_id", binding.partInstanceId) });
                }
            }
        }
    }
}
