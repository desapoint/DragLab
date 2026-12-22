#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    // Exercise the same result transition and market step as the player, on an
    // isolated database. The player does not select schema 8 at this gate.
    internal static class Schema8RaceFinishChecks
    {
        internal static void Verify(string path, Action<bool, string> check)
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var start, out string carId, 20261221u);
            var catalog = start.catalog;
            var first = Resources.LoadAll<CareerEventDefinition>("Data/Events").Single(e => e.stableId == "first-pass");
            // The next finish is the actual third completion. Keep one real used
            // listing reserved so refresh must distinguish it from expiring stock.
            string held = start.inventory.dealer.First(item => item.Id != null).Id;
            CartReservations.Capture(start, carId, new[] { new PartCartLine { action = CartAction.BuyUsed, assetId = held } });
            VehicleListings.AfterRace(start, catalog);
            VehicleListings.AfterRace(start, catalog);
            check(start.vehicleStock.completedRuns == 2 && CartReservations.HoldsUsed(start, held),
                "Two eligible completions leave a reserved used part due to survive refresh");
            string buildId = Application.version;
            SqliteStateStore.WriteSelectedSchema4(path, SqliteStateStore.CaptureSchema4Legacy(start, buildId,
                null, SqliteStateStore.SelectedSchema7Version));
            SqliteStateStore.DrainBackups();
            SqliteStateStore.InstallSelectedSchema8(path, catalog);

            PlayerProfile Read(bool backup = false)
            {
                var state = backup ? SqliteStateStore.ReadSelectedSchema8(path + ".bak", catalog)
                    : SqliteStateStore.ReadSelectedSchema8Primary(path, catalog);
                state.LoadedProfile.catalog = catalog;
                return state.LoadedProfile;
            }
            SqliteStateStore.Snapshot Prepare(PlayerProfile owner)
            {
                string error = MechanicsOwnership.Validate(owner, catalog);
                if (error != null) throw new InvalidDataException(error);
                var snapshot = SqliteStateStore.CaptureSchema4Legacy(owner, buildId, null, SqliteStateStore.SelectedSchema8Version);
                Schema4ColdProjection.VerifyNoSchema8PurchaseState(snapshot.rows);
                return snapshot;
            }
            void Write(SqliteStateStore.Snapshot snapshot, bool dropReply = false)
            {
                Task.Run(() =>
                {
                    SqliteStateStore.WriteSchema4Legacy(path, snapshot);
                    if (dropReply) throw new IOException("Simulated disconnect after durable commit");
                }).GetAwaiter().GetResult();
            }
            void Queue(PlayerProfile owner, RunCheckpoint cp)
            {
                if (!RaceCheckpointStore.TryQueue(path, owner, cp, out string error)) throw new InvalidDataException(error);
                RaceCheckpointStore.Drain();
                if (RaceCheckpointStore.Error != null) throw new IOException(RaceCheckpointStore.Error);
            }
            bool SameResources(PlayerProfile owner, RunCheckpoint expected)
            {
                var car = owner.SelectedCar;
                if (car.instanceId != carId || car.fuel.litres != expected.fuel.litres ||
                    car.fuel.cumulativeUsedLitres != expected.fuel.cumulativeUsedLitres ||
                    car.fuel.flowLitresPerSecond != expected.fuel.flowLitresPerSecond ||
                    TypedFluidStateRecord.FromFluidState("car", carId, car.fluids).AsStateRecord().HashHex() !=
                    TypedFluidStateRecord.FromFluidState("car", carId, expected.fluids).AsStateRecord().HashHex()) return false;
                foreach (var part in expected.components)
                {
                    var stored = owner.parts.Single(p => p.instanceId == part.instanceId);
                    if (stored.ownerId != part.ownerId || stored.definitionId != part.definitionId || stored.slot != part.slot ||
                        TypedPartRecord.CaptureCondition(part.instanceId, part.condition).HashHex() !=
                        TypedPartRecord.CaptureCondition(stored.instanceId, stored.condition).HashHex() ||
                        !TypedPartRecord.CaptureMembers(part).Select(m => m.HashHex())
                            .SequenceEqual(TypedPartRecord.CaptureMembers(stored).Select(m => m.HashHex()))) return false;
                }
                return true;
            }
            // Hash the complete typed owner and seller projections, including
            // shelf aliases, cart holds, used members and prepared-engine slots.
            string[] Facts(PlayerProfile profile) => Schema4CheckoutProfile.Capture(profile)
                .Concat(TypedVehiclePurchaseProjection.Capture(profile)).Select(row => row.HashHex()).ToArray();

            void Run(bool early)
            {
                var owner = Read();
                var car = owner.SelectedCar;
                var build = MechanicsOwnership.Resolve(owner, car, catalog);
                var rival = CareerOpponents.Capture(first, catalog, 0, 20261221);
                var driver = new DriverSettings { launch = LaunchMode.Assisted, shifting = ShiftMode.Sequential,
                    throttleAssist = false, wearMode = WearMode.Full, shutdownBrakeAssist = true };
                var race = RaceSessionFactory.CreateCaptured(build.spec, build.tune, driver, rival, first.distanceM,
                    owner.parts.Where(p => p.ownerId == carId || p.ownerId == car.engineAssemblyId));
                var player = race.player;
                player.SetMassInputs(build.tune.driverMassKg, build.tune.payloadMassKg, build.tune.payloadPositionM,
                    build.tune.payloadHeightM, car.fuel.litres);
                player.state.fuelUsedLitres = car.fuel.cumulativeUsedLitres;
                player.SetFluids(car.fluids);
                player.ApplyRaceTemperatures(driver.raceTemperatures, car.thermalUtcTicks, RuntimeEntropy.UtcNow.Ticks);
                race.RefreshOpponentStrategy();
                string id = early ? "finish-first-win" : "finish-slow-reaction";
                int initialCash = owner.cash, initialRep = owner.reputation, attempts = car.completedRuns;
                int marketRuns = owner.vehicleStock.completedRuns, generation = owner.vehicleStock.generation;
                int expectedGeneration = generation + ((marketRuns + 1) % 3 == 0 ? 1 : 0);
                int tick = 0;
                RunCheckpoint Capture() => RunPersistence.Capture(id, carId, tick, player);
                CareerProgression.Enter(owner, id, carId, first, false, rival.Entry(race));
                MechanicsTransactions.ApplyCheckpoint(owner, Capture());
                owner.revision++;
                Write(Prepare(owner));
                SqliteStateStore.DrainBackups();
                var entered = Read();
                check(entered.cash == initialCash - first.entryFee && !entered.careerRuns.Single(r => r.runId == id).complete &&
                    entered.runCheckpoints.Single(r => r.runId == id).tick == 0, id + " entered with captured terms before driving");

                while (!race.ResultReady && tick < 15000)
                {
                    var s = player.state;
                    bool launch = !s.launched && race.time >= RaceSimulation.GreenAt + (early ? .12 : 6.0);
                    bool shift = s.launched && s.gear < build.spec.gears.Length && s.shiftRemaining <= 0 && s.rpm >= player.ShiftPoint(s.gear);
                    race.Step(new DriverInput { launch = launch, shiftUp = shift,
                        throttle = launch || s.launched && !shift && s.shiftRemaining <= 0 ? 1 : 0 });
                    tick++;
                    if (tick == 1200) Queue(entered, Capture());
                }
                var opponent = race.opponent.state;
                check(player.state.finished && !player.state.disqualified && race.playerWon == early &&
                    (early ? !opponent.finished : opponent.finished &&
                        player.state.elapsed + player.state.reaction > opponent.elapsed + opponent.reaction),
                    FormattableString.Invariant($"{id} real finish / player {player.state.elapsed:F4} + {player.state.reaction:F4}, rival finished {opponent.finished} / {opponent.elapsed:F4} + {opponent.reaction:F4}"));
                var beam = Capture();
                var result = PassRecord.Capture(race);
                int reward = early ? first.cashWin + first.firstWinBonus : first.cashLoss;
                int expectedCash = entered.cash + reward;
                int expectedRep = initialRep + (early ? first.reputationWin : 0);
                var candidate = Read();
                bool market = RunPersistence.StageFinish(candidate, beam, race);
                check(market && candidate.revision == entered.revision + 1 && candidate.cash == expectedCash &&
                    candidate.reputation == expectedRep && candidate.careerRuns.Single(r => r.runId == id).outcome == (early ? "Win" : "Loss"),
                    id + " settles entry terms once on a private owner");
                foreach (var step in VehicleListings.AfterRaceSteps(candidate, catalog))
                {
                    if (step is MarketWorkerWait wait) wait.task.GetAwaiter().GetResult();
                    else if (step is string stage && stage.EndsWith(" wait", StringComparison.Ordinal))
                        System.Threading.Thread.Sleep(1);
                }
                check(candidate.vehicleStock.generation == expectedGeneration && candidate.inventory.market.generation == expectedGeneration &&
                    candidate.inventory.market.seed == entered.inventory.market.seed &&
                    candidate.vehicleStock.listings.Count(v => v.used && v.listingId.StartsWith("used:" + expectedGeneration + ":", StringComparison.Ordinal)) == 7 &&
                    candidate.inventory.dealer.Count(item => item.Id == held) == 1 && CartReservations.HoldsUsed(candidate, held),
                    id + " runs " + (marketRuns + 1) + " / generation " + expectedGeneration + " preserves the exact used hold");
                var expectedFacts = Facts(candidate);
                bool duplicate = false;
                try { RunPersistence.StageFinish(candidate, beam, race); }
                catch (InvalidOperationException) { duplicate = true; }
                check(duplicate && candidate.cash == expectedCash && candidate.SelectedCar.completedRuns == attempts + 1 &&
                    candidate.vehicleStock.completedRuns == marketRuns + 1, id + " duplicate rejected before payout or market advancement");
                check(!RaceCheckpointStore.Merge(path, candidate, false, out _) && SameResources(candidate, beam),
                    id + " an older pending race tick cannot rewind the finish");
                var save = Prepare(candidate);
                var pending = SqliteStateStore.Checkpoints(path).Single();
                if (early)
                {
                    bool failed = false;
                    SqliteStateStore.FailureInjection = stage => { if (stage == "before-commit") throw new IOException("finish rollback"); };
                    try { Write(save); }
                    catch (IOException e) when (e.Message == "finish rollback") { failed = true; }
                    finally { SqliteStateStore.FailureInjection = null; }
                    var rollback = Read();
                    check(failed && rollback.storageCommit == entered.storageCommit && rollback.cash == entered.cash &&
                        rollback.reputation == initialRep && rollback.vehicleStock.completedRuns == marketRuns &&
                        !rollback.careerRuns.Single(r => r.runId == id).complete && SqliteStateStore.Checkpoints(path).Single() == pending,
                        "A failed finish transaction retains unawarded entry, journal and market count");
                    var before = Facts(entered);
                    check(before.SequenceEqual(Facts(rollback)) && before.SequenceEqual(Facts(Read(true))),
                        "Rollback retains all previous seller rows and shelf quantities in both copies");
                    bool regenerate = RunPersistence.StageFinish(rollback, beam, race);
                    if (regenerate) VehicleListings.AfterRace(rollback, catalog);
                    check(regenerate && expectedFacts.SequenceEqual(Facts(rollback)),
                        "Recomputing the failed refresh from the saved seed reproduces every staged typed row");
                    string floor = path + ".reset-generation";
                    string old = File.Exists(floor) ? File.ReadAllText(floor, Encoding.UTF8) : null;
                    bool fenced = false;
                    SqliteStateStore.FailureInjection = stage =>
                    {
                        if (stage == "before-commit") File.WriteAllText(floor, "1", new UTF8Encoding(false));
                    };
                    try { Write(Prepare(candidate)); }
                    catch (NotSupportedException e) when (e.Message.Contains("reset floor")) { fenced = true; }
                    finally
                    {
                        SqliteStateStore.FailureInjection = null;
                        if (old == null) File.Delete(floor); else File.WriteAllText(floor, old, new UTF8Encoding(false));
                    }
                    check(fenced && Read().storageCommit == entered.storageCommit && SqliteStateStore.Checkpoints(path).Single() == pending,
                        "A newer reset rolls back an in-flight result and preserves the earlier journal");
                    save = Prepare(rollback);
                }

                bool lost = false;
                try { Write(save, early); }
                catch (IOException error) when (error.Message == "Simulated disconnect after durable commit") { lost = true; }
                SqliteStateStore.DrainBackups();
                RaceCheckpointStore.Retire(path, false);
                var paid = Read();
                bool MatchesResult(PlayerProfile p)
                {
                    var pass = p.SelectedCar.lastPass;
                    return p.cash == expectedCash && p.reputation == expectedRep && p.careerWins.Count(win => win == first.stableId) == 1 &&
                        p.SelectedCar.completedRuns == attempts + 1 && p.vehicleStock.completedRuns == marketRuns + 1 &&
                        p.vehicleStock.generation == expectedGeneration && p.inventory.market.generation == expectedGeneration &&
                        p.careerRuns.Single(r => r.runId == id).outcome == (early ? "Win" : "Loss") &&
                        p.careerRuns.Single(r => r.runId == id).complete &&
                        pass != null && Math.Abs(pass.reactionSeconds - result.reactionSeconds) < 1e-9 &&
                        Math.Abs(pass.elapsedSeconds - result.elapsedSeconds) < 1e-9 && Math.Abs(pass.trapKmh - result.trapKmh) < 1e-9;
                }
                check(lost == early && entered.cash == initialCash - first.entryFee && paid.storageCommit == entered.storageCommit + 1 &&
                    MatchesResult(paid) && MatchesResult(Read(true)) && SameResources(paid, beam) &&
                    !SqliteStateStore.Checkpoints(path).Any(), id + " primary and backup preserve exactly one result after worker completion");
                check(expectedFacts.SequenceEqual(Facts(paid)) && expectedFacts.SequenceEqual(Facts(Read(true))),
                    id + " durable seller, inventory, engine, cart and stock rows match the staged result in both copies");
                bool stale = false;
                try { Write(save); }
                catch (InvalidOperationException e) when (e.Message.Contains("another writer")) { stale = true; }
                var retry = Read();
                check(stale && MatchesResult(retry) && expectedFacts.SequenceEqual(Facts(retry)), id + " a stale retry cannot pay twice even if publication was lost");

                for (int j = 0; j < 72; j++, tick++)
                {
                    if (race.phase == RacePhase.Finished) race.Shutdown(default);
                    else race.Step(default);
                }
                var shutdown = Capture();
                check(shutdown.tick > beam.tick && !SameResources(paid, shutdown) && player.state.elapsed == result.elapsedSeconds &&
                    player.state.trapSpeed == result.trapKmh, id + " post-beam braking advances resources while pass timing is fixed");
                Queue(paid, shutdown);
                RaceCheckpointStore.Retire(path, false);
                var restart = Read();
                check(RaceCheckpointStore.Merge(path, restart, true, out _) && SameResources(restart, shutdown) &&
                    RunPersistence.RecoverInterrupted(restart) && !RunPersistence.RecoverInterrupted(restart) && MatchesResult(restart),
                    id + " interrupted shutdown recovers later resources without a second reward");
                Write(Prepare(restart));
                SqliteStateStore.DrainBackups();
                var closed = Read();
                var recoveredBackup = Read(true);
                check(closed.runCheckpoints.Single(c => c.runId == id).settled && MatchesResult(closed) &&
                    MatchesResult(recoveredBackup) && SameResources(closed, shutdown) && SameResources(recoveredBackup, shutdown) && !SqliteStateStore.Checkpoints(path).Any(),
                    id + " durable shutdown and backup retain exact wear, fuel, fluids, pass and earnings");
            }
            Run(true);
            Run(false);
        }
    }
}
#endif
