using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    /// <summary>Scaled native replay for a persisted schema-4 mixed-stock/express checkout cart.</summary>
    internal sealed partial class NativeMenuVerification
    {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
        int scaledCheckoutConfirmFrame, scaledCheckoutPendingFrame, scaledCheckoutAckFrame;

        void ObserveScaledCheckoutState()
        {
            if (scaledCheckoutConfirmFrame == 0 || scaledCheckoutAckFrame != 0) return;
            var state = game.NativeCheckoutState;
            if (state == NativeCartCheckoutState.Pending && scaledCheckoutPendingFrame == 0)
                scaledCheckoutPendingFrame = Time.frameCount;
            if (state == NativeCartCheckoutState.Succeeded)
                scaledCheckoutAckFrame = Time.frameCount;
        }

        bool ScaledCheckoutPartsReady() => game.ScreenName == "Parts" && !shell.CartPageOpen &&
            shell.PartBrowser != null && shell.PartBrowserPreparationState == "Ready" &&
            shell.PartBrowserActionsEnabled && shell.PartBrowserWindowGeometryCurrentForChecks;

        sealed class ScaledCheckoutPhase
        {
            internal string Name;
            internal int FirstFrame;
        }

        ScaledCheckoutPhase BeginScaledCheckoutPhase(string suffix)
        {
            var phase = new ScaledCheckoutPhase
            {
                Name = "scaled-checkout/" + suffix,
                FirstFrame = Time.frameCount
            };
            FramePacingProbe.OverridePhase = phase.Name;
            report.AppendLine("SCALED_PHASE_BEGIN phase=" + phase.Name + " firstFrame=" +
                phase.FirstFrame.ToString(CultureInfo.InvariantCulture));
            return phase;
        }

        IEnumerator FinishScaledCheckoutPhase(ScaledCheckoutPhase phase, Func<bool> ready, string assertion)
        {
            float deadline = Time.realtimeSinceStartup + 60f;
            while (!ready() && Time.realtimeSinceStartup < deadline) yield return null;
            Check(ready(), assertion);
            int readyFrame = Time.frameCount;
            for (int frame = 0; frame < 7; frame++) yield return null;
            int tailFrame = Time.frameCount;
            report.AppendLine("SCALED_PHASE phase=" + phase.Name +
                " firstFrame=" + phase.FirstFrame.ToString(CultureInfo.InvariantCulture) +
                " readyFrame=" + readyFrame.ToString(CultureInfo.InvariantCulture) +
                " tailFrame=" + tailFrame.ToString(CultureInfo.InvariantCulture) + " status=PASS");
        }

        IEnumerator TypedCheckoutScaledChecks(WindowsKeyboardProbe input, string workload)
        {
            if (!TryScaledWorkload(workload, out int expectedCars, out int expectedSpares))
                throw new ArgumentException("Scaled checkout workload must be Ncars-Xspares for the nine schema-4 fixtures.", nameof(workload));
            if (!game.UsesTypedNativeCheckout)
                throw new InvalidOperationException("Scaled checkout replay requires the selected schema-4 save slot.");

            var profile = game.Profile;
            Check(profile?.cars != null && profile.parts != null && profile.inventory?.market != null,
                "Scaled checkout fixture has typed ownership and market roots.");
            Check(profile.cars.Count == expectedCars && profile.parts.Count(part => part.location == PartLocation.Inventory) == expectedSpares,
                "Loaded schema-4 fixture matches workload " + workload);
            var reserved = profile.inventory.cart?.lines;
            Check(reserved?.Count > 0 && CartReservations.Matches(profile, profile.SelectedCar.instanceId, reserved),
                "Loaded fixture contains its persisted, active, payable checkout cart.");
            Check(shell.Visible && game.ScreenName == "Garage" && !shell.CartPageOpen,
                "Scaled checkout replay begins on native Garage with the cart closed.");

            // These exact durable owner values and the cart quote are captured before any measured interval.
            var ownerBefore = NativeCheckoutDurableOwner();
            int cashBefore = profile.cash;
            long revisionBefore = profile.revision;
            long commitBefore = profile.storageCommit;
            int cartLineCount = reserved.Count;
            report.AppendLine("SCALED_CHECKOUT_REPLAY_BEGIN workload=" + workload +
                " initialFrame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture) +
                " cars=" + expectedCars.ToString(CultureInfo.InvariantCulture) +
                " spares=" + expectedSpares.ToString(CultureInfo.InvariantCulture) +
                " cartLines=" + cartLineCount.ToString(CultureInfo.InvariantCulture) +
                " cash=" + cashBefore.ToString(CultureInfo.InvariantCulture));
            Check(ownerBefore[0] == cashBefore.ToString(CultureInfo.InvariantCulture) &&
                ownerBefore[1] == revisionBefore.ToString(CultureInfo.InvariantCulture) &&
                ownerBefore[2] == commitBefore.ToString(CultureInfo.InvariantCulture),
                "Seeded schema-4 owner is an exact durable cash/revision/commit match before replay.");
            report.AppendLine("SCALED_CHECKOUT_PREFLIGHT status=PASS schema=4 workload=" + workload +
                " savePath=" + ProfileStore.FilePath +
                " cartActive=true cartLines=" + cartLineCount.ToString(CultureInfo.InvariantCulture) +
                " cash=" + cashBefore.ToString(CultureInfo.InvariantCulture) +
                " revision=" + revisionBefore.ToString(CultureInfo.InvariantCulture) +
                " commit=" + commitBefore.ToString(CultureInfo.InvariantCulture) +
                " resetGeneration=" + ownerBefore[3]);

            var nav = BeginScaledCheckoutPhase("parts-navigation");
            yield return Click(input, "navBuild");
            yield return WaitParts();
            yield return FinishScaledCheckoutPhase(nav, ScaledCheckoutPartsReady,
                "Native mouse navigation opens a ready Parts browser at scaled workload " + workload);

            var cartOpen = BeginScaledCheckoutPhase("cart-open");
            yield return Click(input, "partsCart");
            yield return FinishScaledCheckoutPhase(cartOpen, () => shell.CartPageOpen &&
                shell.Root.Q<Button>("cartCheckout") != null &&
                shell.Root.Q<Button>("cartCheckout").enabledInHierarchy && game.CartCount > 0,
                "Native Parts cart control opens the persisted payable cart.");
            Check(CartReservations.Matches(profile, profile.SelectedCar.instanceId, game.CartLines),
                "The normal Parts entry restored the exact saved cart rows.");

            var quoteReview = BeginScaledCheckoutPhase("quote-review");
            yield return Click(input, "cartCheckout");
            var quote = NativeDisplayedCheckoutQuote();
            Check(quote != null && shell.ModalOpen && shell.Root.Q("dialogConfirm") != null,
                "Native cart checkout issues a typed quote and opens the review dialog.");
            if (quote == null) throw new InvalidOperationException("S07 scaled checkout review did not retain its typed quote.");
            Check(quote.Terms.NetTotal > 0 && quote.DeliveryFee > 0,
                "Reviewed mixed-stock/express quote contains a positive payable total and delivery fee.");
            int expectedSpend = quote.Terms.NetTotal;
            string operationId = quote.Terms.QuoteId;
            yield return FinishScaledCheckoutPhase(quoteReview, () => shell.ModalOpen &&
                NativeDisplayedCheckoutQuote() == quote && shell.Root.Q("dialogConfirm") != null,
                "Typed quote review is visible and stable for confirmation.");

            var commit = BeginScaledCheckoutPhase("confirm-pending-ack");
            yield return Click(input, "dialogConfirm", () => scaledCheckoutConfirmFrame = Time.frameCount);
            yield return WaitCheckout(() => scaledCheckoutAckFrame != 0, 45,
                "scaled checkout reaches its successful acknowledgement");
            Check(scaledCheckoutPendingFrame > scaledCheckoutConfirmFrame && scaledCheckoutAckFrame > scaledCheckoutPendingFrame,
                "Observed the real native pending checkout state between mouse release and acknowledgement.");
            report.AppendLine("SCALED_CHECKOUT_CONFIRM workload=" + workload +
                " frame=" + scaledCheckoutConfirmFrame.ToString(CultureInfo.InvariantCulture));
            report.AppendLine("SCALED_CHECKOUT_PENDING workload=" + workload +
                " observed=true frame=" + scaledCheckoutPendingFrame.ToString(CultureInfo.InvariantCulture) + " state=Pending");
            report.AppendLine("SCALED_CHECKOUT_ACK workload=" + workload +
                " frame=" + scaledCheckoutAckFrame.ToString(CultureInfo.InvariantCulture) +
                " state=" + game.NativeCheckoutState + " cartCount=" + game.CartCount.ToString(CultureInfo.InvariantCulture));
            yield return FinishScaledCheckoutPhase(commit, () => game.NativeCheckoutState == NativeCartCheckoutState.Succeeded &&
                !game.NativeCheckoutBlocksMutation && game.CartCount == 0 && !shell.ModalOpen,
                "Checkout pending state resolves to one acknowledged success and releases its cart hold.");

            var inventory = BeginScaledCheckoutPhase("post-success-inventory");
            yield return Click(input, "cartInventory");
            yield return WaitParts();
            yield return FinishScaledCheckoutPhase(inventory, () => game.PartsPage == "Inventory" && ScaledCheckoutPartsReady(),
                "Acknowledged checkout permits subsequent native Inventory navigation.");

            // Let the frame probe close the interaction tail before synchronous
            // postconditions begin. These samples have their own explicit phase.
            FramePacingProbe.OverridePhase = "scaled-checkout-proof";
            report.AppendLine("SCALED_CHECKOUT_PROOF_BEGIN workload=" + workload +
                " phase=scaled-checkout-proof frame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture));
            yield return null;
            yield return null;

            // Exact SQLite proof intentionally follows every measured phase.
            var durableAfter = NativeCheckoutDurableOwner();
            var receipt = NativeCheckoutReceipt(operationId);
            Check(game.Profile.cash == cashBefore - expectedSpend && durableAfter[0] ==
                (cashBefore - expectedSpend).ToString(CultureInfo.InvariantCulture),
                "Scaled checkout debits the owner exactly once by the reviewed quote total.");
            Check(profile.revision == revisionBefore + 1 && profile.storageCommit == commitBefore + 1 &&
                durableAfter[1] == profile.revision.ToString(CultureInfo.InvariantCulture) &&
                durableAfter[2] == profile.storageCommit.ToString(CultureInfo.InvariantCulture) &&
                durableAfter[3] == ownerBefore[3],
                "Scaled checkout publishes one matching durable revision and commit in the same reset generation.");
            Check(NativeCheckoutReceiptCount(operationId) == 1 && receipt.CashBefore == cashBefore &&
                receipt.CashAfter == cashBefore - expectedSpend && receipt.HoldDisposition == CheckoutReceiptHoldDisposition.Released,
                "Exact SQLite receipt proves one payment, exact spend and released checkout hold.");
            using (var db = new SqliteNative(ProfileStore.FilePath, true))
                Check(db.Scalar("SELECT COUNT(*) FROM parts_cart_hold") == "0",
                    "Checkout removed the matching hold from the current database.");
            Check(receipt.Lines.Sum(line => line.ExpressUnits) > 0 && receipt.Lines.Sum(line => line.LocalUnits + line.HeldUnits) > 0,
                "Durable receipt proves mixed stocked and express fulfillment.");
            report.AppendLine("SCALED_CHECKOUT_DURABLE workload=" + workload +
                " operation=" + operationId + " spend=" + expectedSpend.ToString(CultureInfo.InvariantCulture) +
                " receiptCount=1 hold=Released revision=" + durableAfter[1] + " commit=" + durableAfter[2]);
            yield return null;
            yield return null;
            report.AppendLine("SCALED_CHECKOUT_REPLAY_COMPLETE workload=" + workload +
                " phaseCount=5 terminal=SUCCESS frame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture));
            report.AppendLine("SCALED_CHECKOUT_REPLAY_END workload=" + workload +
                " status=PASS phaseCount=5 receiptCount=1 hold=Released");

            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--draglab-s07-checkout-warm") >= 0)
                yield return WarmCheckoutScaledChecks(input, workload, reserved, operationId, expectedSpend,
                    cashBefore, ownerBefore[3]);
        }

        IEnumerator WarmCheckoutScaledChecks(WindowsKeyboardProbe input, string workload,
            System.Collections.Generic.IReadOnlyList<PartCartLine> originalLines, string originalOperation,
            int originalSpend, int originalCashBefore, string originalResetGeneration)
        {
            var fitting = originalLines?.SingleOrDefault(line => line != null &&
                line.action == CartAction.NewSet && line.quantity == 2);
            Check(fitting != null, "Cold checkout fixture retains the original fitting new part at quantity two.");
            if (fitting == null) throw new InvalidOperationException("Warm checkout requires the original quantity-two fitting new part.");

            // The preceding cold proof has completed and the native screen is Inventory.
            // Restock this disposable fixture to the original one-local/one-express shape,
            // then use the same production cart mutators and persist the reservation here.
            FramePacingProbe.OverridePhase = "warm-checkout-setup";
            Check(game.UsesTypedNativeCheckout && game.Profile.inventory?.market?.parts != null &&
                game.CartCount == 0 && game.NativeCheckoutState == NativeCartCheckoutState.Succeeded,
                "Warm checkout setup starts after a successful cold checkout with an empty native cart.");
            var stock = game.Profile.inventory.market.parts.SingleOrDefault(row =>
                row != null && row.definitions != null && row.definitions.Contains(fitting.definitionId));
            Check(stock != null, "Original fitting part retains its market stock identity for warm setup.");
            if (stock == null) throw new InvalidOperationException("Warm checkout part has no matching stock group.");
            stock.units = 1;
            game.ClearNativeCart();
            Check(game.StageNativePurchase(fitting.definitionId, null, 2, false),
                "Warm setup stages the original purchase through the native cart mutator.");
            CartReservations.Capture(game.Profile, game.Profile.SelectedCar.instanceId, game.CartLines);
            Check(game.CartLines.Count == 1 && game.CartLines[0].definitionId == fitting.definitionId &&
                game.CartLines[0].quantity == 2 && CartReservations.Matches(game.Profile,
                    game.Profile.SelectedCar.instanceId, game.CartLines) &&
                game.Profile.inventory.cart.supply.Sum(entry => entry.units) == 1,
                "Warm setup holds one stocked unit for the original quantity-two purchase.");
            Check(ProfileStore.TrySave(game.Profile), "Warm setup persists its isolated basket and one available stock unit.");
            Check(game.Profile.cash == originalCashBefore - originalSpend,
                "Warm setup leaves the post-cold owner cash unchanged.");
            report.AppendLine("WARM_CHECKOUT_SETUP status=PASS phase=warm-checkout-setup part=" + fitting.definitionId +
                " quantity=2 localAvailable=1 expressRequired=1 cash=" + game.Profile.cash.ToString(CultureInfo.InvariantCulture));
            yield return null;

            var ownerBefore = NativeCheckoutDurableOwner();
            int cashBefore = game.Profile.cash;
            long revisionBefore = game.Profile.revision;
            long commitBefore = game.Profile.storageCommit;
            int lineCount = game.CartLines.Count;
            report.AppendLine("WARM_CHECKOUT_REPLAY_BEGIN workload=" + workload +
                " initialFrame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture) +
                " part=" + fitting.definitionId + " quantity=2 cartLines=" + lineCount.ToString(CultureInfo.InvariantCulture));
            Check(ownerBefore[3] == originalResetGeneration && ownerBefore[0] == cashBefore.ToString(CultureInfo.InvariantCulture),
                "Warm preflight preserves the original reset generation and post-cold cash.");
            report.AppendLine("WARM_CHECKOUT_PREFLIGHT status=PASS schema=4 workload=" + workload +
                " savePath=" + ProfileStore.FilePath + " cartActive=true cartLines=" + lineCount.ToString(CultureInfo.InvariantCulture) +
                " part=" + fitting.definitionId + " quantity=2 cash=" + cashBefore.ToString(CultureInfo.InvariantCulture) +
                " revision=" + revisionBefore.ToString(CultureInfo.InvariantCulture) +
                " commit=" + commitBefore.ToString(CultureInfo.InvariantCulture) + " resetGeneration=" + ownerBefore[3]);

            var cartOpen = BeginWarmCheckoutPhase("cart-open");
            yield return Click(input, "partsCart");
            yield return FinishScaledCheckoutPhase(cartOpen, () => shell.CartPageOpen &&
                shell.Root.Q<Button>("cartCheckout") != null && shell.Root.Q<Button>("cartCheckout").enabledInHierarchy &&
                game.CartCount == 2, "Native mouse cart control opens the persisted warm basket.");

            var quoteReview = BeginWarmCheckoutPhase("quote-review");
            yield return Click(input, "cartCheckout");
            var quote = NativeDisplayedCheckoutQuote();
            Check(quote != null && shell.ModalOpen && shell.Root.Q("dialogConfirm") != null,
                "Warm native checkout issues a typed quote and opens review.");
            if (quote == null) throw new InvalidOperationException("Warm checkout review did not retain its typed quote.");
            var quotedLine = quote.Terms.Rows.GetRow(0);
            Check(quote.Terms.NetTotal > 0 && quote.DeliveryFee > 0 && quote.Terms.Rows.Count == 1 &&
                quotedLine.Action == CartAction.NewSet && quotedLine.DefinitionId == fitting.definitionId && quotedLine.Quantity == 2,
                "Warm quote retains the same fitting part at quantity two.");
            int warmSpend = quote.Terms.NetTotal;
            Check(warmSpend == originalSpend, "Warm and cold quotes charge the same amount for the matched purchase.");
            string warmOperation = quote.Terms.QuoteId;
            Check(!string.IsNullOrEmpty(warmOperation) && warmOperation != originalOperation,
                "Warm checkout uses a distinct operation identity from the cold receipt.");
            yield return FinishScaledCheckoutPhase(quoteReview, () => shell.ModalOpen &&
                NativeDisplayedCheckoutQuote() == quote && shell.Root.Q("dialogConfirm") != null,
                "Warm typed quote review remains visible and stable.");

            var commit = BeginWarmCheckoutPhase("confirm-pending-ack");
            scaledCheckoutConfirmFrame = scaledCheckoutPendingFrame = scaledCheckoutAckFrame = 0;
            yield return Click(input, "dialogConfirm", () => scaledCheckoutConfirmFrame = Time.frameCount);
            yield return WaitCheckout(() => scaledCheckoutAckFrame != 0, 45,
                "warm checkout reaches its successful acknowledgement");
            Check(scaledCheckoutPendingFrame > scaledCheckoutConfirmFrame && scaledCheckoutAckFrame > scaledCheckoutPendingFrame,
                "Warm checkout observes Pending between mouse confirmation and acknowledgement.");
            report.AppendLine("WARM_CHECKOUT_CONFIRM workload=" + workload + " operation=" + warmOperation +
                " frame=" + scaledCheckoutConfirmFrame.ToString(CultureInfo.InvariantCulture));
            report.AppendLine("WARM_CHECKOUT_PENDING workload=" + workload + " operation=" + warmOperation +
                " observed=true frame=" + scaledCheckoutPendingFrame.ToString(CultureInfo.InvariantCulture) + " state=Pending");
            report.AppendLine("WARM_CHECKOUT_ACK workload=" + workload + " operation=" + warmOperation +
                " frame=" + scaledCheckoutAckFrame.ToString(CultureInfo.InvariantCulture) +
                " state=" + game.NativeCheckoutState + " cartCount=" + game.CartCount.ToString(CultureInfo.InvariantCulture));
            yield return FinishScaledCheckoutPhase(commit, () => game.NativeCheckoutState == NativeCartCheckoutState.Succeeded &&
                !game.NativeCheckoutBlocksMutation && game.CartCount == 0 && !shell.ModalOpen,
                "Warm checkout resolves to one success and releases its cart hold.");

            var inventory = BeginWarmCheckoutPhase("post-success-inventory");
            yield return Click(input, "cartInventory");
            yield return WaitParts();
            yield return FinishScaledCheckoutPhase(inventory, () => game.PartsPage == "Inventory" && ScaledCheckoutPartsReady(),
                "Warm acknowledgement permits native Inventory navigation.");

            FramePacingProbe.OverridePhase = "warm-checkout-proof";
            report.AppendLine("WARM_CHECKOUT_PROOF_BEGIN workload=" + workload +
                " phase=warm-checkout-proof frame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture));
            yield return null;
            yield return null;

            var durableAfter = NativeCheckoutDurableOwner();
            var originalReceipt = NativeCheckoutReceipt(originalOperation);
            var warmReceipt = NativeCheckoutReceipt(warmOperation);
            int totalSpend = originalSpend + warmSpend;
            Check(game.Profile.cash == originalCashBefore - totalSpend && durableAfter[0] ==
                (originalCashBefore - totalSpend).ToString(CultureInfo.InvariantCulture),
                "Cold and warm checkouts debit their exact reviewed totals once each.");
            Check(game.Profile.revision == revisionBefore + 1 && game.Profile.storageCommit == commitBefore + 1 &&
                durableAfter[1] == game.Profile.revision.ToString(CultureInfo.InvariantCulture) &&
                durableAfter[2] == game.Profile.storageCommit.ToString(CultureInfo.InvariantCulture) && durableAfter[3] == originalResetGeneration,
                "Warm checkout publishes one matching durable revision/commit without resetting the fixture.");
            Check(NativeCheckoutReceiptCount(originalOperation) == 1 && NativeCheckoutReceiptCount(warmOperation) == 1 &&
                originalReceipt.CashAfter == originalCashBefore - originalSpend &&
                warmReceipt.CashBefore == originalCashBefore - originalSpend && warmReceipt.CashAfter == originalCashBefore - totalSpend &&
                originalReceipt.HoldDisposition == CheckoutReceiptHoldDisposition.Released &&
                warmReceipt.HoldDisposition == CheckoutReceiptHoldDisposition.Released,
                "Both unique receipts prove exact sequential debits and released holds.");
            using (var db = new SqliteNative(ProfileStore.FilePath, true))
                Check(db.Scalar("SELECT COUNT(*) FROM parts_cart_hold") == "0",
                    "Warm checkout removed all current database cart holds.");
            Check(warmReceipt.Lines.Sum(line => line.LocalUnits + line.HeldUnits) == 1 &&
                warmReceipt.Lines.Sum(line => line.ExpressUnits) == 1,
                "Durable warm receipt proves one stocked and one express unit.");
            report.AppendLine("WARM_CHECKOUT_DURABLE workload=" + workload + " operation=" + warmOperation +
                " spend=" + warmSpend.ToString(CultureInfo.InvariantCulture) +
                " originalOperation=" + originalOperation + " originalSpend=" + originalSpend.ToString(CultureInfo.InvariantCulture) +
                " receiptCount=1 hold=Released revision=" + durableAfter[1] + " commit=" + durableAfter[2]);
            yield return null;
            yield return null;
            report.AppendLine("WARM_CHECKOUT_REPLAY_COMPLETE workload=" + workload +
                " phaseCount=4 terminal=SUCCESS frame=" + Time.frameCount.ToString(CultureInfo.InvariantCulture));
        }

        ScaledCheckoutPhase BeginWarmCheckoutPhase(string suffix)
        {
            var phase = new ScaledCheckoutPhase { Name = "warm-checkout/" + suffix, FirstFrame = Time.frameCount };
            FramePacingProbe.OverridePhase = phase.Name;
            report.AppendLine("SCALED_PHASE_BEGIN phase=" + phase.Name +
                " firstFrame=" + phase.FirstFrame.ToString(CultureInfo.InvariantCulture));
            return phase;
        }
#endif
    }
}
