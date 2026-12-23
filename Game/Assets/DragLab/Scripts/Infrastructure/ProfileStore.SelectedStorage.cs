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

        // A paired, isolated development fixture is the only opt-in until the
        // packaged command gates pass. The normal selected slot stays on schema 7.
        internal static bool Schema8Verification
        {
            get
            {
#if UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD && !UNITY_EDITOR
                var args = Environment.GetCommandLineArgs();
                if (!UnityEngine.Debug.isDebugBuild || Array.IndexOf(args, "--draglab-verify-schema8") < 0) return false;
                int selected = Array.IndexOf(args, "--draglab-verify-current-save");
                int fixture = Array.IndexOf(args, "--draglab-verify");
                if (selected < 0 || fixture < 0 || selected + 1 >= args.Length || fixture + 1 >= args.Length ||
                    Array.IndexOf(args, "--draglab-native-menu-verify") < 0)
                    throw new InvalidOperationException("Schema 8 verification requires an isolated native fixture.");
                string root = Path.GetFullPath(args[selected + 1]);
                if (!string.Equals(root, Path.GetFullPath(args[fixture + 1]), StringComparison.OrdinalIgnoreCase) ||
                    !Path.GetFileName(root).StartsWith("s10c-schema8-", StringComparison.Ordinal) ||
                    !string.Equals(Path.GetFileName(Path.GetDirectoryName(root)), "player-fixtures", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetDirectoryName(FilePath), root, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(root, Path.GetFullPath(UnityEngine.Application.persistentDataPath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Schema 8 verification must use matching disposable fixture paths.");
                return true;
#else
                return false;
#endif
            }
        }

        internal static int SelectedFormat => Schema8Verification
            ? SqliteStateStore.SelectedSchema8Version : SqliteStateStore.CurrentSelectedSchemaVersion;

        static void PrepareSelectedStorage()
        {
            if (Schema8Verification) SqliteStateStore.PrepareSelectedSchema8();
            else SqliteStateStore.PrepareSelectedSchema7();
        }

        static SqliteStateStore.Snapshot CaptureSelectedSave(PlayerProfile profile, string build, SqliteStateStore.SaveTrace trace = null)
        {
            PrepareSelectedStorage();
            return SqliteStateStore.CaptureSchema4Legacy(profile, build, trace, SelectedFormat);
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
