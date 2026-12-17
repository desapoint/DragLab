using System;
using System.Collections.Generic;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal enum NativeMaintenanceReservationState { Idle, Pending, CheckSave, Recover, Failed, Succeeded }

    public sealed partial class PrototypeGame
    {
        // Only this owner-thread value retains references to live car and dealer state.
        sealed class MaintenanceReservationPublication
        {
            internal readonly string CarId;
            internal readonly string SelectedCarId;
            internal readonly CheckoutCarCoreWitness ReviewedCar;
            internal readonly MaintenanceReplacementActionProof Review;
            internal readonly CartReservationState Hold;
            internal readonly PartCartLine[] CartRows;
            internal readonly DealerStock[] ReleasedDealer;
            internal readonly string[] AvailableUsedIds;
            internal readonly int[] StockOrders;
            internal readonly Dictionary<string, int> HeldStockOrders;
            internal readonly TypedStateRecord[] StockFacts;
            internal readonly TypedStateRecord Epoch;
            internal readonly long EconomyTick;

            internal MaintenanceReservationPublication(PlayerProfile owner, string carId,
                MaintenanceReplacementActionProof review, ReplacementCartPlan quote)
            {
                CarId = carId;
                SelectedCarId = owner.selectedOwnedVehicleId;
                ReviewedCar = new CheckoutCarCoreWitness(owner.cars.Find(car => car.instanceId == carId)
                    ?? throw new InvalidOperationException("The reviewed replacement car is unavailable."));
                Review = review;
                var prepared = CartReservations.PrepareCapture(owner, carId, quote.lines);
                Hold = prepared.Changed ? prepared.State : owner.inventory.cart;
                if (Hold == null || Hold.carId != carId)
                    throw new InvalidOperationException("The reviewed replacement hold is unavailable.");
                CartRows = Hold.lines.Select(line => line.Copy()).ToArray();
                ReleasedDealer = prepared.ReleasedOldUsedRows;
                AvailableUsedIds = owner.inventory.dealer.Select(row => row.Id).ToArray();
                var market = owner.inventory.market;
                Epoch = TypedMarketRecords.CaptureEpoch(market, owner.vehicleStock);
                EconomyTick = owner.lastEconomyUtcTicks;
                var quotedStock = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var row in quote.QueryTotal.PurchaseRows ?? Array.Empty<CartQueryPurchaseRow>())
                    if (row.MarketSourceOrdinal >= 0) quotedStock[row.DefinitionId] = row.MarketSourceOrdinal;
                var orders = quotedStock.Values.ToHashSet();
                HeldStockOrders = new Dictionary<string, int>(StringComparer.Ordinal);
                using var catalog = CartApplyCatalogReaders.Scoped(owner.catalog);
                using var shelf = ScopedMarketReadSet.OpenBorrowed(owner, catalog);
                foreach (string definitionId in Hold.supply.Where(row => row.generation == market.generation)
                    .Select(row => row.definitionId).Distinct(StringComparer.Ordinal))
                {
                    // A canonical product can be stocked under another authored alias.
                    // Retained units can also have a source the free-supply quote never visits.
                    if (!quotedStock.TryGetValue(definitionId, out int order))
                        order = shelf.Stock(catalog.FindDefinition(definitionId)).RowOrdinal;
                    if (order < 0) throw new InvalidOperationException("Held replacement supply has no current stock source.");
                    HeldStockOrders.Add(definitionId, order);
                    orders.Add(order);
                }
                StockOrders = orders.OrderBy(order => order).ToArray();
                StockFacts = CaptureStock(owner);
            }

            TypedStateRecord[] CaptureStock(PlayerProfile owner)
            {
                var market = owner.inventory.market;
                var rows = new List<TypedStateRecord>();
                foreach (int order in StockOrders)
                {
                    var stock = market.parts[order];
                    rows.Add(TypedMarketRecords.CaptureStock(market.generation, order, stock));
                    for (int alias = 0; alias < stock.definitions.Count; alias++)
                        rows.Add(TypedMarketRecords.CaptureAlias(market.generation, order, alias, stock.definitions[alias]));
                }
                return rows.ToArray();
            }

            internal bool Matches(PrototypeGame game)
            {
                var owner = game.profile;
                if (game.screen != "Garage" || owner.lastEconomyUtcTicks != EconomyTick ||
                    owner.selectedOwnedVehicleId != SelectedCarId || !ReviewedCar.Matches(owner.cars.Find(car => car.instanceId == CarId)) ||
                    !SameRecord(Epoch, TypedMarketRecords.CaptureEpoch(owner.inventory.market, owner.vehicleStock)) ||
                    !Review.MatchesCurrentOwner(owner, CarId, game.NativeReplacementCartSnapshot(CarId)) ||
                    !AvailableUsedIds.SequenceEqual(owner.inventory.dealer.Select(row => row.Id), StringComparer.Ordinal) ||
                    ReleasedDealer.Any(row => !owner.inventory.dealer.Contains(row)))
                    return false;
                var current = CaptureStock(owner);
                if (StockFacts.Length != current.Length) return false;
                for (int i = 0; i < current.Length; i++)
                    if (!SameRecord(StockFacts[i], current[i])) return false;
                return true;
            }

            internal bool MatchesRecoveredHold(PlayerProfile recovered)
            {
                var expected = TypedCartHoldRecords.Capture(Hold);
                var observed = TypedCartHoldRecords.Capture(recovered.inventory.cart);
                if (expected.Length != observed.Length) return false;
                for (int i = 0; i < expected.Length; i++)
                    if (!SameRecord(expected[i], observed[i])) return false;
                return true;
            }

            static bool SameRecord(TypedStateRecord before, TypedStateRecord after)
                => before.CanonicalBytes().AsSpan().SequenceEqual(after.CanonicalBytes());
        }

        TypedCartHoldCoordinator maintenanceReservation;
        MaintenanceReservationPublication maintenancePublication;
        NativeMaintenanceReservationState maintenanceReservationState;
        string maintenanceReservationStatus;
        TypedSaveSlotBinding maintenanceReloadBinding;
        long maintenanceReloadEpoch;

        internal NativeMaintenanceReservationState MaintenanceReservationState => maintenanceReservationState;
        internal string MaintenanceReservationStatus => maintenanceReservationStatus;
        internal bool MaintenanceReservationBlocksMutation => maintenanceReservationState == NativeMaintenanceReservationState.Pending ||
            maintenanceReservationState == NativeMaintenanceReservationState.CheckSave ||
            maintenanceReservationState == NativeMaintenanceReservationState.Recover;
        internal bool MaintenanceReservationNeedsReload => maintenanceReloadBinding != null && ProfileStore.OwnerEpoch == maintenanceReloadEpoch;

        bool BeginMaintenanceReservation(string carId, MaintenanceReplacementActionProof review, ReplacementCartPlan quote)
        {
            if (PreferenceWriteLease.IsHeld || ResultSettlementPending || race != null && !liveRunClosed)
            {
                notice = PreferenceWriteLease.IsHeld ? PreferenceWriteLease.BusyMessage : "Finish saving the current run first.";
                return false;
            }
            if (MaintenanceReservationNeedsReload)
            {
                notice = "Reload the garage before saving another replacement selection.";
                return false;
            }

            var owner = profile;
            maintenanceReservation ??= new TypedCartHoldCoordinator();
            bool started = maintenanceReservation.TryBegin(owner, (binding, expected) =>
            {
                var prepared = new MaintenanceReservationPublication(owner, carId, review, quote);
                var command = new TypedCartHoldWrite(binding, expected, carId, owner.cash, prepared.EconomyTick,
                    owner.vehicleStock.completedRuns, owner.inventory.market.generation, TypedCartHoldRecords.Capture(prepared.Hold),
                    prepared.StockFacts, prepared.HeldStockOrders, prepared.ReleasedDealer.Select(row => row.Id), prepared.AvailableUsedIds,
                    prepared.ReviewedCar, prepared.SelectedCarId);
                if (cart.Capacity < prepared.CartRows.Length) cart.Capacity = prepared.CartRows.Length;
                maintenancePublication = prepared;
                ProfileStore.CaptureSelectedContext(out _, out _, out maintenanceReloadEpoch);
                return command;
            }, out var problem);

            if (!started && maintenanceReservation.Lease == null)
            {
                maintenancePublication = null;
                notice = problem;
                return false;
            }
            SetMaintenanceReservationState(NativeMaintenanceReservationState.Pending, "Saving cart reservation…");
            return true;
        }

        void UpdateNativeMaintenanceReservation()
        {
            if (maintenanceReservationState == NativeMaintenanceReservationState.Pending)
            {
                maintenanceReservation.Poll();
                var outcome = maintenanceReservation.Outcome;
                if (!maintenanceReservation.IsRunning && outcome != null)
                {
                    switch (outcome.Status)
                    {
                        case TypedCartHoldWriteStatus.Committed:
                            var prepared = maintenancePublication;
                            var committedLease = maintenanceReservation.Lease;
                            if (maintenanceReservation.TryPublish(() => prepared != null && prepared.Matches(this),
                                () => ApplyMaintenanceReservation(prepared), out var publishError))
                                CompleteMaintenanceReservation();
                            else if (TypedCartHoldCoordinator.SameReceipt(outcome.ExpectedOwner, outcome.NextOwner) &&
                                maintenanceReservation.TryDismissNoOp(out _))
                                ReloadAfterStaleMaintenanceReservation(committedLease, outcome.ExpectedOwner, publishError);
                            else SetMaintenanceReservationState(NativeMaintenanceReservationState.Recover, publishError);
                            break;
                        case TypedCartHoldWriteStatus.Unknown:
                            SetMaintenanceReservationState(NativeMaintenanceReservationState.CheckSave,
                                "Cart save status is uncertain. Check the save before trying again.");
                            break;
                        default:
                            var lease = maintenanceReservation.Lease;
                            if (maintenanceReservation.TryDismiss(out var dismissError))
                            {
                                if (outcome.Status == TypedCartHoldWriteStatus.Stale)
                                    ReloadAfterStaleMaintenanceReservation(lease, outcome.ExpectedOwner, outcome.Error);
                                else FailMaintenanceReservation(outcome.Error);
                            }
                            else maintenanceReservationStatus = dismissError;
                            break;
                    }
                }
            }
            nativeMenu?.UpdateMaintenanceReservationDialog();
        }

        void ReloadAfterStaleMaintenanceReservation(ProfileStore.TypedOwnerLease lease, SqliteStateOwnerReceipt expected, string error)
        {
            maintenanceReloadBinding = new TypedSaveSlotBinding(lease.Path, lease.Slot, expected.Generation);
            FailMaintenanceReservation(error);
        }

        void FailMaintenanceReservation(string error)
        {
            maintenancePublication = null;
            SetMaintenanceReservationState(NativeMaintenanceReservationState.Failed,
                error ?? "The cart reservation was not saved.");
        }

        void ApplyMaintenanceReservation(MaintenanceReservationPublication prepared)
        {
            profile.inventory.cart = prepared.Hold;
            if (prepared.ReleasedDealer.Length != 0)
                profile.inventory.dealer.RemoveAll(row => Array.IndexOf(prepared.ReleasedDealer, row) >= 0);
            InstallMaintenanceCart(prepared.CarId, prepared.CartRows);
        }

        void InstallMaintenanceCart(string carId, PartCartLine[] rows)
        {
            cartOwner = carId;
            cart.Clear();
            cart.AddRange(rows);
            InvalidateCartPreview();
        }

        void CompleteMaintenanceReservation()
        {
            maintenancePublication = null;
            maintenanceReloadBinding = null;
            SetMaintenanceReservationState(NativeMaintenanceReservationState.Succeeded,
                "Replacements added to cart. Pay and install at checkout.");
        }

        internal bool ResolveNativeMaintenanceReservation()
        {
            if (maintenanceReservationState == NativeMaintenanceReservationState.CheckSave)
            {
                if (!maintenanceReservation.TryReconcile(out var problem))
                {
                    maintenanceReservationStatus = problem;
                    return false;
                }
                SetMaintenanceReservationState(NativeMaintenanceReservationState.Pending, "Checking the saved cart…");
                return true;
            }
            if (maintenanceReservationState == NativeMaintenanceReservationState.Recover)
            {
                var lease = maintenanceReservation.Lease;
                if (!ProfileStore.TryControlledRecoveryLoad(lease, out var recovered, out var receipt, out var problem))
                {
                    maintenanceReservationStatus = problem;
                    return false;
                }
                var completed = maintenanceReservation.Outcome.NextOwner;
                if (receipt.CommitId == completed.CommitId && !maintenancePublication.MatchesRecoveredHold(recovered))
                {
                    ProfileStore.AbandonControlledRecoveryLoad(lease);
                    maintenanceReservationStatus = "The recovered cart differs from the committed reservation.";
                    return false;
                }
                if (!ProfileStore.TryCompleteControlledRecovery(lease, recovered, receipt, completed.Generation,
                    completed.CommitId, completed.LedgerRevision, out problem))
                {
                    maintenanceReservationStatus = problem;
                    return false;
                }
                UseRecoveredMaintenanceOwner(recovered);
                CompleteMaintenanceReservation();
                return true;
            }
            if (!MaintenanceReservationNeedsReload) return false;

            ProfileStore.CaptureSelectedContext(out string slot, out string path, out long epoch);
            if (epoch != maintenanceReloadEpoch ||
                !maintenanceReloadBinding.Matches(new TypedSaveSlotBinding(path, slot, maintenanceReloadBinding.ResetGeneration)))
            {
                maintenanceReservationStatus = "The selected save changed. Return to the garage.";
                return false;
            }
            var refreshed = ProfileStore.Load(false);
            if (!ProfileStore.TryGetCommandOwner(refreshed, out var binding) || !maintenanceReloadBinding.Matches(binding))
            {
                maintenanceReservationStatus = "The current save could not be verified. Reopen the game to recover it.";
                return false;
            }
            UseRecoveredMaintenanceOwner(refreshed);
            maintenanceReloadBinding = null;
            SetMaintenanceReservationState(NativeMaintenanceReservationState.Idle, "Garage reloaded. Review the replacement selection again.");
            return true;
        }

        void UseRecoveredMaintenanceOwner(PlayerProfile recovered)
        {
            profile = recovered;
            settings = recovered.driving;
            InvalidateCheckoutViews();
            var saved = recovered.inventory.cart;
            InstallMaintenanceCart(saved?.carId, saved?.lines.Select(line => line.Copy()).ToArray() ?? Array.Empty<PartCartLine>());
        }

        void SetMaintenanceReservationState(NativeMaintenanceReservationState state, string status)
        {
            maintenanceReservationState = state;
            notice = maintenanceReservationStatus = status;
        }
    }
}
