using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal static TypedCheckoutWriteOutcome CommitOilChange(TypedOilChangeWrite command, long executionTicks)
            => RunServicePurchase(command, executionTicks, write: true);

        internal static TypedCheckoutWriteOutcome ReconcileOilChange(TypedOilChangeWrite command)
            => RunServicePurchase(command, 0, write: false);

        static CheckoutRowDelta[] PrepareOilChangeRows(SqliteNative db, TypedOilChangeWrite command, bool after)
        {
            var purchase = command.Filter;
            if (!after) VerifyPurchasedMemberIdentity(db, purchase.NewMemberId, SelectedSchema8Version);
            int shelf = ResolveRebuildShelfPosition(db, purchase.MarketGeneration, purchase.DefinitionId, command.FilterCandidates);
            if (shelf != purchase.ShelfOrdinal)
                throw new InvalidDataException("Filter shelf differs from the reviewed supply.");

            // Installing the replacement appends it to the car's dense slot list. Check the
            // entire binding order of this car so no other slot can be lost or silently moved.
            int slots = command.Rows.Count(delta =>
                (after ? delta.After : delta.Before)?.TableName == TypedOwnerPlacementRecords.BindingTable);
            string count = slots.ToString(CultureInfo.InvariantCulture);
            if (db.Scalar("SELECT COUNT(*) FROM owner_slot_bindings WHERE owner_id=?", command.Car.CarId) != count ||
                db.Scalar("SELECT COUNT(*) FROM installed_slots WHERE owner_id=?", command.Car.CarId) != count)
                throw new InvalidDataException("The reviewed car's bindings changed.");

            long tail = long.Parse(db.Scalar("SELECT COALESCE(MAX(owned_order),-1) FROM part_hardware"), CultureInfo.InvariantCulture);
            var rows = command.Rows.Select(delta =>
            {
                if (delta.Key.TableName != TypedPartRecord.HardwareTable) return delta;
                if (delta.Before == null)
                {
                    long position = after ? tail : checked(tail + 1);
                    return new CheckoutRowDelta(null, MemberWithOrderField(delta.After, TypedStateField.Int64("owned_order", position)));
                }
                var saved = Schema4CheckoutTables.ReadScopedTextKey(db, TypedPartRecord.HardwareTable, delta.Key.RecordKey);
                if (saved == null || saved.Fields().Single(field => field.Name == "owned_order").Kind != TypedStateValueKind.Int64)
                    throw new InvalidDataException("The reviewed oil system is no longer owned.");
                return new CheckoutRowDelta(MemberWithDurableOrder(delta.Before, saved), MemberWithDurableOrder(delta.After, saved));
            }).ToArray();
            if (after)
            {
                foreach (var row in rows)
                    VerifyCheckoutRow(db, row.Key, Schema4CheckoutTables.ReadScopedRow(db, row.Key),
                        Schema4CheckoutTables.TracksIntegrity(row.Key.TableName), row.After);
                VerifySingleUnitStockAfter(db, purchase);
            }
            else
            {
                rows = WithSingleUnitStock(db, purchase, rows);
                VerifyCheckoutRows(db, rows);
            }
            VerifyCheckoutProjections(db, rows);
            return rows;
        }
    }
}
