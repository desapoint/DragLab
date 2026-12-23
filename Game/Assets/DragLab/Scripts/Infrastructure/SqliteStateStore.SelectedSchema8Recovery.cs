using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        const string SelectedSchema8RecoverySuffix = ".schema-8-recovery";
        const string SelectedSchema8RestoreSuffix = ".schema-8-restore";
        static readonly string[] Schema8RecoveryFamily = { "", "-wal", "-shm", "-journal" };

        // As with handoff, the caller holds the selected slot lease.
        internal static SqliteStateLoadResult RecoverSelectedSchema8(string path, string backup, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected primary path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            if (path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(backup) ||
                !string.Equals(Path.GetFullPath(backup), path + ".bak", StringComparison.Ordinal))
                throw new InvalidDataException("Schema 8 recovery requires the selected primary and its canonical .bak path.");
            RequirePreparedSelectedSchema8();

            lock (gate)
            {
                RequireEstablishedSelectedSchema8(path);
                if (File.Exists(path + SelectedSchema8HandoffSuffix) || File.Exists(path + SelectedSchema7RecoverySuffix) ||
                    File.Exists(path + SelectedSchema7HandoffSuffix) || File.Exists(path + SelectedSchema6HandoffSuffix) ||
                    File.Exists(path + SelectedSchema5HandoffSuffix))
                    throw new InvalidDataException("A competing selected save transition prevents schema 8 recovery.");

                string marker = path + SelectedSchema8RecoverySuffix;
                if (File.Exists(marker)) return ResumeSelectedSchema8Recovery(path, catalog, ReadSchema8RecoveryIntent(marker));

                var originalHashes = Schema8RecoveryFamily.Select(suffix => ReadSchema8RecoveryHash(path + suffix)).ToArray();
                var current = InspectDamagedSchema8Primary(path, catalog);
                var candidate = InspectSchema8HandoffArtifact(path + ".bak", catalog, SelectedSchema8Version);
                if (candidate.Identity.Generation == current.Generation && candidate.Identity.Commit == current.Commit)
                {
                    if (!SameIdentity(current.Identity, candidate.Identity) ||
                        current.Save == null && current.PendingDigest != candidate.PendingDigest)
                        throw new NotSupportedException("The selected save and backup diverge at the same committed revision.");
                }
                if (current.Save != null)
                {
                    // A readable pre-reset owner is stale when the committed floor
                    // has advanced. Only a later authenticated reset can replace it.
                    if (current.Identity.Generation >= ReadSelectedResetMarker(path))
                    {
                        RequireSchema8RecoveryFloor(path, current.Identity);
                        return current.Save;
                    }
                    if (candidate.Identity.Commit <= current.Identity.Commit)
                        throw new NotSupportedException("Reset backup does not advance the pre-reset commit.");
                }
                RequireSchema8RecoveryFloor(path, candidate.Identity);
                if (candidate.Identity.Generation < current.Generation || candidate.Identity.Generation == current.Generation &&
                    (!current.Commit.HasValue || candidate.Identity.Commit < current.Commit.Value))
                    throw new NotSupportedException("Schema 8 recovery refuses an older committed backup.");

                var intent = new Schema8RecoveryIntent(Guid.NewGuid().ToString("N"), candidate.Identity, candidate.PendingDigest, originalHashes);
                VerifySchema8RecoveryFamily(path, intent, published: false);
                AtomicText(marker, EncodeSchema8RecoveryIntent(intent));
                FailureInjection?.Invoke("selected-schema8:recovery-intent-durable");
                return ResumeSelectedSchema8Recovery(path, catalog, intent);
            }
        }

        static (SqliteStateLoadResult Save, HandoffIdentity Identity, string PendingDigest, long? Generation, long? Commit)
            InspectDamagedSchema8Primary(string path, MechanicalCatalog catalog)
        {
            if (!IsDatabase(path))
            {
                CheckSchema8RecoveryHeader(path, sqliteMagic: false);
                return default;
            }
            HandoffIdentity identity = null;
            string pending = null;
            long? generation = null, commit = null;
            try
            {
                return InspectSchema8Primary(path, db =>
                {
                    if (ReadSchema8HandoffVersion(db) != SelectedSchema8Version)
                        throw new NotSupportedException("Schema 8 recovery refuses a predecessor primary.");
                    // Keep readable clocks even when the rest of the metadata is damaged.
                    generation = ReadSchema8RecoveryClock(db, "reset_generation");
                    commit = ReadSchema8RecoveryClock(db, "commit_id");
                    if (!generation.HasValue || !commit.HasValue)
                        throw new NotSupportedException("Schema 8 recovery cannot establish the primary's committed revision.");
                    ValidateSelectedLogicalContract(db);
                    identity = ReadSelectedMetadataIdentity(db);
                    pending = Schema8PendingDigest(db);
                    var save = ReadSelectedSchema8InTransaction(db, catalog);
                    if (save.LoadedProfile == null) throw new InvalidDataException("Schema 8 primary has no committed profile.");
                    return (save, Identity(save, path, db), pending, generation, commit);
                });
            }
            catch (SqliteNative.DatabaseCorruptionException)
            {
                // Native corruption may prevent even PRAGMA reads. A recognizable
                // foreign or older/newer header still fences this primary.
                if (generation == null) CheckSchema8RecoveryHeader(path, sqliteMagic: true);
            }
            catch (InvalidDataException)
            {
                // The authenticated backup can replace damaged rows only if
                // the readable owner and pending work still agree.
            }
            return (null, identity, pending, generation, commit);
        }

        static long? ReadSchema8RecoveryClock(SqliteNative database, string name) =>
            long.TryParse(Meta(database, name), NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value >= 0
                ? value : (long?)null;

        static void CheckSchema8RecoveryHeader(string path, bool sqliteMagic)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new BinaryReader(stream);
                stream.Position = 60;
                byte[] header = reader.ReadBytes(12);
                if (header.Length != 12) return;
                int application = Schema8HeaderInteger(header, 8);
                int version = Schema8HeaderInteger(header, 0);
                if (sqliteMagic && application != ApplicationId || application == ApplicationId && version != SelectedSchema8Version)
                    throw new NotSupportedException("Schema 8 recovery refuses a damaged header from another format.");
            }
            catch (FileNotFoundException) when (!sqliteMagic) { }
        }

        static int Schema8HeaderInteger(byte[] bytes, int offset) => bytes[offset] << 24 | bytes[offset + 1] << 16 |
            bytes[offset + 2] << 8 | bytes[offset + 3];

        static void RequireSchema8RecoveryFloor(string path, HandoffIdentity identity)
        {
            long floor = ReadSelectedResetMarker(path);
            long[] reset;
            try { reset = ResetIntent(path); }
            catch (Exception error) when (error is FormatException || error is OverflowException)
            { throw new InvalidDataException("The selected reset intent is malformed.", error); }
            if (reset != null)
            {
                if (reset.Length != 2 || reset[0] <= 0 || reset[1] < 0)
                    throw new InvalidDataException("The selected reset intent is malformed.");
                floor = Math.Max(floor, reset[0]);
                if (identity.Commit <= reset[1])
                    throw new NotSupportedException("Schema 8 recovery cannot prove a commit newer than the pending reset's source.");
            }
            if (identity.Generation < floor)
                throw new NotSupportedException("Schema 8 recovery cannot cross the committed reset floor or a pending reset.");
        }

        sealed class Schema8RecoveryIntent
        {
            internal readonly string Token, PendingDigest;
            internal readonly HandoffIdentity Target;
            internal readonly string[] OriginalHashes;

            internal Schema8RecoveryIntent(string token, HandoffIdentity target, string pendingDigest, string[] originalHashes)
            { Token = token; Target = target; PendingDigest = pendingDigest; OriginalHashes = originalHashes; }
        }

        static string EncodeSchema8RecoveryIntent(Schema8RecoveryIntent intent)
        {
            string target = Convert.ToBase64String(Encoding.UTF8.GetBytes(EncodeHandoff(intent.Target, intent.Target)));
            string body = string.Join("|", "S10C8R1", intent.Token, target, intent.PendingDigest, string.Join("|", intent.OriginalHashes));
            return body + "|" + Hash(body);
        }

        static Schema8RecoveryIntent ReadSchema8RecoveryIntent(string path)
        {
            if (new FileInfo(path).Length > 8192) throw new InvalidDataException("Schema 8 recovery intent is oversized.");
            var fields = File.ReadAllText(path, Encoding.UTF8).Split('|');
            if (fields.Length != 9 || fields[0] != "S10C8R1" || !Guid.TryParseExact(fields[1], "N", out _) ||
                Hash(string.Join("|", fields.Take(8))) != fields[8] || !IsSha256Base64(fields[3]))
                throw new InvalidDataException("Schema 8 recovery intent is malformed.");
            string[] hashes = fields.Skip(4).Take(Schema8RecoveryFamily.Length).ToArray();
            if (hashes.Any(hash => hash != "absent" && !IsSha256Base64(hash)))
                throw new InvalidDataException("Schema 8 recovery intent has invalid file hashes.");
            try
            {
                var target = DecodeHandoff(Encoding.UTF8.GetString(Convert.FromBase64String(fields[2]))).Item2;
                return new Schema8RecoveryIntent(fields[1], target, fields[3], hashes);
            }
            catch (Exception error) when (error is FormatException || error is OverflowException)
            { throw new InvalidDataException("Schema 8 recovery target identity is malformed.", error); }
        }

        static SqliteStateLoadResult ResumeSelectedSchema8Recovery(string path, MechanicalCatalog catalog, Schema8RecoveryIntent intent)
        {
            string backup = path + ".bak";
            VerifySchema8HandoffArtifact(backup, catalog, SelectedSchema8Version, intent.Target, intent.PendingDigest);
            RequireSchema8RecoveryFloor(path, intent.Target);
            string archive = path + ".corrupt-" + intent.Token;
            bool mainArchived = ReadSchema8RecoveryHash(archive) != "absent";
            bool published = (mainArchived || intent.OriginalHashes[0] == "absent") && ReadSchema8RecoveryHash(path) != "absent";
            VerifySchema8RecoveryFamily(path, intent, published);
            if (!published)
            {
                string stage = path + SelectedSchema8RestoreSuffix;
                try
                {
                    CopySelfContained(backup, stage);
                    VerifySchema8HandoffArtifact(stage, catalog, SelectedSchema8Version, intent.Target, intent.PendingDigest);
                    for (int i = 1; i < Schema8RecoveryFamily.Length; i++)
                    {
                        string suffix = Schema8RecoveryFamily[i];
                        if (intent.OriginalHashes[i] != "absent" && ReadSchema8RecoveryHash(archive + suffix) == "absent")
                            File.Move(path + suffix, archive + suffix);
                    }
                    FailureInjection?.Invoke("recovery-sidecars-archived");
                    VerifySchema8RecoveryFamily(path, intent, published: false);
                    RequireSchema8RecoveryFloor(path, intent.Target);
                    if (!mainArchived && intent.OriginalHashes[0] != "absent") File.Move(path, archive);
                    FailureInjection?.Invoke("recovery-main-archived");
                    VerifySchema8RecoveryFamily(path, intent, published: false, requireArchivedFamily: true);
                    RequireSchema8RecoveryFloor(path, intent.Target);
                    File.Move(stage, path);
                    FailureInjection?.Invoke("candidate-restored");
                }
                finally { DeleteFamily(stage); }
            }

            FailureInjection?.Invoke("recovery-before-retire");
            VerifySchema8RecoveryFamily(path, intent, published: true);
            var restored = InspectSchema8HandoffArtifact(path, catalog, SelectedSchema8Version);
            RequireSchema8HandoffMatch(intent.Target, intent.PendingDigest, restored.Identity, restored.PendingDigest);
            RequireSchema8RecoveryFloor(path, intent.Target);
            File.Delete(path + SelectedSchema8RecoverySuffix);
            return restored.Save;
        }

        static void VerifySchema8RecoveryFamily(string path, Schema8RecoveryIntent intent, bool published, bool requireArchivedFamily = false)
        {
            for (int i = 0; i < Schema8RecoveryFamily.Length; i++)
            {
                string suffix = Schema8RecoveryFamily[i];
                string expected = intent.OriginalHashes[i];
                string live = ReadSchema8RecoveryHash(path + suffix);
                string archived = ReadSchema8RecoveryHash(path + ".corrupt-" + intent.Token + suffix);
                bool matches;
                if (i == 0 && published)
                    matches = archived == expected && live != "absent";
                else
                    matches = live == "absent" && archived == expected ||
                        !published && !requireArchivedFamily && archived == "absent" && live == expected;
                if (!matches)
                    throw new NotSupportedException("The original schema 8 save family changed during recovery.");
            }
        }

        static string ReadSchema8RecoveryHash(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var hash = SHA256.Create();
                return Convert.ToBase64String(hash.ComputeHash(stream));
            }
            catch (FileNotFoundException) { return "absent"; }
            catch (DirectoryNotFoundException) { return "absent"; }
        }
    }
}
