using System;

namespace DragLab.Domain.Mechanics
{
    // Bounded, operation-local replay of the planned cart and any explicit
    // multi-position detail request.
    internal static class BrowserCartReplay
    {
        const int PreviewCash = int.MaxValue / 2;

        internal static void Apply(PlayerProfile owner, CartApplyWorkingSet state,
            string carId, CartQueryInput input, bool useProjectedPositions = false)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (input.HasCaptureError)
                throw new CartQueryCapturedValidationException(input.CaptureErrorTypeName,
                    input.CaptureErrorMessage, input.CaptureErrorParameterName);

            state.ResetPreviewCash(PreviewCash);
            bool exactReservation = !state.BrowserReservationWasCleared &&
                CartReservations.SameCart(owner, carId, input);
            state.SetUsingCartReservation(exactReservation && CartReservations.Active(owner));
            try
            {
                OrderedCartApplyTransition.ApplyRows(state, carId, input.ToOwnedLines(), true, null, useProjectedPositions);
            }
            finally
            {
                state.SetUsingCartReservation(false);
            }
            if (exactReservation) state.ClearCartReservationForBrowser();
        }
    }
}
