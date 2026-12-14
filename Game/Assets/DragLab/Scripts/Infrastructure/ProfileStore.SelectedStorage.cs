using System;
using System.IO;
using DragLab.Domain;

namespace DragLab.Infrastructure
{
    public static partial class ProfileStore
    {
        internal const string CurrentSaveSuffix = ".v4.sqlite3";
        internal const string SelectedStorageLeaseName = ".draglab-storage-v4.lease";
        internal const string IncompatibleResetMarker = ".incompatible-reset";
        static SqliteNative selectedStorageLease;
        static string selectedStorageDirectory;

        internal static bool SelectedUsesSchema4(string path) => path.EndsWith(CurrentSaveSuffix, StringComparison.OrdinalIgnoreCase);

        static bool HasInterruptedIncompatibleReset(string path) => File.Exists(path + IncompatibleResetMarker);

        // All current-format slots in a directory share a preferences authority.
        // Hold an OS-backed SQLite lock outside the save files for the lifetime
        // of that selection. Replacing a corrupt primary cannot release it.
        internal static bool TryAcquireSelectedStorage(out string error)
        {
            error = null;
            string path = FilePath;
            if (!SelectedUsesSchema4(path)) return true;
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (selectedStorageLease != null && directory == selectedStorageDirectory) return true;
            if (selectedStorageLease != null)
                throw new InvalidOperationException("Release the previous storage selection before opening a new save directory.");

            SqliteNative candidate = null;
            try
            {
                Directory.CreateDirectory(directory);
                candidate = new SqliteNative(Path.Combine(directory, SelectedStorageLeaseName));
                candidate.Exec("BEGIN EXCLUSIVE");
                selectedStorageLease = candidate;
                selectedStorageDirectory = directory;
                return true;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                candidate?.Dispose();
                error = "Could not open the save directory. Close other instances using it and retry. " + exception.Message;
                return false;
            }
        }

        static void WriteSelected(string path, SqliteStateStore.Snapshot snapshot, bool schema4, bool reset = false)
        {
            if (schema4) SqliteStateStore.WriteSelectedSchema4(path, snapshot, reset);
            else SqliteStateStore.WriteLegacy(path, snapshot, reset);
        }

        static SqliteStateStore.Snapshot CaptureSelectedSave(PlayerProfile profile, string build, SqliteStateStore.SaveTrace trace = null)
        {
            SqliteStateStore.PrepareSelectedSchema7();
            return SqliteStateStore.CaptureSchema4Legacy(profile, build, trace, SqliteStateStore.CurrentSelectedSchemaVersion);
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        static void RegisterSelectedStorageRelease()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ReleaseSelectedStorageForVerificationChange;
        }

        static void ReleaseSelectedStorageForVerificationChange()
        {
            if (selectedStorageLease == null) return;
            RaceCheckpointStore.Drain();
            SqliteStateStore.DrainBackups();
            selectedStorageLease.Dispose();
            selectedStorageLease = null;
            selectedStorageDirectory = null;
        }
#endif
    }
}
