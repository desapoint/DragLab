using System;
using System.IO;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    public static partial class ProfileStore
    {
        internal sealed class ReservedBuildOwnerBinding
        {
            internal PlayerProfile Profile;
            internal string Slot, Path;
            internal long Epoch, Commit;
            internal ReservedBuildContext Context;
        }

        sealed class PreparedReservedBuildPublication
        {
            internal readonly PlayerProfile Candidate;
            internal readonly string Slot, Path;
            internal readonly long Epoch;
            internal readonly ReservedBuildContext Context;
            internal readonly PreparedReservedJob[] Jobs;
            internal PreparedReservedBuildPublication(PlayerProfile candidate,string slot,string path,long epoch,ReservedBuildContext context)
            {
                Candidate=candidate;Slot=slot;Path=System.IO.Path.GetFullPath(path);Epoch=epoch;Context=context;
                var jobs=candidate.business?.jobs;
                int count=jobs?.Count??0;Jobs=new PreparedReservedJob[count];
                for(int i=0;i<count;i++)Jobs[i]=new PreparedReservedJob(jobs[i]);
            }
            internal bool MatchesJobs(PlayerProfile candidate)
            {
                var jobs=candidate.business?.jobs;int count=jobs?.Count??0;if(count!=Jobs.Length)return false;
                for(int i=0;i<count;i++)if(!Jobs[i].Matches(jobs[i]))return false;
                return true;
            }
        }

        sealed class PreparedReservedJob
        {
            readonly string id,carId,engineId,offerId,name,snapshot,payload;
            readonly long started,ready;
            readonly int reward;
            readonly string[] partIds;
            internal PreparedReservedJob(AssignedGarageJob job)
            { id=job?.id;carId=job?.carId;engineId=job?.engineId;offerId=job?.offerId;name=job?.name;snapshot=job?.snapshot;payload=job?.snapshotJson;started=job?.startedUtcTicks??0;ready=job?.readyUtcTicks??0;reward=job?.reward??0;partIds=job?.partIds==null?null:(string[])job.partIds.Clone(); }
            internal bool Matches(AssignedGarageJob job)
            {
                if(job==null||id!=job.id||carId!=job.carId||engineId!=job.engineId||offerId!=job.offerId||name!=job.name||
                    snapshot!=job.snapshot||payload!=job.snapshotJson||started!=job.startedUtcTicks||ready!=job.readyUtcTicks||reward!=job.reward)return false;
                if(partIds==null||job.partIds==null)return partIds==null&&job.partIds==null;
                if(partIds.Length!=job.partIds.Length)return false;
                for(int i=0;i<partIds.Length;i++)if(partIds[i]!=job.partIds[i])return false;
                return true;
            }
        }

        static ReservedBuildOwnerBinding reservedBuildOwner;

        internal static bool TryGetReservedBuildContext(PlayerProfile profile,out ReservedBuildContext context)
        {
            CheckCommandOwnerThread();
            var owner=reservedBuildOwner;
            if(owner!=null&&ReferenceEquals(owner.Profile,profile)&&owner.Commit==profile?.storageCommit&&
                owner.Epoch==selectionEpoch&&owner.Slot==slot&&SameOwnerPath(owner.Path,FilePath))
            { context=owner.Context;return true; }
            context=null;return false;
        }
        static void BindReservedBuildOwner(PlayerProfile profile,string ownerSlot,string ownerPath,long ownerEpoch,long commit,ReservedBuildContext context)
        {
            CheckCommandOwnerThread();
            if(profile==null||context==null||!ContextMatches(ownerSlot,ownerPath,ownerEpoch)||profile.storageCommit!=commit)
            { if(controlledRecoveryLease!=null)controlledRecoveryLease.PendingReservedBuildOwner=null;else reservedBuildOwner=null;return; }
            var binding=new ReservedBuildOwnerBinding { Profile=profile,Slot=ownerSlot,Path=Path.GetFullPath(ownerPath),Epoch=ownerEpoch,Commit=commit,Context=context };
            if(controlledRecoveryLease!=null)controlledRecoveryLease.PendingReservedBuildOwner=binding;
            else reservedBuildOwner=binding;
        }
        static void BindLegacyReservedBuildOwner(PlayerProfile profile)
        {
            if(profile==null)return;
            var imported=LegacyReservedBuildImport.FromLegacyOwner(profile);
            BindReservedBuildOwner(profile,slot,FilePath,selectionEpoch,profile.storageCommit,imported);
        }
        static void PublishLegacyReservedBuildOwner(PlayerProfile source,PlayerProfile candidate)
        {
            var current=source!=null&&TryGetReservedBuildContext(source,out var context)?context.RetainMatching(candidate):null;
            current=(current??ReservedBuildContext.FromImportedResults(null)).Append((candidate.preparedReservedBuildImport??candidate.stagedReservedBuildAssignments)?.RetainMatching(candidate));
            BindReservedBuildOwner(candidate,slot,FilePath,selectionEpoch,candidate.storageCommit,current);
            candidate.stagedReservedBuildAssignments=null;
            candidate.preparedReservedBuildImport=null;
        }

        static bool SameOwnerPath(string a,string b)
        { return string.Equals(Path.GetFullPath(a),Path.GetFullPath(b),Path.DirectorySeparatorChar=='\\'?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal); }

        static PreparedReservedBuildPublication PrepareReservedBuildPublication(PlayerProfile source,PlayerProfile candidate,
            string ownerSlot,string ownerPath,long ownerEpoch)
        {
            CheckCommandOwnerThread();
            ReservedBuildContext inherited=null;
            if(source!=null&&TryGetReservedBuildContext(source,out var current)) inherited=current.RetainMatching(candidate);
            else if(ReferenceEquals(source,candidate)&&TryGetReservedBuildContext(candidate,out current)) inherited=current.RetainMatching(candidate);
            var staged=candidate?.preparedReservedBuildImport??candidate?.stagedReservedBuildAssignments;
            var context=(inherited??ReservedBuildContext.FromImportedResults(null)).Append(staged?.RetainMatching(candidate));
            return new PreparedReservedBuildPublication(candidate,ownerSlot,ownerPath,ownerEpoch,context);
        }

        static bool PublishReservedBuildContext(PreparedReservedBuildPublication prepared,long committedStorageCommit)
        {
            CheckCommandOwnerThread();
            if(prepared==null||prepared.Candidate==null||!ContextMatches(prepared.Slot,prepared.Path,prepared.Epoch)||
                prepared.Candidate.storageCommit!=committedStorageCommit)
            { reservedBuildOwner=null;InvalidateOwnerProof();return false; }
            reservedBuildOwner=new ReservedBuildOwnerBinding { Profile=prepared.Candidate,Slot=prepared.Slot,
                Path=Path.GetFullPath(prepared.Path),Epoch=prepared.Epoch,Commit=committedStorageCommit,Context=prepared.Context };
            prepared.Candidate.stagedReservedBuildAssignments=null;
            prepared.Candidate.preparedReservedBuildImport=null;
            return true;
        }

        static void ClearReservedBuildOwner() { CheckCommandOwnerThread(); reservedBuildOwner=null; }
        static ReservedBuildOwnerBinding PrepareRefillReservedBuildOwner(PlayerProfile profile,long commit)
        {
            if (!TryGetReservedBuildContext(profile, out var context)) return null;
            var current = reservedBuildOwner;
            return new ReservedBuildOwnerBinding
            {
                Profile = profile, Slot = current.Slot, Path = current.Path, Epoch = current.Epoch,
                Commit = commit, Context = context.RetainMatching(profile)
            };
        }
    }
}
