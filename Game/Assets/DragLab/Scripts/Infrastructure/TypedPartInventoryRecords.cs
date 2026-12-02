using System;
using System.IO;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    /// <summary>Exact wrapper and dealer-listing rows for schema 4 physical inventory.</summary>
    internal static class TypedPartInventoryRecords
    {
        internal const string LooseTable = "loose_part_units";
        internal const string DealerTable = "parts_dealer_listings";

        static readonly string[] LooseColumns =
        {
            "member_id", "owned_order", "definition_id", "storage_id", "unit_price", "tire_unit"
        };
        static readonly string[] DealerColumns =
        {
            "listing_id", "listing_order", "paid_price", "part_id", "member_id"
        };

        internal static TypedStateRecord CaptureLoose(LooseEngineElement unit, long? ownedOrder)
        {
            if (unit == null) throw new ArgumentNullException(nameof(unit));
            if (ownedOrder < 0 || unit.unitPrice < 0 || !LoosePairMatches(unit.definitionId, unit.element, unit.tireUnit))
                throw new ArgumentException("Invalid loose-unit identity, order, price, tire flag or definition.", nameof(unit));

            return new TypedStateRecord(LooseTable, unit.element.id, new[]
            {
                TypedStateField.Text("member_id", unit.element.id),
                SqlitePhysicalPartRow.OptionalInteger("owned_order", ownedOrder),
                TypedStateField.Text("definition_id", unit.definitionId),
                SqlitePhysicalPartRow.TextField("storage_id", unit.storageId),
                TypedStateField.Int64("unit_price", unit.unitPrice),
                SqlitePhysicalPartRow.BoolField("tire_unit", unit.tireUnit)
            });
        }

        internal static LooseEngineElement RestoreLoose(TypedStateRecord wrapper, TypedStateRecord member, out long? ownedOrder)
        {
            var row = new SqlitePhysicalPartRow(wrapper, LooseTable, LooseColumns);
            string id = row.Text(0);
            ownedOrder = row.OptionalLong(1);
            string definitionId = row.Text(2);
            string storageId = row.Text(3, true);
            int price = row.Int(4);
            bool tireUnit = row.Flag(5);
            EngineElement element = TypedPartMemberRecord.Restore(member, out string parentId, out long? memberOrder);
            if (price < 0 || ownedOrder < 0 || id != element.id || parentId != null || memberOrder.HasValue
                || !LoosePairMatches(definitionId, element, tireUnit))
                throw Corrupt("Invalid loose-unit wrapper/member pairing.");
            return new LooseEngineElement
            {
                definitionId = definitionId,
                storageId = storageId,
                unitPrice = price,
                tireUnit = tireUnit,
                element = element
            };
        }

        internal static TypedStateRecord CaptureDealer(DealerStock stock, long listingOrder)
        {
            if (stock == null) throw new ArgumentNullException(nameof(stock));
            bool hasPart = stock.HasPart;
            bool hasUnit = stock.HasUnit;
            if (hasPart == hasUnit || stock.isUnit != hasUnit)
                throw new ArgumentException("Dealer listing must contain one identity matching its discriminator.", nameof(stock));
            if (listingOrder < 0) throw new ArgumentOutOfRangeException(nameof(listingOrder));
            if (stock.paidPrice < 0) throw new ArgumentOutOfRangeException(nameof(stock), "Dealer paid price cannot be negative.");

            string id;
            if (hasPart)
            {
                PartInstance part = stock.part;
                if (!IsDealerPart(part))
                    throw new ArgumentException("Dealer part must be a defined inventory part.", nameof(stock));
                id = part.instanceId;
            }
            else
            {
                if (stock.unit.unitPrice < 0 || !LoosePairMatches(stock.unit.definitionId, stock.unit.element, stock.unit.tireUnit))
                    throw new ArgumentException("Invalid dealer loose-unit wrapper.", nameof(stock));
                id = stock.unit.element.id;
            }

            return new TypedStateRecord(DealerTable, id, new[]
            {
                TypedStateField.Text("listing_id", id),
                TypedStateField.Int64("listing_order", listingOrder),
                TypedStateField.Int64("paid_price", stock.paidPrice),
                hasPart ? TypedStateField.Text("part_id", id) : TypedStateField.Null("part_id"),
                hasUnit ? TypedStateField.Text("member_id", id) : TypedStateField.Null("member_id")
            });
        }

        internal static DealerStock RestoreDealer(TypedStateRecord listing, PartInstance part, long? partOwnedOrder,
            LooseEngineElement unit, long? unitOwnedOrder, out long listingOrder)
        {
            var row = new SqlitePhysicalPartRow(listing, DealerTable, DealerColumns);
            string id = row.Text(0);
            long order = row.Long(1);
            int price = row.Int(2);
            string partId = row.Text(3, true);
            string memberId = row.Text(4, true);
            bool isUnit = memberId != null;
            if (string.IsNullOrWhiteSpace(id) || order < 0 || price < 0
                || (partId == null) != isUnit || id != (isUnit ? memberId : partId))
                throw Corrupt("Invalid dealer listing identity, order, price or merchandise key.");
            if (partOwnedOrder.HasValue || unitOwnedOrder.HasValue)
                throw Corrupt("Dealer merchandise cannot belong to owned inventory.");

            if (isUnit)
            {
                if (unit == null || part != null || unit.element?.id != id || unit.unitPrice < 0
                    || !LoosePairMatches(unit.definitionId, unit.element, unit.tireUnit))
                    throw Corrupt("Dealer unit listing requires its matching detached unit only.");
            }
            else
            {
                if (part == null || unit != null || part.instanceId != id || !IsDealerPart(part))
                    throw Corrupt("Dealer part listing requires its matching detached inventory part only.");
            }

            listingOrder = order;
            return new DealerStock { isUnit = isUnit, part = part, unit = unit, paidPrice = price };
        }

        static bool IsDealerPart(PartInstance part)
            => part.location == PartLocation.Inventory && string.IsNullOrEmpty(part.ownerId) && string.IsNullOrEmpty(part.slot)
                && !string.IsNullOrEmpty(part.instanceId) && !string.IsNullOrEmpty(part.definitionId);

        static bool LoosePairMatches(string definitionId, EngineElement element, bool tireUnit)
            => element != null && !string.IsNullOrEmpty(element.id) && !string.IsNullOrEmpty(definitionId)
                && tireUnit == (element is TireCondition)
                && (string.IsNullOrEmpty(element.definitionId) || string.Equals(definitionId, element.definitionId, StringComparison.Ordinal));

        static InvalidDataException Corrupt(string message) => new InvalidDataException(message);
    }
}
