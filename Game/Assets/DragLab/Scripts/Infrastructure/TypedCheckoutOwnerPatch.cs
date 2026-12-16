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

        internal sealed class StockValues
        {
            internal readonly int Generation, Order, Units, InitialUnits, DeliveryPercent, Remaining;
            internal readonly bool Discovered;
            internal readonly string[] Definitions;

            internal StockValues(CheckoutRowDelta delta, CheckoutDurableBaseline baseline)
            {
                var before = TypedMarketRecords.RestoreStock(delta.Before, out int generation, out long index);
                var after = TypedMarketRecords.RestoreStock(delta.After, out int nextGeneration, out long nextOrder);
                if (generation != nextGeneration || index != nextOrder || before.initialUnits != after.initialUnits ||
                    before.deliveryPercent != after.deliveryPercent || before.discovered != after.discovered ||
                    after.units > before.units)
                    throw new InvalidDataException("Checkout stock patch does not match the active shelf.");
                Generation = generation;
                Order = checked((int)index);
                Units = before.units;
                InitialUnits = before.initialUnits;
                DeliveryPercent = before.deliveryPercent;
                Discovered = before.discovered;
                Remaining = after.units;
                Definitions = baseline.Rows.Where(row => row.TableName == TypedMarketRecords.AliasTable &&
                    row.ReadInt64("market_generation") == generation && row.ReadInt64("stock_order") == Order)
                    .OrderBy(row => row.ReadInt64("alias_order")).Select(row => row.ReadText("definition_id")).ToArray();
                if (Definitions.Length == 0)
                    throw new InvalidDataException("Checkout stock has no authenticated aliases.");
            }
        }

        sealed class StockEdit
        {
            readonly StockValues values;
            readonly NewPartStock live;

            internal StockEdit(StockValues values, PartsStockState market)
            {
                this.values = values;
                if (values.Generation != market.generation || values.Order < 0 || values.Order >= market.parts.Count)
                    throw new InvalidDataException("Checkout stock patch does not match the active shelf.");
                live = market.parts[values.Order];
                if (!Matches(market))
                    throw new InvalidDataException("The live shelf differs from the checkout stock witness.");
            }

            internal bool Matches(PartsStockState market)
            {
                if (values.Order >= market.parts.Count || live == null || !ReferenceEquals(market.parts[values.Order], live) ||
                    live.units != values.Units || live.initialUnits != values.InitialUnits || live.deliveryPercent != values.DeliveryPercent ||
                    live.discovered != values.Discovered || live.definitions == null || live.definitions.Count != values.Definitions.Length)
                    return false;
                for (int index = 0; index < values.Definitions.Length; index++)
                    if (live.definitions[index] != values.Definitions[index]) return false;
                return true;
            }

            internal void Apply() => live.units = values.Remaining;
        }

        /// <summary>Detached publication values. Restored objects transfer to the owner through the worker mailbox.</summary>
        internal sealed class PreparedValues
        {
            internal readonly CheckoutDurableBaseline Baseline;
            internal readonly TypedCheckoutWriteCommand Command;
            internal readonly int Generation, MarketVersion, MarketSeed, GuaranteeAtRefresh, CompletedRuns;
            internal readonly CartReservationState HoldBefore;
            internal readonly CartRowsSnapshot HoldRows;
            internal readonly bool ReleasesHold;
            internal readonly StockValues[] Stock;
            internal readonly SqliteEconomyState Economy;
            internal readonly EconomyReceipt NextReceipt;
            internal readonly CheckoutPhysicalOwnerPatch.PreparedValues Physical;
            internal readonly CheckoutTopologyOwnerPatch.PreparedValues Topology;

            internal PreparedValues(ScopedCartPayment payment, CheckoutDurableBaseline baseline, TypedCheckoutWriteCommand command)
            {
                Baseline = baseline;
                Command = command;
                var epoch = baseline.Find(TypedMarketRecords.EpochTable, "1") ??
                    throw new InvalidDataException("The authenticated checkout market epoch is missing.");
                Generation = checked((int)epoch.ReadInt64("market_generation"));
                MarketVersion = checked((int)epoch.ReadInt64("market_version"));
                MarketSeed = checked((int)epoch.ReadInt64("market_seed"));
                GuaranteeAtRefresh = checked((int)epoch.ReadInt64("guarantee_at_refresh"));
                CompletedRuns = checked((int)epoch.ReadInt64("completed_runs"));
                HoldBefore = payment.CopyHoldBefore();
                HoldRows = HoldBefore == null ? null : CartRowsSnapshot.Capture(HoldBefore.lines);
                ReleasesHold = payment.ReleasesHold;
                Stock = command.Rows.Where(delta => delta.Key.TableName == TypedMarketRecords.StockTable)
                    .Select(delta => new StockValues(delta, baseline)).ToArray();
                Economy = SqliteEconomyState.FromStateRecord(command.ExpectedEconomy);
                if (command.HasPayment)
                    NextReceipt = command.CreateEconomyReceipt(CheckoutReceiptIntentCodec.Decode(
                        TypedCheckoutReceiptRecords.Body(command.Intent.IntentRecord))).Restore();
                Physical = CheckoutPhysicalOwnerPatch.PrepareValues(baseline, command);
                Topology = CheckoutTopologyOwnerPatch.PrepareValues(baseline, command);
            }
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

        internal TypedCheckoutOwnerPatch(PlayerProfile owner, PreparedValues prepared)
        {
            this.owner = owner;
            Command = prepared.Command;
            inventory = owner.inventory ?? throw new InvalidDataException("Checkout inventory is missing.");
            market = inventory.market ?? throw new InvalidDataException("Checkout market is missing.");
            if (market.parts == null || owner.vehicleStock == null)
                throw new InvalidDataException("Checkout market shelf or vehicle epoch is missing.");
            generation = prepared.Generation;
            marketVersion = prepared.MarketVersion;
            marketSeed = prepared.MarketSeed;
            guaranteeAtRefresh = prepared.GuaranteeAtRefresh;
            completedRuns = prepared.CompletedRuns;
            selectedCarId = owner.selectedOwnedVehicleId;
            selectedVehicleId = owner.selectedVehicleId;
            liveHold = inventory.cart;
            expectedHold = prepared.HoldBefore;
            expectedHoldRows = prepared.HoldRows;
            releaseHold = prepared.ReleasesHold;
            stock = prepared.Stock.Select(values => new StockEdit(values, market)).ToArray();
            economy = prepared.Economy;
            receipts = owner.economyReceipts ?? throw new InvalidDataException("Checkout receipt history is missing.");
            existingReceipts = receipts.ToArray();
            nextReceipt = prepared.NextReceipt;
            if (existingReceipts.Length != Command.ReceiptCount || existingReceipts.Any(receipt =>
                    receipt == null || receipt.id == nextReceipt?.id) ||
                (existingReceipts.Length == 0 ? null : existingReceipts[0].id) != Command.OldestReceiptId)
                throw new InvalidDataException("The live receipt history differs from the checkout baseline.");
            int needed = Math.Min(ReceiptLimit, existingReceipts.Length + (nextReceipt == null ? 0 : 1));
            if (receipts.Capacity < needed) receipts.Capacity = needed;
            physical = CheckoutPhysicalOwnerPatch.Prepare(owner, prepared.Physical);
            topology = CheckoutTopologyOwnerPatch.Prepare(owner, prepared.Topology);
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
                if (!ReferenceEquals(receipts[i], existingReceipts[i]) || receipts[i].id == nextReceipt?.id) return false;
            if (receipts.Count > 0 && receipts[0].id != Command.OldestReceiptId) return false;
            foreach (var edit in stock)
                if (!edit.Matches(market)) return false;
            return GarageCoresMatch() && physical.Matches(owner) && topology.Matches(owner);
        }

        bool GarageCoresMatch()
        {
            foreach (var expected in Command.GarageCores)
            {
                TypedStateRecord live;
                if (expected.TableName == TypedGarageRecords.CarTable)
                {
                    var car = owner.cars?.Find(value => value?.instanceId == expected.RecordKey);
                    if (car == null) return false;
                    live = TypedGarageRecords.CaptureCar(car, expected.ReadInt64("car_order"));
                }
                else
                {
                    var engine = owner.engines?.Find(value => value?.instanceId == expected.RecordKey);
                    if (engine == null) return false;
                    live = TypedGarageRecords.CaptureEngine(engine, expected.ReadInt64("engine_order"));
                }
                if (!live.CanonicalBytes().AsSpan().SequenceEqual(expected.CanonicalBytes())) return false;
            }
            return true;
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
            if (nextReceipt != null)
            {
                if (receipts.Count == ReceiptLimit) receipts.RemoveAt(0);
                receipts.Add(nextReceipt);
                owner.cash = Command.Result.CashAfter;
                owner.lastEconomyUtcTicks = Command.Intent.AcceptedTick;
            }
            owner.revision = Command.Result.LedgerAfter;
            owner.storageCommit = Command.Result.CommitAfter;
        }
    }
}
