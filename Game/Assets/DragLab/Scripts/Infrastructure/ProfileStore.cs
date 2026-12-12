using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
namespace DragLab.Infrastructure
{
    public static partial class ProfileStore
    {
        internal static Action<string,double> SaveMeasurement;
        static bool writeBlocked;
        public static bool ResetRequired => writeBlocked;

        // Explicit user-confirmed reset only. Preserve the old database, checkpoint
        // and backups beside the save under a timestamped name for manual recovery.
        public static bool TryResetIncompatibleSave(out string error)
        {
            error = null;
            if(PreferenceWriteLease.IsHeld){error=PreferenceWriteLease.BusyMessage;return false;}
            if(!CanBeginLegacyWrite()){error="A typed save operation is still retained.";return false;}
            if(!TryAcquireSelectedStorage(out error))return false;
            InvalidateOwnerProof();
            if (!writeBlocked) { error = "No incompatible save requires reset."; return false; }
            var moved = new System.Collections.Generic.List<string[]>();
            string backupSuffix = ".before-reset-" + DragLab.Domain.RuntimeEntropy.UtcNow.ToString("yyyyMMddHHmmssfff");
            bool schema4=SelectedUsesSchema4(FilePath);
            string[] roots = LegacyFixture || schema4 ? new[]{FilePath} :
                slot=="slot-1" ? new[]{FilePath,LegacyFilePath} : new[]{FilePath};
            string[] suffixes = {"",".bak",".run",".run.bak",".run.tmp",".tmp","-wal","-shm","-journal",".reset-generation",".reset-intent",".reset-generation.tmp",".reset-intent.tmp",".backup-next",".schema-3.bak",".schema-4.bak",
                SqliteStateStore.SelectedSchema5HandoffSuffix, SqliteStateStore.SelectedSchema5HandoffSuffix + ".tmp",
                SqliteStateStore.SelectedSchema5CandidateSuffix, SqliteStateStore.SelectedSchema5CandidateSuffix + ".next",
                SqliteStateStore.SelectedSchema5AuthoritySuffix, SqliteStateStore.SelectedSchema5AuthoritySuffix + ".tmp", ".schema-5.bak",
                SqliteStateStore.SelectedSchema6HandoffSuffix, SqliteStateStore.SelectedSchema6HandoffSuffix + ".tmp",
                SqliteStateStore.SelectedSchema6CandidateSuffix, SqliteStateStore.SelectedSchema6CandidateSuffix + ".next", SqliteStateStore.SelectedSchema6CandidateSuffix + ".repair",
                SqliteStateStore.SelectedSchema6AuthoritySuffix, SqliteStateStore.SelectedSchema6AuthoritySuffix + ".tmp",
                ".schema-5.bak.next", ".schema-6-restore", ".bak.schema-6-next"};
            string archiveMarker=FilePath+IncompatibleResetMarker;
            bool replacementCommitted=false;
            try
            {
                RaceCheckpointStore.Drain();
                SqliteStateStore.DrainBackups();
                SqliteStateStore.Invalidate();
                // Fence recovery before archiving any part of an incompatible save family.
                if(schema4)SqliteStateStore.AtomicText(archiveMarker,backupSuffix);
                foreach (var root in roots) foreach (var suffix in suffixes)
                {
                    string source = root + suffix;
                    if (!File.Exists(source)) continue;
                    string target = source + backupSuffix;
                    File.Move(source,target);
                    moved.Add(new[]{source,target});
                }
                if(schema4)selectionEpoch=checked(selectionEpoch+1);
                writeBlocked = false;
                var fresh = PlayerProfile.NewGame(DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);
                if(schema4&&File.Exists(DrivingPreferences.FilePath))DrivingPreferences.ApplyLoadedValues(fresh);
                MechanicsOwnership.Ensure(fresh,MechanicsTransactions.Catalog());
                if(!TrySaveCore(fresh,fresh,false,completingArchive:schema4))throw new IOException(Status);
                replacementCommitted=true;
                if(schema4)File.Delete(archiveMarker);
                Status = "A new save was created. Previous data was archived with suffix " + backupSuffix + ".";
                return true;
            }
            catch(Exception e)
            {
                writeBlocked = true;
                InvalidateOwnerProof();
                error = replacementCommitted
                    ? "The replacement save was written, but reset needs another attempt: " + e.Message
                    : "Reset failed; prior data is retained: " + e.Message;
                for(int i=replacementCommitted?-1:moved.Count-1;i>=0;i--)try
                {
                    if(File.Exists(moved[i][0])) File.Move(moved[i][0],moved[i][0]+".failed-reset"+backupSuffix);
                    if(File.Exists(moved[i][1])) File.Move(moved[i][1],moved[i][0]);
                }
                catch(Exception rollback){error += " Backup restoration: " + rollback.Message;}
                Status = error;
                return false;
            }
        }
        static string slot="slot-1";
#if UNITY_EDITOR
        static string verificationPath;
        public static string VerificationPath
        {
            get=>verificationPath;
            set
            {
                if(!string.Equals(verificationPath,value,StringComparison.Ordinal))
                {
                    if(PreferenceWriteLease.IsHeld)throw new InvalidOperationException(PreferenceWriteLease.BusyMessage);
                    if(!CanChangeSelection())throw new InvalidOperationException("A save operation is still retained.");
                    ReleaseSelectedStorageForVerificationChange();
                    InvalidateOwnerProof();ClearReservedBuildOwner();verificationPath=value;selectionEpoch=checked(selectionEpoch+1);selectedCheckpointDirty=false;
                }
            }
        }
#endif
        internal static bool LegacyFixture {
            get {
#if UNITY_EDITOR
                return !string.IsNullOrEmpty(VerificationPath)&&VerificationPath.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
#else
                return false;
#endif
            }
        }
        internal static bool DatabasePath(string path)=>path.EndsWith(".sqlite3",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".sqlite3.bak",StringComparison.OrdinalIgnoreCase);
        public static void UseSlot(string id){if(string.IsNullOrEmpty(id)||id.Length>48||System.Text.RegularExpressions.Regex.IsMatch(id,"[^a-zA-Z0-9_-]"))throw new ArgumentException("Invalid save slot ID.");if(PreferenceWriteLease.IsHeld)throw new InvalidOperationException(PreferenceWriteLease.BusyMessage);if(!CanChangeSelection())throw new InvalidOperationException("A typed save operation is still retained.");InvalidateOwnerProof();ClearReservedBuildOwner();RaceCheckpointStore.Drain();slot=id;selectionEpoch=checked(selectionEpoch+1);selectedCheckpointDirty=false;SqliteStateStore.Invalidate();writeBlocked=false;}
        public static string FilePath {
            get {
#if UNITY_EDITOR
                if(!string.IsNullOrEmpty(VerificationPath))return VerificationPath;
#endif
                if(Debug.isDebugBuild)
                {
                    var args=Environment.GetCommandLineArgs();
                    int current=Array.IndexOf(args,"--draglab-verify-current-save");
                    if(current>=0&&current+1<args.Length)
                        return Path.Combine(Path.GetFullPath(args[current+1]),"save-"+slot+CurrentSaveSuffix);
                    foreach(string flag in new[]{"--draglab-verify","--draglab-bench-verify"})
                    {
                        int index=Array.IndexOf(args,flag);
                        if(index>=0&&index+1<args.Length)return Path.Combine(Path.GetFullPath(args[index+1]),"save-"+slot+".sqlite3");
                    }
                }
                return Path.Combine(Application.persistentDataPath,"save-"+slot+CurrentSaveSuffix);
            }
        }
        internal static string LegacyFilePath=>Path.Combine(Path.GetDirectoryName(FilePath),"profile-v1.json");
        static string status;
        public static string Status {get=>SqliteStateStore.BackupWarning==null?status:status+" "+SqliteStateStore.BackupWarning;private set=>status=value;}
        public static PlayerProfile Load(bool recoverInterrupted=false)
        {
            if(PreferenceWriteLease.IsHeld)throw new InvalidOperationException(PreferenceWriteLease.BusyMessage);
            if(!CanLoadSelectedOwner())throw new InvalidOperationException("A typed save operation is still retained.");
            InvalidateOwnerProof();ClearReservedBuildOwner();
            if(LegacyFixture){var old=LegacyProfileStore.Load(recoverInterrupted);Status=LegacyProfileStore.Status;if(!LegacyProfileStore.WritesBlocked)BindLegacyReservedBuildOwner(old);return old;}
            string loadSlot,loadPath;long loadEpoch;CaptureSelectedContext(out loadSlot,out loadPath,out loadEpoch);
            if(!TryAcquireSelectedStorage(out string storageError))throw new IOException(storageError);
            bool schema4=SelectedUsesSchema4(loadPath);
            RaceCheckpointStore.Drain();MarkSelectedCheckpointVerifiedClean();SqliteStateStore.DrainBackups();SqliteStateStore.Prepare();SqliteStateStore.Invalidate();writeBlocked=false;Status=null;long now=DragLab.Domain.RuntimeEntropy.UtcNow.Ticks;var catalog=MechanicsTransactions.Catalog();
            if(schema4)SqliteStateStore.PrepareSelectedSchema6();
            if(schema4&&HasInterruptedIncompatibleReset(loadPath))
            {
                writeBlocked=true;
                Status="An interrupted save reset needs to be completed.";
            }
            bool resumeMigration = schema4 && SqliteStateStore.HasSelectedMigrationHandoff(loadPath);
            foreach(string path in new[]{loadPath,loadPath+".bak"}){
                if(schema4&&writeBlocked)break;
                if(!File.Exists(path) && !(resumeMigration && path == loadPath))continue;
                if(!schema4&&path==loadPath&&SqliteStateStore.CanInitialize(path))continue;
                try{
                var state=schema4
                    ? path==loadPath ? SqliteStateStore.ReadSelectedSchema4(path,catalog)
                        : SqliteStateStore.RecoverSelectedSchema4(loadPath,path,catalog)
                    : SqliteStateStore.ReadState(path,
                    raw=>LegacyProfileDecoder.DecodeAndValidate(raw,catalog),
                    loaded=>{
                        var profile=loaded.ValidatedMigrationProfile??JsonUtility.FromJson<PlayerProfile>(DrivingPreferences.AddToJson(loaded.LegacyJson));
                        if(profile==null)throw new InvalidDataException("Saved profile could not be decoded.");
                        profile.catalog=catalog;
                        profile.storageCommit=loaded.Commit;
                        loaded.TypedData.ApplyTo(profile);
                        LegacyProfileDecoder.ValidateLoadedV12(profile,catalog);
                        return profile;
                    });
                    var p=state.LoadedProfile;
                    if(p==null)throw new InvalidDataException("Saved profile could not be materialized.");
                    if(schema4)DrivingPreferences.ApplyLoadedValues(p);
                    var loadedReservations=LegacyReservedBuildImport.FromLegacyOwner(p);
                    // ReadState has already validated this exact current-contract graph.
                    // Broad normalization here could silently heal durable state after
                    // the strict migration/load boundary, then persist the altered values.
                    if(!schema4&&path!=loadPath&&!writeBlocked)SqliteStateStore.RecoverBackup(loadPath,path);
                    Status=path==loadPath?"Save database loaded.":"Recovered previous save database.";
                    bool merged=RaceCheckpointStore.Merge(loadPath,p,true,out string warning);if(merged){Status="Save database and latest checkpoint loaded.";MarkSelectedCheckpointDirty();}if(warning!=null){Status+=" "+warning;MarkSelectedCheckpointDirty();}
                    bool recoveredRun=recoverInterrupted&&!writeBlocked&&RunPersistence.RecoverInterrupted(p);
                    if(recoveredRun){BindReservedBuildOwner(p,loadSlot,loadPath,loadEpoch,p.storageCommit,loadedReservations);bool saved=TrySave(p);Status=saved?"Recovered interrupted run; wear/fuel retained without rewards.":"Interrupted resources retained in memory; "+Status;InvalidateOwnerProof();}
                    else if(!merged&&warning==null)RegisterValidatedOwner(p,loadSlot,loadPath,loadEpoch,state.OwnerReceipt);
                    if(!recoveredRun)BindReservedBuildOwner(p,loadSlot,loadPath,loadEpoch,p.storageCommit,loadedReservations);
                    return p;
                }
                catch(Exception error)
                {
                    Debug.LogWarning("Could not read "+path+": "+error.Message);
                    if(error is NotSupportedException)
                    {
                        writeBlocked=true;
                        if(schema4){Status=error.Message;break;}
                    }
                }
            }
            if(schema4 ? SqliteStateStore.HasSelectedSaveFamily(loadPath) :
                File.Exists(loadPath)&&!SqliteStateStore.CanInitialize(loadPath)||File.Exists(loadPath+".bak"))writeBlocked=true;
            if(!schema4&&!writeBlocked&&slot=="slot-1"&&(File.Exists(LegacyFilePath)||File.Exists(LegacyFilePath+".bak"))){
                try{return ImportLegacy(catalog,recoverInterrupted);}catch(Exception error){writeBlocked=true;Status="Legacy import failed; originals preserved: "+error.Message;Debug.LogWarning(Status);}
            }
            var fresh=PlayerProfile.NewGame(now);
            if(schema4&&!writeBlocked&&File.Exists(DrivingPreferences.FilePath))DrivingPreferences.ApplyLoadedValues(fresh);
            MechanicsOwnership.Ensure(fresh,catalog);
            if(writeBlocked){Status=Status??"Save could not be recovered; originals preserved and writes blocked.";InvalidateForFailedLoad();ClearReservedBuildOwner();return fresh;}
            // Preferences are shared across slots and are independent from starting progression.
            if(!schema4&&File.Exists(DrivingPreferences.FilePath))fresh=JsonUtility.FromJson<PlayerProfile>(DrivingPreferences.AddToJson(JsonUtility.ToJson(fresh)));
            fresh.catalog=catalog;if(!TrySave(fresh)){Status="New game retained in memory; "+Status;InvalidateForFailedLoad();ClearReservedBuildOwner();}else Status="New save database created.";return fresh;
        }
        static PlayerProfile ImportLegacy(MechanicalCatalog catalog,bool recoverInterrupted)
        {
            string folder=FilePath+".import";Directory.CreateDirectory(folder);string source=Path.Combine(folder,"profile-v1.json");
            foreach(string suffix in new[]{"",".bak",".run",".run.bak"}){string old=LegacyFilePath+suffix;if(File.Exists(old)){string original=old+".pre-sqlite";if(!File.Exists(original))File.Copy(old,original);File.Copy(old,source+suffix,true);}}
            PlayerProfile imported;try{LegacyProfileStore.OverridePath=source;imported=LegacyProfileStore.Load(recoverInterrupted);if(LegacyProfileStore.WritesBlocked)throw new NotSupportedException("Legacy source has an unsupported version or cannot be recovered.");}finally{LegacyProfileStore.OverridePath=null;}
            imported.catalog=catalog;DrivingPreferences.Ensure(imported);imported.preparedReservedBuildImport=LegacyReservedBuildImport.FromLegacyOwner(imported);if(!TrySave(imported))throw new IOException(Status);Status="Legacy save imported into SQLite; originals retained.";return imported;
        }
        internal static bool TrySavePreferences(PlayerProfile profile,out string error){try{DrivingPreferences.SaveIfChanged(profile);error=null;return true;}catch(Exception e){error=e.Message;return false;}}
        public static void Flush(){RaceCheckpointStore.Drain();SqliteStateStore.DrainBackups();}
        public static void Save(PlayerProfile profile){if(!TrySave(profile))Debug.LogError(Status);}
        public static bool TrySave(PlayerProfile profile)=>TrySaveCore(profile,profile,false);
        internal static bool TrySaveValidated(PlayerProfile profile)=>TrySaveCore(profile,profile,true);
        internal static bool TrySaveSelected(PlayerProfile source,PlayerProfile candidate,bool validated)=>TrySaveCore(source,candidate,validated);
        static bool TrySaveCore(PlayerProfile source,PlayerProfile profile,bool validated,bool completingArchive=false)
        {
            if(PreferenceWriteLease.IsHeld){Status=PreferenceWriteLease.BusyMessage;return false;}
            if(!CanBeginLegacyWrite())return false;
            if(profile==null)return false;
            if(LegacyFixture){bool ok=validated?LegacyProfileStore.TrySaveValidated(profile):LegacyProfileStore.TrySave(profile);Status=LegacyProfileStore.Status;if(ok)PublishLegacyReservedBuildOwner(source,profile);return ok;}
            if(!TryAcquireSelectedStorage(out string storageError)){Status=storageError;return false;}
            string saveSlot,savePath;long saveEpoch;CaptureSelectedContext(out saveSlot,out savePath,out saveEpoch);
            bool schema4=SelectedUsesSchema4(savePath);
            RaceCheckpointStore.Drain();try{
                if(writeBlocked||schema4&&!completingArchive&&HasInterruptedIncompatibleReset(savePath))
                    throw new InvalidDataException("Save writes blocked; existing database preserved.");
                long start=System.Diagnostics.Stopwatch.GetTimestamp();if(!validated)MechanicsOwnership.Ensure(profile,profile.catalog??MechanicsTransactions.Catalog());
                var preparedReservations=PrepareReservedBuildPublication(source,profile,saveSlot,savePath,saveEpoch);
                string warning;RaceCheckpointStore.Merge(savePath,profile,false,out warning);DrivingPreferences.Ensure(profile);SqliteStateStore.Prepare();
                var snapshot=schema4?CaptureSelectedSave(profile,Application.version):SqliteStateStore.LegacyCaptureManaged(profile,Application.version,null);
                try{SaveMeasurement?.Invoke("database capture + validation",Elapsed(start));}catch(Exception){}
                start=System.Diagnostics.Stopwatch.GetTimestamp();Task.Run(()=>WriteSelected(savePath,snapshot,schema4)).GetAwaiter().GetResult();
                try{SaveMeasurement?.Invoke("database transaction + durability",Elapsed(start));}catch(Exception){}
                profile.storageCommit=snapshot.committed;
                bool retired=true;string retireError=null;try{RaceCheckpointStore.Retire(savePath,false);}catch(Exception error){retired=false;retireError=error.Message;}
                if(retired){Status="Saved.";MarkSelectedCheckpointVerifiedClean();if(snapshot.OwnerReceipt!=null&&profile.revision==snapshot.typedData.Economy.Revision&&TypedCaptureMatches(profile,snapshot.typedData))RegisterValidatedOwner(profile,saveSlot,savePath,saveEpoch,snapshot.OwnerReceipt);else InvalidateOwnerProof();}
                else{Status="Save committed; checkpoint retirement needs recovery: "+retireError;MarkSelectedCheckpointDirty();}
                if(preparedReservations.MatchesJobs(profile))PublishReservedBuildContext(preparedReservations,profile.storageCommit);
                else{ClearReservedBuildOwner();InvalidateOwnerProof();}
                return true;
            }catch(Exception error){InvalidateOwnerProof();Status="SAVE FAILED: "+error.Message;return false;}
        }
        static double Elapsed(long stamp)=>(System.Diagnostics.Stopwatch.GetTimestamp()-stamp)*1000.0/System.Diagnostics.Stopwatch.Frequency;
        public static bool TryCheckpoint(PlayerProfile profile,RunCheckpoint checkpoint,out string error){if(!CanUseCheckpoint()){error="A typed save operation is still retained.";return false;}if(LegacyFixture)return LegacyProfileStore.TryCheckpoint(profile,checkpoint,out error);if(writeBlocked){error="Save writes blocked; original preserved.";return false;}bool queued=RaceCheckpointStore.TryQueue(FilePath,profile,checkpoint,out error);if(queued)MarkSelectedCheckpointDirty();return queued;}
        public static bool TryReset(PlayerProfile current,out PlayerProfile committed)
        {
            if(PreferenceWriteLease.IsHeld){committed=current;Status=PreferenceWriteLease.BusyMessage;return false;}
            if(!CanBeginLegacyWrite()){committed=current;Status="A typed save operation is still retained.";return false;}
            InvalidateOwnerProof();
            if(LegacyFixture){bool ok=LegacyProfileStore.TryReset(current,out committed);Status=LegacyProfileStore.Status;if(ok)BindReservedBuildOwner(committed,slot,FilePath,selectionEpoch,committed.storageCommit,ReservedBuildContext.FromImportedResults(null));return ok;}
            if(!TryAcquireSelectedStorage(out string storageError)){Status=storageError;committed=current;return false;}
            string resetSlot,resetPath;long resetEpoch;CaptureSelectedContext(out resetSlot,out resetPath,out resetEpoch);
            bool schema4=SelectedUsesSchema4(resetPath);
            RaceCheckpointStore.Drain();SqliteStateStore.DrainBackups();committed=current;try{if(writeBlocked)throw new InvalidDataException("Save writes are blocked.");var fresh=current.RestartKeepingPreferences(DragLab.Domain.RuntimeEntropy.UtcNow.Ticks);fresh.storageCommit=current.storageCommit;MechanicsOwnership.Ensure(fresh,current.catalog??MechanicsTransactions.Catalog());SqliteStateStore.Prepare();var snapshot=schema4?CaptureSelectedSave(fresh,Application.version):SqliteStateStore.LegacyCaptureManaged(fresh,Application.version,null);var reserved=PrepareReservedBuildPublication(current,fresh,resetSlot,resetPath,resetEpoch);Task.Run(()=>WriteSelected(resetPath,snapshot,schema4,true)).GetAwaiter().GetResult();fresh.storageCommit=snapshot.committed;committed=fresh;bool retired=true;string retireError=null;try{RaceCheckpointStore.Retire(resetPath,false);}catch(Exception error){retired=false;retireError=error.Message;}if(retired){MarkSelectedCheckpointVerifiedClean();Status="Game reset. Settings preserved.";if(snapshot.OwnerReceipt!=null)RegisterValidatedOwner(fresh,resetSlot,resetPath,resetEpoch,snapshot.OwnerReceipt);}else{MarkSelectedCheckpointDirty();InvalidateOwnerProof();Status="Reset committed; checkpoint retirement needs recovery: "+retireError;}PublishReservedBuildContext(reserved,fresh.storageCommit);return true;}catch(Exception error){InvalidateOwnerProof();Status="RESET FAILED: "+error.Message;return false;}
        }
    }
}
