#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEngine;

namespace DragLab.Runtime
{
    /// <summary>Integration characterization for selected-owner reserved-build handoffs.</summary>
    public static class ReservedBuildOwnerHandoffChecks
    {
        sealed class HeldScheduler : ITypedFluidRefillScheduler
        {
            internal WaitCallback Callback;
            public bool Queue(WaitCallback callback){if(Callback!=null)return false;Callback=callback;return true;}
            internal void Release(){var callback=Callback;Callback=null;if(callback==null)throw new InvalidOperationException("No retained refill worker.");ThreadPool.QueueUserWorkItem(callback);}
        }
        static Action<bool,string> report;
        static int count;
        static void Check(bool condition,string label)
        {
            report(condition,label);
            if(!condition)throw new InvalidOperationException("Reserved-build owner handoff check failed: "+label);
            count++;
        }

        public static void Run(Action<bool,string> check,string outputDirectory)
        {
            if(check==null)throw new ArgumentNullException(nameof(check));
            if(string.IsNullOrWhiteSpace(outputDirectory))throw new ArgumentException("An isolated output directory is required.",nameof(outputDirectory));
            report=check;count=0;
            string priorPath=ProfileStore.VerificationPath,priorSlot=ProfileStore.SelectedSlot;
            var priorInjection=SqliteStateStore.FailureInjection;
            string root=Path.Combine(Path.GetFullPath(outputDirectory),"reserved-build-owner-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string sqlite=Path.Combine(root,"owner.sqlite3");
                ProfileStore.VerificationPath=sqlite;ProfileStore.UseSlot("s06d2b1-reserved-owner");
                var seed=CreateProfile();
                CartPreviewCharacterizationFixtures.AddSecondOwnedCar(seed);
                Check(ProfileStore.TrySave(seed),"validated SQLite fixture persisted");
                var owner=ProfileStore.Load(true);
                Check(ProfileStore.TryGetCommandOwner(owner,out _),"shipping startup load validates SQLite owner before reservation assertions");
                var job=owner.business.jobs.Single();
                Check(ProfileStore.TryGetReservedBuildContext(owner,out var context),
                    "validated SQLite load registers its reserved-build context");
                ReservedBuildImportResult original=null;
                Check(context!=null&&context.TryGet(job.id,job.carId,job.snapshot,out original),
                    "validated SQLite load imports the exact active job context");
                Check(original!=null&&original.JobId==job.id&&original.CarId==job.carId&&original.SnapshotHash==job.snapshot&&
                    original.FallbackBindingMatches(job.snapshotJson),"imported result is bound to exact job identifiers, hash and payload");

                owner.cash++;
                Check(ProfileStore.TrySave(owner),"ordinary same-object save succeeds");
                Check(ProfileStore.TryGetReservedBuildContext(owner,out var sameContext),"same-object owner remains selected after ordinary save");
                Check(sameContext!=null&&sameContext.TryGet(job.id,job.carId,job.snapshot,out var sameResult)&&ReferenceEquals(original,sameResult),
                    "same-object save carries the exact immutable expectation object");

                bool replacementSaved=MechanicsTransactions.TrySelected(owner,owner.catalog,owner.revision,
                    candidate=>candidate.cash++,true,out var committed,out var error);
                Check(replacementSaved&&error==null&&committed!=null&&!ReferenceEquals(owner,committed),
                    "source-aware selected save publishes a replacement candidate");
                Check(ProfileStore.TryGetReservedBuildContext(committed,out var replacementContext),"replacement candidate owns selected reservation context");
                Check(replacementContext!=null&&replacementContext.TryGet(job.id,job.carId,job.snapshot,out var replacementResult)&&ReferenceEquals(original,replacementResult),
                    "replacement save retains exact carried expectation identity");

                var foreign=Clone(committed);
                Check(!ProfileStore.TryGetReservedBuildContext(foreign,out _),"equal but distinct foreign profile cannot read selected reservation context");
                var changedPayload=Clone(committed);
                changedPayload.business.jobs[0].snapshotJson+=" ";
                changedPayload.storageCommit=committed.storageCommit;
                Check(!ProfileStore.TryGetReservedBuildContext(changedPayload,out _),"changed payload on equal-revision candidate cannot inherit owner context");

                VerifyFailedSaveDoesNotPublish(committed,original);

                var settleCandidate=VerifyCheckpointHandoff(committed,original);

                settleCandidate=VerifyStaleAsyncDoesNotPublish(settleCandidate,original,
                    jobRow=>jobRow.snapshotJson+=" ","payload");
                settleCandidate=VerifyStaleAsyncDoesNotPublish(settleCandidate,original,
                    jobRow=>jobRow.reward++,"reward");
                Check(ProfileStore.TryGetReservedBuildContext(settleCandidate,out var currentContext)&&currentContext!=null,
                    "reloaded source has its independently imported reservation context");
                ReservedBuildImportResult carriedResult=null;
                Check(currentContext.TryGet(job.id,job.carId,job.snapshot,out carriedResult),
                    "reloaded source resolves the exact surviving job binding");
                VerifyAssignmentStaging(settleCandidate,carriedResult);
                var afterAssignment=ProfileStore.Load();
                afterAssignment=VerifyJobRemoval(afterAssignment);
                VerifySelectionAndReset(root,afterAssignment);
                VerifyLegacyFile(root);
                VerifyHashOnlyPromotion(root);
                VerifyControlledRefillRecovery(root);
            }
            finally
            {
                SqliteStateStore.FailureInjection=priorInjection;
                ProfileStore.VerificationPath=priorPath;
                ProfileStore.UseSlot(priorSlot);
            }
        }

        static PlayerProfile CreateProfile()
        {
            CartPreviewCharacterizationFixtures.CreateNormalized(out var profile,out string carId,173031u);
            var policy=GarageBusiness.DefaultPolicy();
            long now=Math.Max(CartPreviewCharacterizationFixtures.FixedNowTicks,profile.business.accruedThroughUtcTicks);
            GarageBusiness.Assign(profile,policy,carId,policy.offers[0].id,now);
            profile.revision=1;
            return profile;
        }

        static PlayerProfile Clone(PlayerProfile profile)
        {
            var clone=JsonUtility.FromJson<PlayerProfile>(JsonUtility.ToJson(profile));
            clone.storageCommit=profile.storageCommit;
            clone.catalog=profile.catalog;
            return clone;
        }

        static void VerifyFailedSaveDoesNotPublish(PlayerProfile source,ReservedBuildImportResult expected)
        {
            var candidate=Clone(source);
            var prior=SqliteStateStore.FailureInjection;
            SqliteStateStore.FailureInjection=label=>{if(label=="before-commit")throw new IOException("Reserved owner fixture injected pre-commit failure.");};
            bool failed=false;
            try
            {
                var save=ProfileStore.BeginValidatedSave(source,candidate);
                try{ProfileStore.CompleteValidatedSave(candidate,save);}catch(Exception){failed=true;}
            }
            finally{SqliteStateStore.FailureInjection=prior;}
            Check(failed,"injected failed persistence is surfaced to save completion");
            Check(!ProfileStore.TryGetReservedBuildContext(candidate,out _),"failed candidate cannot publish a reservation context");
            Check(!ProfileStore.TryGetCommandOwner(candidate,out _),"failed save cannot grant the failed candidate command admission");
            Check(ProfileStore.TryGetReservedBuildContext(source,out var context)&&context!=null&&
                context.TryGet(expected.JobId,expected.CarId,expected.SnapshotHash,out var retained)&&ReferenceEquals(expected,retained),
                "failed candidate save leaves the original selected owner context intact");
        }

        static PlayerProfile VerifyStaleAsyncDoesNotPublish(PlayerProfile source,ReservedBuildImportResult expected,
            Action<AssignedGarageJob> mutate,string field)
        {
            var candidate=Clone(source);
            var task=ProfileStore.BeginValidatedSave(source,candidate);
            mutate(candidate.business.jobs[0]);
            ProfileStore.CompleteValidatedSave(candidate,task);
            Check(!ProfileStore.TryGetReservedBuildContext(candidate,out _),"stale "+field+" cannot publish candidate reservation context");
            Check(!ProfileStore.TryGetCommandOwner(candidate,out _),"stale "+field+" candidate cannot retain command admission");
            var reloaded=ProfileStore.Load();
            Check(ProfileStore.TryGetReservedBuildContext(reloaded,out var context)&&
                context.TryGet(expected.JobId,expected.CarId,expected.SnapshotHash,out var result)&&
                result.FallbackBindingMatches(source.business.jobs[0].snapshotJson)&&
                reloaded.business.jobs[0].reward==source.business.jobs[0].reward,
                "fresh load restores the captured durable job after stale "+field);
            return reloaded;
        }

        static PlayerProfile VerifyCheckpointHandoff(PlayerProfile source,ReservedBuildImportResult expected)
        {
            const string runId="s06d2b1-reserved-build-race";
            var car=source.SelectedCar;
            Check(car.instanceId!=expected.CarId,"race and reservation use different owned cars");
            var build=MechanicsOwnership.Resolve(source,car,source.catalog);
            var parts=source.parts.FindAll(p=>p.ownerId==car.instanceId||p.ownerId==car.engineAssemblyId);
            var sim=new CarSimulation(build.spec,build.tune,source.driving,parts);
            sim.SetFluids(car.fluids);
            sim.SetMassInputs(build.tune.driverMassKg,build.tune.payloadMassKg,build.tune.payloadPositionM,
                build.tune.payloadHeightM,car.fuel.litres);
            sim.state.fuelUsedLitres=car.fuel.cumulativeUsedLitres;
            var initial=RunPersistence.Capture(runId,car.instanceId,0,sim);
            bool saved=MechanicsTransactions.TrySelected(source,source.catalog,source.revision,candidate=>
            {
                CareerProgression.Enter(candidate,runId,car.instanceId,null,true);
                MechanicsTransactions.ApplyCheckpoint(candidate,initial);
            },false,out var entered,out var entryError);
            Check(saved,"race entry saves through the selected source: "+entryError);
            RaceCheckpointStore.Prepare();
            var checkpoint=RunPersistence.Capture(runId,car.instanceId,1,sim);
            Check(ProfileStore.TryCheckpoint(entered,checkpoint,out var checkpointError),
                "actual SQLite race checkpoint queues successfully: "+checkpointError);
            Check(!ProfileStore.TryGetCommandOwner(entered,out _),"queued checkpoint removes durable command admission proof");
            Check(ProfileStore.TryGetReservedBuildContext(entered,out var dirty)&&
                dirty.TryGet(expected.JobId,expected.CarId,expected.SnapshotHash,out var carried)&&ReferenceEquals(expected,carried),
                "dirty checkpoint keeps the exact other-car reservation");

            var candidateAfterRun=Clone(entered);
            MechanicsTransactions.ApplyCheckpoint(candidateAfterRun,RunPersistence.Capture(runId,car.instanceId,2,sim,true,"Fixture shutdown"));
            CareerProgression.Interrupted(candidateAfterRun,runId);
            candidateAfterRun.revision++;
            var save=ProfileStore.BeginValidatedSave(entered,candidateAfterRun);
            ProfileStore.CompleteValidatedSave(candidateAfterRun,save);
            Check(ProfileStore.TryGetReservedBuildContext(candidateAfterRun,out var settled)&&
                settled.TryGet(expected.JobId,expected.CarId,expected.SnapshotHash,out var result)&&ReferenceEquals(expected,result),
                "validated race save carries the same expectation after checkpoint retirement");
            return candidateAfterRun;
        }

        static void VerifyAssignmentStaging(PlayerProfile source,ReservedBuildImportResult existing)
        {
            var policy=GarageBusiness.DefaultPolicy();
            bool saved=MechanicsTransactions.TrySelected(source,source.catalog,source.revision,candidate=>
            {
                var second=candidate.cars.Single(car=>string.IsNullOrEmpty(car.garageJobId));
                GarageBusiness.Upgrade(candidate,policy,Math.Max(candidate.business.accruedThroughUtcTicks,
                    CartPreviewCharacterizationFixtures.FixedNowTicks)+1);
                GarageBusiness.AssignForSelectedCandidate(candidate,policy,second.instanceId,policy.offers[0].id,
                    Math.Max(candidate.business.accruedThroughUtcTicks,CartPreviewCharacterizationFixtures.FixedNowTicks)+2);
            },true,out var committed,out var error);
            Check(saved&&error==null&&committed!=null,"selected candidate assignment persists successfully");
            var newJob=committed.business.jobs.Last();
            Check(ProfileStore.TryGetReservedBuildContext(committed,out var context)&&
                context!=null&&context.TryGet(newJob.id,newJob.carId,newJob.snapshot,out var created)&&created!=null&&created.Kind==ReservedBuildImportKind.CreatedTyped,
                "only the newly assigned job receives a typed context with its exact job/hash binding");
            Check(context.TryGet(existing.JobId,existing.CarId,existing.SnapshotHash,out var carried)&&ReferenceEquals(existing,carried),
                "assignment appends without replacing the original job expectation");
        }

        static PlayerProfile VerifyJobRemoval(PlayerProfile source)
        {
            var job=source.business.jobs[0];
            bool saved=MechanicsTransactions.TrySelected(source,source.catalog,source.revision,
                candidate=>{candidate.business.jobs.RemoveAll(j=>j.id==job.id);var car=candidate.cars.Find(c=>c.instanceId==job.carId);car.garageJobId="";},
                true,out var committed,out var error);
            Check(saved&&error==null&&committed!=null,"job removal replacement saves");
            Check(ProfileStore.TryGetReservedBuildContext(committed,out var context)&&
                !context.TryGet(job.id,job.carId,job.snapshot,out _),"removed job expectation is pruned from published context");
            return committed;
        }

        static void VerifySelectionAndReset(string root,PlayerProfile source)
        {
            Check(ProfileStore.TryGetReservedBuildContext(source,out _),"current owner has reservation context before reset");
            ProfileStore.VerificationPath=Path.Combine(root,"empty-slot.sqlite3");
            ProfileStore.UseSlot("s06d2b1-reset-slot");
            Check(!ProfileStore.TryGetReservedBuildContext(source,out _),"slot change clears prior owner context");
            var fresh=ProfileStore.Load();
            Check(ProfileStore.TryGetReservedBuildContext(fresh,out var emptyContext)&&emptyContext!=null,
                "empty replacement path receives an owned empty reservation context");
            Check(!emptyContext.TryGet("missing-job","missing-car","missing-hash",out _),"new owner's reservation context is empty");
            Check(ProfileStore.TryReset(fresh,out var reset),"selected owner reset succeeds");
            Check(ProfileStore.TryGetReservedBuildContext(reset,out var resetContext)&&resetContext!=null,
                "reset publishes an empty context bound to its new owner");
        }

        static void VerifyLegacyFile(string root)
        {
            string file=Path.Combine(root,"explicit-legacy.json");
            var priorOwner=ProfileStore.Load();
            var legacy=CreateProfile();
            ProfileStore.VerificationPath=file;
            Check(!ProfileStore.TryGetReservedBuildContext(priorOwner,out _),"path and selection-epoch change clears the prior slot context");
            Check(ProfileStore.TrySave(legacy),"explicit Editor legacy fixture writes through the actual legacy profile store");
            var loaded=ProfileStore.Load();
            var job=loaded.business.jobs.Single();
            Check(ProfileStore.TryGetReservedBuildContext(loaded,out var context)&&
                context.TryGet(job.id,job.carId,job.snapshot,out var result)&&result.FallbackBindingMatches(job.snapshotJson),
                "explicit Editor legacy file load imports the exact active reservation");
            string unsupported="{\"saveVersion\":99999}";
            File.WriteAllText(file,unsupported,Encoding.UTF8);
            File.WriteAllText(file+".bak",unsupported,Encoding.UTF8);
            var fallback=ProfileStore.Load();
            Check(!ProfileStore.TryGetReservedBuildContext(loaded,out _)&&!ProfileStore.TryGetReservedBuildContext(fallback,out _),
                "failed legacy load clears the previous owner and publishes no fallback context");
        }

        static void VerifyHashOnlyPromotion(string root)
        {
            var owner=LoadHashOnlyOwner(root,"hash-only-save",false,out var original);
            Check(ProfileStore.TrySave(owner),"ordinary save runs the existing hash-only snapshot promotion");
            var job=owner.business.jobs.Single();
            ReservedBuildImportResult promoted=null;
            Check(!string.IsNullOrEmpty(job.snapshotJson)&&ProfileStore.TryGetReservedBuildContext(owner,out var context)&&
                context.TryGet(job.id,job.carId,job.snapshot,out promoted)&&
                ReferenceEquals(original.HashBaseline,promoted.HashBaseline)&&promoted.FallbackBindingMatches(job.snapshotJson),
                "hash-only promotion rebinds the exact generated payload while retaining its original typed baseline");
            var reservedCar=owner.cars.Single(car=>car.instanceId==job.carId);
            var slots=promoted.HashBaseline.OrderedSlotLabelsCopy();
            double fuel=reservedCar.fuel.litres;
            try
            {
                long bits=BitConverter.DoubleToInt64Bits(fuel);
                reservedCar.fuel.litres=BitConverter.Int64BitsToDouble(bits+4);
                Check(promoted.MatchCurrent(ReservedBuildValues.Capture(owner,reservedCar),slots,job.snapshotJson).Kind==
                    ReservedBuildMatchKind.JsonExpectedMatched,"promoted fallback accepts the existing four-ULP tolerance on a hash miss");
                reservedCar.fuel.litres=BitConverter.Int64BitsToDouble(bits+5);
                Check(promoted.MatchCurrent(ReservedBuildValues.Capture(owner,reservedCar),slots,job.snapshotJson).Kind==
                    ReservedBuildMatchKind.Mismatch,"promoted fallback rejects values outside the existing tolerance");
            }
            finally { reservedCar.fuel.litres=fuel; }

            owner=LoadHashOnlyOwner(root,"hash-only-modified",false,out _);
            bool saved=MechanicsTransactions.TrySelected(owner,owner.catalog,owner.revision,
                candidate=>candidate.business.jobs[0].snapshotJson+=" ",true,out var changed,out var error);
            Check(saved,"legacy hash still permits a saved row whose promoted payload was subsequently edited: "+error);
            job=changed.business.jobs.Single();
            Check(ProfileStore.TryGetReservedBuildContext(changed,out var changedContext)&&
                !changedContext.TryGet(job.id,job.carId,job.snapshot,out _),
                "arbitrary payload change cannot borrow the normalization provenance");

            owner=LoadHashOnlyOwner(root,"hash-only-refill",true,out original);
            GarageBusiness.UpgradeLegacySnapshots(owner);
            job=owner.business.jobs.Single();
            Check(!string.IsNullOrEmpty(job.snapshotJson),"live normalization promotes the reservation before direct refill");
            var policy=new OperatingPolicy { oilPerLitre=1,coolantPerLitre=1,quoteSeconds=300 };
            var scheduler=new HeldScheduler();
            var pilot=new TypedFluidRefillPilot(()=>owner,()=>policy,null,scheduler);
            long tick=Math.Max(owner.lastEconomyUtcTicks+1,DateTime.UtcNow.Ticks);
            Check(pilot.TryQuote(owner,owner.SelectedCar.instanceId,.01,.01,tick,out var quote,out var quoteError),
                "direct refill quotes for the unreserved car: "+quoteError);
            Check(pilot.TryBegin(quote,tick,out var beginError),"direct refill starts under the selected owner: "+beginError);
            scheduler.Release();
            var deadline=DateTime.UtcNow+TimeSpan.FromSeconds(5);
            while(pilot.HasPending&&DateTime.UtcNow<deadline){pilot.Poll();Thread.Sleep(5);}
            Check(pilot.LastSucceeded&&ProfileStore.TryGetCommandOwner(owner,out _),
                "direct refill applies its affected rows and acknowledges a new durable commit: "+pilot.Error);
            Check(ProfileStore.TryGetReservedBuildContext(owner,out var refilled)&&
                refilled.TryGet(job.id,job.carId,job.snapshot,out var refillResult)&&
                ReferenceEquals(original.HashBaseline,refillResult.HashBaseline)&&refillResult.FallbackBindingMatches(job.snapshotJson),
                "direct refill keeps the original other-car expectation through a known payload promotion");
        }

        static PlayerProfile LoadHashOnlyOwner(string root,string name,bool refill,out ReservedBuildImportResult expectation)
        {
            ProfileStore.VerificationPath=Path.Combine(root,name+".sqlite3");
            var profile=CreateProfile();
            if(refill)
            {
                var target=CartPreviewCharacterizationFixtures.AddSecondOwnedCar(profile);
                var capacities=profile.catalog.Spec(target.vehicleId).fluids;
                target.fluids.oilLitres=capacities.oilCapacityLitres*.5;
                target.fluids.coolantLitres=capacities.coolantCapacityLitres*.5;
            }
            profile.business.jobs[0].snapshotJson="";
            Check(ProfileStore.TrySaveValidated(profile),"hash-only legacy row persists without normalization for "+name+": "+ProfileStore.Status);
            var loaded=ProfileStore.Load(true);
            var job=loaded.business.jobs.Single();
            Check(string.IsNullOrEmpty(job.snapshotJson),"validated load retains the exact absent payload for "+name);
            expectation=null;
            Check(ProfileStore.TryGetReservedBuildContext(loaded,out var context)&&
                context.TryGet(job.id,job.carId,job.snapshot,out expectation)&&expectation.HashBaseline!=null,
                "validated load imports the original hash expectation for "+name);
            return loaded;
        }

        static void VerifyControlledRefillRecovery(string root)
        {
            string path=Path.Combine(root,"refill-recovery.sqlite3");
            ProfileStore.VerificationPath=path;ProfileStore.UseSlot("s06d2b1-refill-recovery");
            CartPreviewCharacterizationFixtures.CreateNormalized(out var seeded,out _,173032u);
            string refillTargetId=seeded.SelectedCar.instanceId;
            var reservedCar=CartPreviewCharacterizationFixtures.AddSecondOwnedCar(seeded);
            VehicleCollection.Select(seeded,refillTargetId);
            var policy=GarageBusiness.DefaultPolicy();
            GarageBusiness.AssignForSelectedCandidate(seeded,policy,reservedCar.instanceId,policy.offers[0].id,
                Math.Max(seeded.business.accruedThroughUtcTicks,CartPreviewCharacterizationFixtures.FixedNowTicks)+1);
            var selected=seeded.SelectedCar;var fluidCapacity=seeded.catalog.Spec(selected.vehicleId).fluids;
            selected.fluids.oilLitres=Math.Min(selected.fluids.oilLitres,fluidCapacity.oilCapacityLitres*.5);
            selected.fluids.coolantLitres=Math.Min(selected.fluids.coolantLitres,fluidCapacity.coolantCapacityLitres*.5);
            Check(ProfileStore.TrySave(seeded),"recovery fixture with a reservation on a different owned car saves");
            var owner=ProfileStore.Load();var reservedJob=owner.business.jobs.Single();
            Check(reservedJob.carId!=owner.SelectedCar.instanceId,"refill target differs from the actively reserved job car");
            Check(ProfileStore.TryGetReservedBuildContext(owner,out var beforeContext),"refill owner context is registered");
            ReservedBuildImportResult original=null;
            Check(beforeContext!=null&&beforeContext.TryGet(reservedJob.id,reservedJob.carId,reservedJob.snapshot,out original),
                "different-car reservation is registered before typed refill");
            Check(ProfileStore.TryGetCommandOwner(owner,out var binding,out var receipt),"refill recovery fixture has validated command owner");
            var scheduler=new HeldScheduler();
            var coordinator=new TypedFluidRefillCoordinator(new SqliteTypedFluidRefillExecutor(),scheduler);
            var operating=new OperatingPolicy{id="s06d2b1-recovery",version=1,quoteSeconds=300,oilPerLitre=1,coolantPerLitre=1};
            long admission=Math.Max(owner.lastEconomyUtcTicks+10,DateTime.UtcNow.Ticks);
            Check(ProfileStore.TryBeginTypedOperation(owner,coordinator,tick=>
            {
                var request=new FluidRefillRequest(new StateCommandIdentity(binding.SaveSlot,binding.ResetGeneration,"s06d2b1-recovery-refill"),
                    new StateCommandVersionFence(owner.revision,owner.storageCommit,MechanicalCatalog.Version),owner.SelectedCar.instanceId,
                    .01,.01,tick,checked(tick+TimeSpan.FromSeconds(operating.quoteSeconds).Ticks));
                var plan=FluidRefillPlanner.Plan(FluidRefillPlanner.Capture(owner,operating,request,tick));
                if(!plan.Committable)throw new InvalidOperationException("Recovery refill plan failed: "+plan.Error);
                return TypedFluidRefillCommand.Create(binding,plan,receipt.PhysicsIdentity,tick);
            },admission,out var lease,out var beginError),"typed refill commits under owner lease: "+beginError);
            scheduler.Release();
            var waitUntil=DateTime.UtcNow+TimeSpan.FromSeconds(5);
            while(coordinator.PendingState!=TypedFluidRefillCoordinatorState.CommittedAwaitingHandling&&DateTime.UtcNow<waitUntil)
            {coordinator.Poll();Thread.Sleep(10);}
            Check(coordinator.PendingState==TypedFluidRefillCoordinatorState.CommittedAwaitingHandling,
                "typed refill writer reaches a committed result while acknowledgement is retained");
            var result=coordinator.PendingOutcome.Result;
            Check(result!=null,"committed typed refill exposes its exact result");
            SqliteStateStore.DrainBackups();
            string primary=binding.CanonicalPath;
            string backup=primary+".bak";
            string preservedPrimary=primary+".held-primary";
            Check(File.Exists(backup),"controlled recovery fixture has a readable save backup");
            byte[] backupBefore=File.ReadAllBytes(backup);
            File.Move(primary,preservedPrimary);
            try
            {
                Check(!ProfileStore.TryControlledRecoveryLoad(lease,out _,out _,out _) && !File.Exists(primary) &&
                    backupBefore.SequenceEqual(File.ReadAllBytes(backup)),
                    "controlled recovery does not restore or change a backup while the primary is unavailable");
            }
            finally { File.Move(preservedPrimary,primary); }
            Check(ProfileStore.TryControlledRecoveryLoad(lease,out var tentative,out var recoveredReceipt,out var recoveryError),
                "controlled recovery loads a validated tentative owner: "+recoveryError);
            bool extraLoadRejected=false;
            try { ProfileStore.Load(); } catch(InvalidOperationException) { extraLoadRejected=true; }
            Check(extraLoadRejected,"ordinary load is fenced while a tentative recovery awaits acknowledgement");
            bool interruptedPublication=false;
            Check(!ProfileStore.TryPublishTypedRefill(lease,recoveredReceipt,owner.revision,owner.storageCommit,
                ()=>interruptedPublication=true,out _)&&!interruptedPublication,
                "in-memory publication cannot start while a tentative durable recovery holds the lease");
            Check(!ProfileStore.TryGetCommandOwner(owner,out _),"tentative recovery does not grant command admission to the old source object");
            Check(!ProfileStore.TryGetReservedBuildContext(tentative,out _),"tentative recovery context remains unpublished before acknowledgement");
            Check(ProfileStore.TryGetReservedBuildContext(owner,out var stillOld)&&stillOld!=null&&
                stillOld.TryGet(reservedJob.id,reservedJob.carId,reservedJob.snapshot,out var stillOldResult)&&ReferenceEquals(original,stillOldResult),
                "tentative recovery does not move the live owner binding before acknowledgement");
            ProfileStore.AbandonControlledRecoveryLoad(lease);
            Check(ProfileStore.TryGetReservedBuildContext(owner,out var afterAbandon)&&afterAbandon!=null&&
                afterAbandon.TryGet(reservedJob.id,reservedJob.carId,reservedJob.snapshot,out var afterAbandonResult)&&ReferenceEquals(original,afterAbandonResult),
                "abandoned recovery leaves the old source owner's exact reservation binding intact");
            Check(ProfileStore.TryControlledRecoveryLoad(lease,out tentative,out recoveredReceipt,out recoveryError),
                "controlled recovery can be retried after abandoning an unacknowledged tentative owner: "+recoveryError);
            Check(ProfileStore.TryCompleteControlledRecovery(lease,tentative,recoveredReceipt,
                    coordinator.PendingIntent.ExpectedBinding.ResetGeneration,result.CommittedStorageCommit,
                    result.CommittedLedgerRevision,out recoveryError),"receipt-checked recovery acknowledgement publishes the new owner: "+recoveryError);
            Check(ProfileStore.TryGetReservedBuildContext(tentative,out var transferred)&&transferred!=null&&
                transferred.TryGet(reservedJob.id,reservedJob.carId,reservedJob.snapshot,out var transferredResult)&&
                transferredResult.FallbackBindingMatches(reservedJob.snapshotJson),
                "acknowledged typed refill transfers the exact other-car job and payload expectation");
            Check(!ProfileStore.TryGetReservedBuildContext(owner,out _),"previous source object no longer owns reservation context after acknowledged transfer");
        }
    }
}
#endif
