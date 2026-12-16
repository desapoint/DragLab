using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static class InventorySaleCommandAssembly
    {
        internal static IReadOnlyList<CheckoutRowDelta> PrepareRows(InventorySaleTransition transition,
            CheckoutDurableBaseline baseline)
        {
            if (transition == null) throw new ArgumentNullException(nameof(transition));
            if (baseline == null) throw new ArgumentNullException(nameof(baseline));
            var request = baseline.Request;
            if (!request.IsInventorySale || request.CarId != transition.MountedCarId ||
                request.RetiredEngineId != transition.RetiredEngineId || request.StockOrders.Count != 0 ||
                transition.Changes.Identities.Length != 0 || transition.Changes.SupplyDeltas.Length != 0)
                throw new InvalidDataException("Inventory sale must use its exact scoped sale baseline.");

            return CheckoutOwnerDeltas.PrepareSale(transition, baseline)
                .Concat(CheckoutPaidAssetValues.PrepareSaleDeltas(transition, baseline)).ToArray();
        }

        internal static string ExistingIdentity(CartApplyIdentityRef identity)
        {
            if (identity.IsVirtual) throw new InvalidDataException("Inventory sales cannot allocate new physical identities.");
            return identity.ExistingId;
        }

        internal static void RequireSaved(CheckoutDurableBaseline baseline, TypedStateRecord expected)
        {
            var saved = baseline.Find(expected.TableName, expected.RecordKey);
            if (saved == null || !saved.CanonicalBytes().AsSpan().SequenceEqual(expected.CanonicalBytes()))
                throw new InvalidDataException("Quoted inventory sale source differs from the durable " + expected.TableName + " row.");
        }
    }
}
