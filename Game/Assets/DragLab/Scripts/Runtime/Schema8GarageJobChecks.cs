#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using DragLab.Data;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class Schema8GarageJobChecks
    {
        public static void RunStandalone() =>
            Schema8IsolatedChecks.Run("jobs", "GARAGE_JOBS", "jobs.sqlite3", Verify);

        public static void RunOwnerChecks() =>
            Schema8IsolatedChecks.Run("reservations", "RESERVATION_HANDOFF", "owner.sqlite3",
                (path, check) => ReservedBuildOwnerHandoffChecks.Run(check, Path.GetDirectoryName(path)));

        static bool SameJobs(PlayerProfile actual, PlayerProfile source)
        {
            var jobs = actual.business.jobs;
            if (jobs.Count != source.business.jobs.Count || GarageBusiness.Validate(actual) != null) return false;
            for (int i = 0; i < jobs.Count; i++)
            {
                var a = jobs[i];
                var b = source.business.jobs[i];
                if (a.id != b.id || a.carId != b.carId || a.engineId != b.engineId || a.offerId != b.offerId ||
                    a.name != b.name || a.startedUtcTicks != b.startedUtcTicks || a.readyUtcTicks != b.readyUtcTicks ||
                    a.reward != b.reward || a.snapshot != b.snapshot || a.snapshotJson != b.snapshotJson ||
                    !a.partIds.SequenceEqual(b.partIds)) return false;
            }
            return true;
        }

        static void Verify(string path, Action<bool, string> check)
        {
            var mutable = GarageBusiness.DefaultPolicy();
            var prices = new OperatingPolicy();
            var terms = new BusinessTerms(mutable, prices);
            check(terms.Matches(GarageBusiness.DefaultPolicy(), new OperatingPolicy()), "Equivalent policies match by value");
            mutable.offers[0].reward++;
            check(!terms.Matches(mutable, prices), "In-place offer edit requires another review");
            mutable.offers[0].reward--;
            mutable.jobSlots[0]++;
            check(!terms.Matches(mutable, prices), "Changing job capacity invalidates reviewed terms");
            mutable.jobSlots[0]--;
            prices.recoveryReward++;
            check(!terms.Matches(mutable, prices), "Recovery pricing is isolated from the open confirmation");
            prices.recoveryReward--;
            check(terms.Matches(mutable, prices), "Restoring the reviewed terms does not require the original asset identity");

            var policy = Resources.Load<GarageBusinessPolicyDefinition>("Data/Economy/GarageBusinessPolicy").policy;
            var offer = policy.offers.Single(o => o.id == "photo-session");
            CartPreviewCharacterizationFixtures.CreateNormalized(out var owner, out string carId, 20261222u);
            string selectedId = CartPreviewCharacterizationFixtures.AddSecondOwnedCar(owner).instanceId;
            OwnedCar Car(PlayerProfile p) => p.cars.Single(c => c.instanceId == carId);
            long start = Math.Max(owner.business.accruedThroughUtcTicks, owner.lastEconomyUtcTicks) + 1;
            check(CareerProgression.EntryError(owner, Car(owner), null) == null &&
                GarageBusiness.Eligibility(owner, Car(owner), offer) == null, "Available starter can race and accept the authored job");
            GarageBusiness.AssignForSelectedCandidate(owner, policy, carId, offer.id, start);
            owner.revision++;
            var slot = new Schema8GarageSlot(path, owner, check, SameJobs);
            check(SameJobs(slot.Current, owner) && SameJobs(slot.Read(true), owner) &&
                Car(slot.Current).garageJobId == owner.business.jobs.Single().id &&
                slot.Current.lastEconomyUtcTicks == start && slot.Current.cash == owner.cash,
                "An active job migrates with its exact contract, build, clock and reciprocal car in both copies");
            var physical = ReservedBuildValues.CaptureInspection(slot.Current, Car(slot.Current));
            var other = ReservedBuildValues.CaptureInspection(slot.Current, slot.Current.SelectedCar);
            bool Preserved(PlayerProfile p) => p.selectedOwnedVehicleId == selectedId &&
                physical.MatchesInspection(p, Car(p)) && other.MatchesInspection(p, p.SelectedCar);
            int cash = slot.Current.cash;
            bool Refused(Action attempt, string reason)
            {
                try { attempt(); }
                catch (InvalidOperationException e) when (e.Message.Contains(reason)) { return true; }
                return false;
            }
            foreach (bool cancel in new[] { false, true })
            {
                string action = cancel ? "Cancel" : "Claim";
                if (cancel)
                {
                    slot.Commit("Assign after completed job", p =>
                    {
                        GarageBusiness.AssignForSelectedCandidate(p, policy, carId, offer.id, start);
                        check(GarageBusiness.ValidateForQuery(p, p.stagedReservedBuildAssignments) == null,
                            "New assignment stages an exact reservation for typed queries");
                    }, true);
                }
                var active = slot.Current;
                var job = active.business.jobs.Single();
                var car = Car(active);
                check(active.cash == cash && active.lastEconomyUtcTicks == start && job.carId == carId &&
                    job.engineId == car.engineAssemblyId && car.garageJobId == job.id && job.reward == offer.reward &&
                    job.startedUtcTicks == start && job.readyUtcTicks == start + offer.seconds * TimeSpan.TicksPerSecond &&
                    job.partIds.SequenceEqual(car.installed.slots.Select(s => s.partInstanceId).OrderBy(id => id, StringComparer.Ordinal)) &&
                    Preserved(active), action + " exact assigned build, deadline and reward survive restart");
                check(GarageBusiness.ValidateForQuery(active, LegacyReservedBuildImport.FromLegacyOwner(active)) == null &&
                    GarageBusiness.Reserved(active, carId) && GarageBusiness.Reserved(active, job.engineId) &&
                    job.partIds.All(id => GarageBusiness.Reserved(active, id)) && !GarageBusiness.Reserved(active, selectedId),
                    action + " cold query protects only the reserved car and its hardware");
                check(CareerProgression.EntryError(active, car, null) != null && GarageBusiness.Eligibility(active, car, offer) != null &&
                    Refused(() => new TuneDraft(car, active.revision).Prepare(active), "garage job"),
                    action + " reserved car cannot race, tune or take a second job");
                using (var reads = CartApplyCatalogReaders.Live(active.catalog))
                    check(Valuations.CaptureInventorySaleTerms(active, active.catalog, reads, ValuationPolicy.Defaults(),
                        ValuationKind.Engine, job.engineId, "builder", start, null).Reserved, action + " mounted engine sale is blocked");
                check(Refused(() => GarageBusiness.Finish(active, job.id, job.readyUtcTicks - 1), "still running") &&
                    active.cash == cash && active.business.jobs.Single() == job, action + " no early payout");

                long end = cancel ? start + 1 : job.readyUtcTicks;
                var changed = slot.Read();
                var altered = changed.business.jobs.Single();
                var collision = PaidEconomy.CreateReceipt(job.id, "Garage job", carId, cash, cash, start, changed.revision);
                changed.economyReceipts.Add(collision);
                check(Refused(() => GarageBusiness.Finish(changed, job.id, end, cancel), "contents changed") &&
                    changed.cash == cash && changed.business.jobs.Single() == altered &&
                    changed.economyReceipts.Count(r => r.id == job.id) == 1,
                    action + " refuses an existing receipt even with an active matching assignment");
                changed.economyReceipts.Remove(collision);
                altered.engineId = changed.SelectedCar.engineAssemblyId;
                check(Refused(() => GarageBusiness.Finish(changed, job.id, end, cancel), "contents changed") &&
                    changed.cash == cash && Car(changed).garageJobId == job.id, action + " rejects a substituted engine reference");
                altered.engineId = job.engineId;
                altered.partIds[0] = changed.SelectedCar.installed.slots[0].partInstanceId;
                check(Refused(() => GarageBusiness.Finish(changed, job.id, end, cancel), "contents changed") &&
                    changed.cash == cash && changed.business.jobs.Count == 1, action + " rejects a substituted fitted part ID");
                altered.partIds[0] = job.partIds[0];
                Car(changed).fuel.litres -= .25;
                check(Refused(() => GarageBusiness.Finish(changed, job.id, end, cancel), "contents changed") &&
                    changed.cash == cash && !changed.economyReceipts.Any(r => r.id == job.id), action + " retained fuel cannot change while reserved");

                slot.Commit(action, p => GarageBusiness.Finish(p, job.id, end, cancel), true);
                var released = slot.Current;
                int prior = cash;
                if (!cancel) cash += job.reward;
                var receipt = released.economyReceipts.Single(r => r.id == job.id);
                check(released.cash == cash && receipt.cashBefore == prior && receipt.cashAfter == cash &&
                    receipt.operation == (cancel ? "Cancel garage job" : "Garage job") &&
                    receipt.target == carId && receipt.revision == released.revision && receipt.utcTicks == end &&
                    released.lastEconomyUtcTicks == end, action + " records one exact payment result");
                check(released.business.jobs.Count == 0 && string.IsNullOrEmpty(Car(released).garageJobId) &&
                    CareerProgression.EntryError(released, Car(released), null) == null &&
                    Preserved(released) && Preserved(slot.Read(true)), action + " releases the original build intact in both copies");
                check(Refused(() => GarageBusiness.Finish(released, job.id, end, cancel), "already released") &&
                    released.cash == cash && released.economyReceipts.Count(r => r.id == job.id) == 1, action + " cannot be collected twice");
                start = end + 1;
            }
        }
    }
}
#endif
