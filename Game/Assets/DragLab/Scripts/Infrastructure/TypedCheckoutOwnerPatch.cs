using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Prepared changes to the currently selected profile for one committed checkout.</summary>
    internal sealed class TypedCheckoutOwnerPatch
    {
        const int ReceiptLimit = 256;

        sealed class StockEdit
        {
            readonly int order;
            readonly NewPartStock live;
            readonly int units;
            readonly int initialUnits;
            readonly int deliveryPercent;
            readonly bool discovered;
            readonly string[] definitions;
            readonly int remaining;

            internal StockEdit(CheckoutRowDelta delta, PartsStockState market, CheckoutDurableBaseline baseline)
            {
                var before = TypedMarketRecords.RestoreStock(delta.Before, out int generation, out long index);
                var after = TypedMarketRecords.RestoreStock(delta.After, out int nextGeneration, out long nextOrder);
                if (generation != market.generation || generation != nextGeneration || index != nextOrder ||
                    index >= market.parts.Count || before.initialUnits != after.initialUnits ||
                    before.deliveryPercent != after.deliveryPercent || before.discovered != after.discovered ||
                    after.units > before.units)
                    throw new InvalidDataException("Checkout stock patch does not match the active shelf.");
                order = checked((int)index);
                live = market.parts[order];
                units = before.units;
                initialUnits = before.initialUnits;
                deliveryPercent = before.deliveryPercent;
                discovered = before.discovered;
                remaining = after.units;
                definitions = baseline.Rows.Where(row => row.TableName == TypedMarketRecords.AliasTable &&
                    row.ReadInt64("market_generation") == generation && row.ReadInt64("stock_order") == order)
                    .OrderBy(row => row.ReadInt64("alias_order")).Select(row => row.ReadText("definition_id")).ToArray();
                if (definitions.Length == 0 || !Matches(market))
                    throw new InvalidDataException("The live shelf differs from the checkout stock witness.");
            }

            internal bool Matches(PartsStockState market)
            {
                if (order >= market.parts.Count || live == null || !ReferenceEquals(market.parts[order], live) ||
                    live.units != units || live.initialUnits != initialUnits || live.deliveryPercent != deliveryPercent ||
                    live.discovered != discovered || live.definitions == null || live.definitions.Count != definitions.Length)
                    return false;
                for (int index = 0; index < definitions.Length; index++)
                    if (live.definitions[index] != definitions[index]) return false;
                return true;
            }

            internal void Apply() => live.units = remaining;
        }

        readonly PlayerProfile owner;
        readonly InventoryState inventory;
        readonly PartsStockState market;
        readonly int generation;
        readonly int marketVersion;
        readonly int marketSeed;
        readonly int guaranteeAtRefresh;
        readonly int completedRuns;
        readonly string selectedCarId;
        readonly string selectedVehicleId;
        readonly CartReservationState liveHold;
        readonly CartReservationState expectedHold;
        readonly CartRowsSnapshot expectedHoldRows;
        readonly bool releaseHold;
        readonly StockEdit[] stock;
        readonly SqliteEconomyState economy;
        readonly List<EconomyReceipt> receipts;
        readonly EconomyReceipt[] existingReceipts;
        readonly EconomyReceipt nextReceipt;
        readonly CheckoutPhysicalOwnerPatch physical;
        readonly CheckoutTopologyOwnerPatch topology;
        internal readonly TypedCheckoutWriteCommand Command;

        internal TypedCheckoutOwnerPatch(PlayerProfile owner, ScopedCartPayment payment, CheckoutDurableBaseline baseline,
            TypedCheckoutWriteCommand command)
        {
            this.owner = owner;
            Command = command;
            inventory = owner.inventory ?? throw new InvalidDataException("Checkout inventory is missing.");
            market = inventory.market ?? throw new InvalidDataException("Checkout market is missing.");
            if (market.parts == null || owner.vehicleStock == null)
                throw new InvalidDataException("Checkout market shelf or vehicle epoch is missing.");
            var epoch = baseline.Find(TypedMarketRecords.EpochTable, "1") ??
                throw new InvalidDataException("The authenticated checkout market epoch is missing.");
            generation = checked((int)epoch.ReadInt64("market_generation"));
            marketVersion = checked((int)epoch.ReadInt64("market_version"));
            marketSeed = checked((int)epoch.ReadInt64("market_seed"));
            guaranteeAtRefresh = checked((int)epoch.ReadInt64("guarantee_at_refresh"));
            completedRuns = checked((int)epoch.ReadInt64("completed_runs"));
            selectedCarId = owner.selectedOwnedVehicleId;
            selectedVehicleId = owner.selectedVehicleId;
            liveHold = inventory.cart;
            expectedHold = payment.CopyHoldBefore();
            expectedHoldRows = expectedHold == null ? null : CartRowsSnapshot.Capture(expectedHold.lines);
            releaseHold = payment.ReleasesHold;
            stock = command.Rows.Where(delta => delta.Key.TableName == TypedMarketRecords.StockTable)
                .Select(delta => new StockEdit(delta, market, baseline)).ToArray();
            economy = SqliteEconomyState.FromStateRecord(command.ExpectedEconomy);
            receipts = owner.economyReceipts ?? throw new InvalidDataException("Checkout receipt history is missing.");
            existingReceipts = receipts.ToArray();
            nextReceipt = command.CreateEconomyReceipt(CheckoutReceiptIntentCodec.Decode(
                TypedCheckoutReceiptRecords.Body(command.Intent.IntentRecord))).Restore();
            if (existingReceipts.Length != command.ReceiptCount || existingReceipts.Any(receipt =>
                    receipt == null || receipt.id == nextReceipt.id) ||
                (existingReceipts.Length == 0 ? null : existingReceipts[0].id) != command.OldestReceiptId)
                throw new InvalidDataException("The live receipt history differs from the checkout baseline.");
            int needed = Math.Min(ReceiptLimit, existingReceipts.Length + 1);
            if (receipts.Capacity < needed) receipts.Capacity = needed;
            physical = CheckoutPhysicalOwnerPatch.Prepare(owner, baseline, command);
            topology = CheckoutTopologyOwnerPatch.Prepare(owner, baseline, command);
            if (!Matches()) throw new InvalidDataException("The live owner changed during checkout preparation.");
        }

        internal bool Matches()
        {
            if (owner.storageCommit != Command.Result.CommitBefore || owner.revision != Command.Result.LedgerBefore ||
                owner.cash != economy.Cash || owner.lastEconomyUtcTicks != economy.LastEconomyUtcTicks ||
                owner.selectedOwnedVehicleId != selectedCarId || owner.selectedVehicleId != selectedVehicleId ||
                owner.vehicleStock == null || owner.vehicleStock.completedRuns != completedRuns ||
                owner.vehicleStock.generation != generation || owner.vehicleStock.seed != marketSeed || owner.runCheckpoints == null ||
                owner.runCheckpoints.Any(run => run == null || !run.settled) ||
                !ReferenceEquals(owner.inventory, inventory) || inventory.usingCartReservation ||
                !ReferenceEquals(inventory.market, market) || market.parts == null || market.generation != generation ||
                market.seed != marketSeed || market.version != marketVersion || market.guaranteeAtRefresh != guaranteeAtRefresh ||
                !ReferenceEquals(owner.economyReceipts, receipts) || receipts.Count != existingReceipts.Length ||
                !ReferenceEquals(inventory.cart, liveHold) || !HoldMatches())
                return false;
            for (int i = 0; i < existingReceipts.Length; i++)
                if (!ReferenceEquals(receipts[i], existingReceipts[i]) || receipts[i].id == nextReceipt.id) return false;
            if (receipts.Count > 0 && receipts[0].id != Command.OldestReceiptId) return false;
            foreach (var edit in stock)
                if (!edit.Matches(market)) return false;
            return physical.Matches(owner) && topology.Matches(owner);
        }

        bool HoldMatches()
        {
            if (expectedHold == null || liveHold == null) return expectedHold == null && liveHold == null;
            if (liveHold.version != expectedHold.version || liveHold.carId != expectedHold.carId ||
                liveHold.createdRun != expectedHold.createdRun || liveHold.expiresRun != expectedHold.expiresRun ||
                liveHold.generation != expectedHold.generation || !expectedHoldRows.MatchesRows(liveHold.lines) ||
                liveHold.supply == null || liveHold.supply.Count != expectedHold.supply.Count)
                return false;
            for (int i = 0; i < liveHold.supply.Count; i++)
            {
                var current = liveHold.supply[i];
                var expected = expectedHold.supply[i];
                if (current == null || expected == null ||
                    (current.definitionId, current.units, current.generation) != (expected.definitionId, expected.units, expected.generation))
                    return false;
            }
            return true;
        }

        internal void Apply()
        {
            physical.Apply();
            topology.Apply();
            foreach (var edit in stock) edit.Apply();
            if (releaseHold) inventory.cart = null;
            if (receipts.Count == ReceiptLimit) receipts.RemoveAt(0);
            receipts.Add(nextReceipt);
            owner.cash = Command.Result.CashAfter;
            owner.lastEconomyUtcTicks = Command.Intent.AcceptedTick;
            owner.revision = Command.Result.LedgerAfter;
            owner.storageCommit = Command.Result.CommitAfter;
        }
    }
}
