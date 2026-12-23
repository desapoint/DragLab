#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;

namespace DragLab.Runtime
{
    internal sealed partial class NativeMenuVerification
    {
        void VerifyFirstPublication(PlayerProfile profile)
        {
            string path = Path.Combine(folder, "interrupted-first.v4.sqlite3");
            var fresh = PlayerProfile.NewGame(RuntimeEntropy.UtcNow.Ticks);
            MechanicsOwnership.Ensure(fresh, profile.catalog);
            var snapshot = SqliteStateStore.CaptureSchema4Legacy(fresh, UnityEngine.Application.version, null,
                SqliteStateStore.SelectedSchema8Version);
            bool failed = false;
            SqliteStateStore.FailureInjection = phase =>
            {
                if (phase == "selected-schema8:first-staged") throw new IOException("First launch interrupted");
            };
            try
            {
                System.Threading.Tasks.Task.Run(() => SqliteStateStore.WriteSelectedSchema4(path, snapshot)).GetAwaiter().GetResult();
            }
            catch (IOException error) when (error.Message == "First launch interrupted") { failed = true; }
            finally { SqliteStateStore.FailureInjection = null; }
            Check(failed && !File.Exists(path) && SqliteStateStore.HasSelectedMigrationHandoff(path),
                "Interrupted first save preserves a staged database");
            var reopened = SqliteStateStore.LoadSelectedSchema8(path, profile.catalog, out bool recovered);
            ProfileStore.Flush();
            var copy = SqliteStateStore.ReadSelectedSchema8(path + ".bak", profile.catalog);
            Check(!recovered && reopened.Commit == 1 && copy.Commit == 1 && reopened.Generation == 0 &&
                !SqliteStateStore.HasSelectedMigrationHandoff(path) && fresh.vehicleStock.seed == reopened.LoadedProfile.vehicleStock.seed &&
                fresh.vehicleStock.listings.Select(x => x.listingId).SequenceEqual(copy.LoadedProfile.vehicleStock.listings.Select(x => x.listingId)),
                "Restart publishes the exact first market and recovery copy without a reroll");
        }

        // Four distinct player launches. The runner damages only the disposable
        // primary between launches, after checking both copies and the run path.
        IEnumerator Schema8Lifecycle(string stage)
        {
            string path = ProfileStore.FilePath;
            Check(ProfileStore.Schema8Verification && path == Path.Combine(folder, ExpectedSaveName) &&
                !ProfileStore.ResetRequired, "Isolated schema 8 owner opened / " + ProfileStore.Status);
            Check(ProfileStore.TryGetCommandOwner(game.Profile, out var binding) && binding.CanonicalPath == path,
                "Selected owner has a valid command binding");
            ProfileStore.Flush();
            void VerifyCopies()
            {
                ProfileStore.Flush();
                var owner = game.Profile;
                foreach (string file in new[] { path, path + ".bak" })
                {
                    var durable = SqliteStateStore.ReadSelectedAuthority(file, owner.catalog);
                    using var db = new SqliteNative(file, true, create: false);
                    Check(db.Scalar("PRAGMA user_version") == "8" && db.Scalar("PRAGMA integrity_check") == "ok" &&
                        db.Query("PRAGMA foreign_key_check").Count == 0 && durable.Commit == owner.storageCommit &&
                        durable.LoadedProfile.revision == owner.revision && durable.LoadedProfile.cash == owner.cash &&
                        durable.LoadedProfile.selectedOwnedVehicleId == owner.selectedOwnedVehicleId &&
                        durable.LoadedProfile.SelectedCar?.engineAssemblyId == owner.SelectedCar?.engineAssemblyId &&
                        durable.LoadedProfile.economyReceipts.Select(x => x.id).SequenceEqual(owner.economyReceipts.Select(x => x.id)),
                        "Authenticated owner, economy, mount and revision agree in " + Path.GetFileName(file));
                }
            }
            VerifyCopies();
            if (stage == "reopen" || stage == "stale")
            {
                Check(ProfileStore.Status.Contains("Recovered previous save") == (stage == "stale"),
                    "Only the deliberately stale primary needed post-reset recovery");
                Check(binding.ResetGeneration == 1 && game.Profile.firstPurchasePending && game.Profile.cars.Count == 0 &&
                    game.Profile.parts.Count == 0 && game.Profile.engines.Count == 0 && game.Profile.economyReceipts.Count == 0,
                    "New process opens the committed reset without resurrecting hardware or rewards");
                yield break;
            }
            const string offerId = "s10c-package-used";
            const string engineId = offerId + "/assembly";
            if (stage == "restore")
            {
                var owner = game.Profile;
                Check(binding.ResetGeneration == 0 && ProfileStore.Status.Contains("Recovered previous save") &&
                    owner.SelectedCar.engineAssemblyId == engineId && owner.economyReceipts.Count(x => x.target == engineId) == 1 &&
                    owner.inventory.market.engines.All(x => x.id != offerId), "Cold restart recovered the acquired engine from backup");
                var settings = File.ReadAllBytes(DrivingPreferences.FilePath);
                game.OpenAudioSettings();
                int failures = 0;
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "after-reset-intent" && Interlocked.Increment(ref failures) == 1)
                        throw new IOException("Injected reset failure");
                };
                try
                {
                    Check(!game.CommitGameReset(game.BeginNativeReset()) && failures == 1 && ReferenceEquals(owner, game.Profile) &&
                        File.ReadAllText(path + ".reset-intent", System.Text.Encoding.UTF8) == "1|" + owner.storageCommit &&
                        !File.Exists(path + ".reset-generation"),
                        "Interrupted reset retained its intent without publishing a new owner or committed floor");
                }
                finally { SqliteStateStore.FailureInjection = null; }
                var reopened = SqliteStateStore.LoadSelectedSchema8(path, owner.catalog, out var recovered);
                Check(!recovered && reopened.Generation == 0 && reopened.Commit == owner.storageCommit &&
                    reopened.LoadedProfile.SelectedCar.engineAssemblyId == engineId && !File.Exists(path + ".reset-intent"),
                    "Reopening the authenticated original reconciles its abandoned reset intent");
                VerifyCopies();
                Check(game.CommitGameReset(game.BeginNativeReset()), "Real progression reset succeeded / " + game.NativeNotice);
                Check(ProfileStore.TryGetCommandOwner(game.Profile, out var fresh) && fresh.ResetGeneration == 1 &&
                    !fresh.Matches(binding) && File.ReadAllText(path + ".reset-generation", System.Text.Encoding.UTF8) == "1" &&
                    !File.Exists(path + ".reset-intent") && game.Profile.cars.Count == 0 && game.Profile.firstPurchasePending &&
                    File.ReadAllBytes(DrivingPreferences.FilePath).SequenceEqual(settings),
                    "Reset invalidated the old binding, preserved preferences and durably advanced the generation");
                VerifyCopies();
                yield break;
            }
            if (stage != "purchase") throw new ArgumentException("Unknown schema 8 lifecycle stage.");
            var profile = game.Profile;
            Check(profile.firstPurchasePending && binding.ResetGeneration == 0 && profile.storageCommit == 1,
                "First process started with a new schema 8 save");
            VerifyFirstPublication(profile);
            var starter = profile.vehicleStock.listings.First(x => x.firstStarter);
            var quote = PaidEconomy.Quote(profile, profile.catalog, game.Costs, game.PricingPolicy,
                new PaymentRequest { kind = PaymentKind.Car, offer = starter }, RuntimeEntropy.UtcNow.Ticks);
            Check(game.BuyNativeCar(quote), "Existing starter confirmation persisted / " + game.NativeNotice);
            game.ShowParts(PartCategory.Pistons);
            Check(game.CommitEngineAction(game.Profile.revision, p =>
            {
                // Guarantee one fitting stock engine independently of the random starter draw.
                uint seed = 98765;
                p.cash = 100000;
                p.reputation = 1000;
                p.inventory.market.engines.Add(PartsMarket.CreateEngineOffer(p, p.SelectedCar.vehicleId, true, offerId, ref seed));
            }), "Prepared the disposable used-engine listing / " + game.NativeNotice);
            var before = game.Profile;
            int price = PartsMarket.EnginePrice(before.inventory.market.engines.Single(o => o.id == offerId));
            var review = EnginePurchaseReview.Capture(before, offerId, price);
            Check(game.CommitEngineAction(before.revision, p => review.Apply(game.Profile, p, RuntimeEntropy.UtcNow.Ticks)) &&
                game.Profile.cash == before.cash - price && game.Profile.economyReceipts.Last().target == engineId,
                "Native purchase charged once for the acquired assembly / " + game.NativeNotice);
            VerifyCopies();
            var car = game.Profile.SelectedCar;
            string previous = car.engineAssemblyId;
            var swap = PreparedEngineSwap.Capture(game.Profile, engineId, car.instanceId);
            var first = game.IssueNativeCheckoutQuote(swap);
            int rolledBack = 0, lost = 0;
            try
            {
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "checkout:before-commit" && Interlocked.Increment(ref rolledBack) == 1)
                        throw new IOException("Injected rollback");
                };
                Check(game.BeginNativeCartCheckout(first), "Admitted the prepared engine swap");
                yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.Failed, 45, "rollback");
                Check(rolledBack == 1 && NativeCheckoutReceiptCount(first.Terms.QuoteId) == 0 &&
                    game.Profile.SelectedCar.engineAssemblyId == previous, "Worker rollback retained the old mount without a receipt");
                VerifyCopies();
                var retry = game.IssueNativeCheckoutQuote(PreparedEngineSwap.Capture(game.Profile, engineId, car.instanceId));
                SqliteStateStore.FailureInjection = phase =>
                {
                    if (phase == "checkout:after-commit" && Interlocked.Increment(ref lost) == 1)
                        throw new IOException("Injected lost acknowledgement");
                };
                Check(game.BeginNativeCartCheckout(retry), "Admitted a freshly reviewed swap");
                yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.CheckSave, 45, "lost reply");
                SqliteStateStore.FailureInjection = null;
                Check(lost == 1 && NativeCheckoutReceiptCount(retry.Terms.QuoteId) == 1 &&
                    game.Profile.SelectedCar.engineAssemblyId == previous && game.PendingSaveBlocksMutation &&
                    !game.CommitGameReset(game.BeginNativeReset()), "Pending swap fences reset and retains the unpublished owner");
                // Force the controlled reload path after the durable write.
                game.Profile.cash++;
                Check(game.ResolveNativeCartCheckout(), "Checking the saved result started");
                yield return WaitCheckout(() => game.NativeCheckoutState == NativeCartCheckoutState.Recover, 45, "conflicting owner");
                Check(game.ResolveNativeCartCheckout() && game.NativeCheckoutState == NativeCartCheckoutState.Succeeded &&
                    game.Profile.SelectedCar.engineAssemblyId == engineId && game.Profile.cash == before.cash - price &&
                    game.Profile.engines.Any(e => e.instanceId == previous && string.IsNullOrEmpty(e.parentVehicleId)) &&
                    NativeCheckoutReceiptCount(retry.Terms.QuoteId) == 1 && !game.ResolveNativeCartCheckout(),
                    "Controlled recovery publishes one swap, restores cash and retains the outgoing engine");
                VerifyCopies();
            }
            finally { SqliteStateStore.FailureInjection = null; }
        }
    }
}
#endif
