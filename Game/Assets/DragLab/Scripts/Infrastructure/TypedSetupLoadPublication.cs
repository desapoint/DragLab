using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Worker-built sparse values for publishing one committed setup load.</summary>
    internal static class TypedSetupLoadPublication
    {
        internal sealed class PreparedValues
        {
            internal readonly TypedSetupLoadCommand Command;
            internal readonly CheckoutPhysicalOwnerPatch.PreparedValues Physical;
            internal readonly CheckoutTopologyOwnerPatch.PreparedValues Topology;
            internal readonly int Generation, MarketVersion, MarketSeed, GuaranteeAtRefresh;
            internal readonly int[] StockOrders, BeforeUnits, AfterUnits, InitialUnits, DeliveryPercent;
            internal readonly bool[] Discovered;
            internal readonly string[][] Definitions;
            internal readonly int CashBefore, CashAfter;
            internal readonly long EconomyClock;

            internal PreparedValues(TypedSetupLoadCommand command, CheckoutDurableBaseline baseline)
            {
                Command = command ?? throw new ArgumentNullException(nameof(command));
                if (baseline == null) throw new ArgumentNullException(nameof(baseline));
                Physical = CheckoutPhysicalOwnerPatch.PrepareValues(baseline, command.Rows);
                Topology = CheckoutTopologyOwnerPatch.PrepareValues(baseline, command.Rows);
                var epoch = baseline.Find(TypedMarketRecords.EpochTable, "1") ??
                    throw new InvalidDataException("The setup load market epoch is missing.");
                Generation = checked((int)epoch.ReadInt64("market_generation"));
                MarketVersion = checked((int)epoch.ReadInt64("market_version"));
                MarketSeed = checked((int)epoch.ReadInt64("market_seed"));
                GuaranteeAtRefresh = checked((int)epoch.ReadInt64("guarantee_at_refresh"));
                var stocks = command.Rows.Where(row => row.Key.TableName == TypedMarketRecords.StockTable).ToArray();
                StockOrders = new int[stocks.Length]; BeforeUnits = new int[stocks.Length]; AfterUnits = new int[stocks.Length];
                InitialUnits = new int[stocks.Length]; DeliveryPercent = new int[stocks.Length]; Discovered = new bool[stocks.Length];
                Definitions = new string[stocks.Length][];
                for (int i = 0; i < stocks.Length; i++)
                {
                    var before = TypedMarketRecords.RestoreStock(stocks[i].Before, out int generation, out long order);
                    var after = TypedMarketRecords.RestoreStock(stocks[i].After, out int nextGeneration, out long nextOrder);
                    if (generation != Generation || nextGeneration != generation || order != nextOrder ||
                        before.initialUnits != after.initialUnits || before.deliveryPercent != after.deliveryPercent ||
                        before.discovered != after.discovered || after.units > before.units)
                        throw new InvalidDataException("The setup load stock delta is invalid.");
                    StockOrders[i] = checked((int)order); BeforeUnits[i] = before.units; AfterUnits[i] = after.units;
                    InitialUnits[i] = before.initialUnits; DeliveryPercent[i] = before.deliveryPercent; Discovered[i] = before.discovered;
                    Definitions[i] = baseline.Rows.Where(row => row.TableName == TypedMarketRecords.AliasTable &&
                        row.ReadInt64("market_generation") == generation && row.ReadInt64("stock_order") == order)
                        .OrderBy(row => row.ReadInt64("alias_order")).Select(row => row.ReadText("definition_id")).ToArray();
                    if (Definitions[i].Length == 0) throw new InvalidDataException("Setup load stock aliases are missing.");
                }
                var economy = SqliteEconomyState.FromStateRecord(command.EconomyBefore);
                var nextEconomy = SqliteEconomyState.FromStateRecord(command.EconomyAfter);
                CashBefore = economy.Cash; CashAfter = nextEconomy.Cash; EconomyClock = economy.LastEconomyUtcTicks;
            }
        }

        internal sealed class LivePatch
        {
            readonly PlayerProfile owner;
            readonly TypedSetupLoadCommand command;
            readonly CheckoutPhysicalOwnerPatch physical;
            readonly CheckoutTopologyOwnerPatch topology;
            readonly InventoryState inventory;
            readonly PartsStockState market;
            readonly NewPartStock[] stock;
            readonly string[] selected;
            readonly long revision, commit;
            readonly int cash, marketVersion, marketSeed, generation, guarantee;
            readonly long clock;
            bool applied;

            internal LivePatch(PlayerProfile owner, PreparedValues values)
            {
                this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
                if (values == null) throw new ArgumentNullException(nameof(values));
                command = values.Command;
                inventory = owner.inventory ?? throw new InvalidDataException("Setup load inventory is missing.");
                market = inventory.market ?? throw new InvalidDataException("Setup load market is missing.");
                if (market.parts == null || owner.vehicleStock == null || owner.economyReceipts == null)
                    throw new InvalidDataException("Setup load owner state is incomplete.");
                selected = new[] { owner.selectedOwnedVehicleId, owner.selectedVehicleId };
                revision = owner.revision; commit = owner.storageCommit; cash = owner.cash; clock = owner.lastEconomyUtcTicks;
                generation = market.generation; marketVersion = market.version; marketSeed = market.seed; guarantee = market.guaranteeAtRefresh;
                if (revision != command.ExpectedOwner.LedgerRevision || commit != command.ExpectedOwner.CommitId ||
                    cash != values.CashBefore || clock != values.EconomyClock || owner.vehicleStock.generation != values.Generation ||
                    generation != values.Generation || market.version != values.MarketVersion || market.seed != values.MarketSeed ||
                    market.guaranteeAtRefresh != values.GuaranteeAtRefresh)
                    throw new InvalidDataException("The live owner no longer matches the setup load before-image.");
                stock = new NewPartStock[values.StockOrders.Length];
                for (int i = 0; i < stock.Length; i++)
                {
                    int order = values.StockOrders[i];
                    if (order < 0 || order >= market.parts.Count) throw new InvalidDataException("Setup load shelf position is invalid.");
                    stock[i] = market.parts[order];
                    if (stock[i] == null || stock[i].units != values.BeforeUnits[i] || stock[i].definitions == null ||
                        stock[i].initialUnits != values.InitialUnits[i] || stock[i].deliveryPercent != values.DeliveryPercent[i] ||
                        stock[i].discovered != values.Discovered[i] ||
                        !stock[i].definitions.SequenceEqual(values.Definitions[i], StringComparer.Ordinal))
                        throw new InvalidDataException("The live setup load shelf differs from its typed before-image.");
                }
                physical = CheckoutPhysicalOwnerPatch.Prepare(owner, values.Physical);
                topology = CheckoutTopologyOwnerPatch.Prepare(owner, values.Topology);
                if (!Matches(values)) throw new InvalidDataException("The live owner changed during setup load publication preparation.");
            }

            internal bool Matches(PreparedValues values)
            {
                if (applied || owner.revision != revision ||
                    owner.storageCommit != commit || owner.cash != cash || owner.lastEconomyUtcTicks != clock ||
                    owner.revision != command.ExpectedOwner.LedgerRevision || owner.storageCommit != command.ExpectedOwner.CommitId ||
                    owner.selectedOwnedVehicleId != selected[0] || owner.selectedVehicleId != selected[1] ||
                    !ReferenceEquals(owner.inventory, inventory) || !ReferenceEquals(inventory.market, market) ||
                    market.version != marketVersion || market.seed != marketSeed || market.generation != generation ||
                    market.guaranteeAtRefresh != guarantee) return false;
                for (int i = 0; i < stock.Length; i++)
                    if (values.StockOrders[i] >= market.parts.Count || !ReferenceEquals(market.parts[values.StockOrders[i]], stock[i]) ||
                        stock[i].units != values.BeforeUnits[i] || stock[i].initialUnits != values.InitialUnits[i] ||
                        stock[i].deliveryPercent != values.DeliveryPercent[i] || stock[i].discovered != values.Discovered[i] ||
                        stock[i].definitions == null ||
                        !stock[i].definitions.SequenceEqual(values.Definitions[i], StringComparer.Ordinal)) return false;
                return physical.Matches(owner) && topology.Matches(owner);
            }

            internal void Apply(PreparedValues values)
            {
                if (!Matches(values)) throw new InvalidOperationException("The setup load before-image changed before publication.");
                physical.Apply(); topology.Apply();
                for (int i = 0; i < stock.Length; i++) stock[i].units = values.AfterUnits[i];
                owner.cash = values.CashAfter;
                applied = true;
            }
        }

        internal static PreparedValues PrepareValues(TypedSetupLoadCommand command, CheckoutDurableBaseline baseline)
            => new PreparedValues(command, baseline);

        internal static LivePatch PrepareLive(PlayerProfile owner, PreparedValues values)
            => new LivePatch(owner, values);
    }
}
