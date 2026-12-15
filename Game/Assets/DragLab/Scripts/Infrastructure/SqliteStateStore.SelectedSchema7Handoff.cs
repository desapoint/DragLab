using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal static partial class SqliteStateStore
    {
        internal const string SelectedSchema7HandoffSuffix = ".schema-7-handoff";
        internal const string SelectedSchema7CandidateSuffix = ".schema-7-candidate";
        internal const string SelectedSchema7RecoverySuffix = ".schema-7-recovery";

        // ProfileStore holds the selected slot lease. Inspect the SQLite header
        // read-only before any writer can checkpoint an incompatible save's WAL.
        internal static SqliteStateLoadResult LoadSelectedSchema7(string primary, string backup, MechanicalCatalog catalog,
            out bool recoveredBackup)
        {
            primary = Path.GetFullPath(primary);
            if (!string.Equals(Path.GetFullPath(backup), primary + ".bak", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Selected recovery must use the canonical .bak path.");
            RequirePreparedSelectedSchema7();
            recoveredBackup = false;
            lock (gate)
            {
                RequireBeforeSelectedSchema8(primary);
                if (File.Exists(primary + SelectedSchema7RecoverySuffix))
                {
                    recoveredBackup = true;
                    ResumeSelectedSchema7Recovery(primary, catalog);
                    return ReadSelectedSchema7Primary(primary, catalog);
                }
                if (File.Exists(primary + SelectedSchema7HandoffSuffix))
                {
                    InstallSelectedSchema7(primary, catalog);
                    return ReadSelectedSchema7Primary(primary, catalog);
                }

                bool established = SelectedAuthorityFloor(primary) == SelectedSchema7Version;
                if (!IsDatabase(primary))
                {
                    recoveredBackup = true;
                    if (established) RecoverSelectedSchema7(primary, backup, catalog);
                    else
                    {
                        RecoverSelectedSchema4(primary, backup, catalog);
                        InstallSelectedSchema7(primary, catalog);
                    }
                    return ReadSelectedSchema7Primary(primary, catalog);
                }

                int version;
                try
                {
                    using var header = new SqliteNative(primary, true, create: false);
                    ClassifySelectedSchema4Pragmas(header, allowSchema7: true);
                    version = int.Parse(header.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
                }
                catch (SqliteNative.DatabaseCorruptionException) when (!established && File.Exists(backup))
                {
                    RejectFutureSelectedSchema7Backup(primary);
                    RecoverSelectedSchema4(primary, backup, catalog);
                    InstallSelectedSchema7(primary, catalog);
                    recoveredBackup = true;
                    return ReadSelectedSchema7Primary(primary, catalog);
                }
                if (version == SelectedSchema7Version)
                {
                    if (HasSelectedMigrationHandoff(primary))
                        throw new InvalidDataException("A predecessor migration has not finished.");
                    if (established) RequireEstablishedSelectedSchema7(primary);
                    try { return ReadSelectedSchema7Primary(primary, catalog); }
                    catch (Exception error) when (established && File.Exists(backup) && IsSelectedSchema7RowDamage(error))
                    {
                        recoveredBackup = true;
                        RecoverSelectedSchema7(primary, backup, catalog);
                        return ReadSelectedSchema7Primary(primary, catalog);
                    }
                }
                if (established)
                {
                    RequireEstablishedSelectedSchema7(primary);
                    recoveredBackup = true;
                    InstallSelectedSchema7(primary, catalog);
                    return ReadSelectedSchema7Primary(primary, catalog);
                }

                // Verify the predecessor before creating any schema-7 handoff artifacts.
                // A damaged predecessor can still use its previously supported recovery.
                RejectFutureSelectedSchema7Backup(primary);
                try { ReadSelectedSchema4(primary, catalog); }
                catch (Exception error) when ((error is IOException || error is InvalidDataException) && File.Exists(backup))
                {
                    RecoverSelectedSchema4(primary, backup, catalog);
                    recoveredBackup = true;
                }
                InstallSelectedSchema7(primary, catalog);
                return ReadSelectedSchema7Primary(primary, catalog);
            }
        }

        static bool IsSelectedSchema7RowDamage(Exception error) =>
            error is InvalidDataException || error is SqliteNative.DatabaseCorruptionException;

        /// <summary>
        /// Upgrades an authenticated schema-6 selected save or resumes publication.
        /// </summary>
        internal static SqliteStateLoadResult InstallSelectedSchema7(string path, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A selected save path is required.", nameof(path));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            path = Path.GetFullPath(path);
            RequirePreparedSelectedSchema7();
            lock (gate)
            {
                RequireBeforeSelectedSchema8(path);
                if (File.Exists(path + SelectedSchema7RecoverySuffix))
                    return ResumeSelectedSchema7Recovery(path, catalog);
                if (File.Exists(path + SelectedSchema5HandoffSuffix) || File.Exists(path + SelectedSchema6HandoffSuffix))
                    throw new NotSupportedException("Finish the selected schema 5 or schema 6 handoff before installing schema 7.");
                ResumeSelectedSchema7Handoff(path, catalog);
                if (!File.Exists(path)) throw new FileNotFoundException("Selected schema 6 primary is missing.", path);
                int version = SelectedSchema7SourceVersion(path);
                if (version == SelectedSchema7Version)
                {
                    var current = ReadSelectedSchema7(path, catalog);
                    RecordSelectedSchema7Authority(path);
                    return current;
                }
                if (version != SelectedSchema6Version)
                    throw new NotSupportedException("Only the authenticated schema 6 predecessor can be upgraded to schema 7.");
                if (File.Exists(path + SelectedSchema7AuthoritySuffix))
                {
                    if (TryRestoreNewerSelectedSchema7Backup(path, catalog)) return ReadSelectedSchema7(path, catalog);
                    throw new NotSupportedException("An older primary cannot replace this established schema 7 save.");
                }
                RejectFutureSelectedSchema7Backup(path);
                ReconcileSelectedSchema7Reset(path, catalog);
                BeginSelectedSchema7Handoff(path, catalog);
                ResumeSelectedSchema7Handoff(path, catalog);
                return ReadSelectedSchema7(path, catalog);
            }
        }

        /// <summary>
        /// Explicitly restores a missing or damaged established schema-7 primary
        /// from its canonical authenticated recovery copy.
        /// </summary>
        internal static SqliteStateLoadResult RecoverSelectedSchema7(string primary, string backup, MechanicalCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(primary)) throw new ArgumentException("A selected primary path is required.", nameof(primary));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            primary = Path.GetFullPath(primary);
            backup = string.IsNullOrWhiteSpace(backup) ? primary + ".bak" : Path.GetFullPath(backup);
            if (!string.Equals(backup, primary + ".bak", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Schema 7 recovery must use the canonical .bak path.");
            RequirePreparedSelectedSchema7();

            lock (gate)
            {
                RequireBeforeSelectedSchema8(primary);
                RequireEstablishedSelectedSchema7(primary);
                if (File.Exists(primary + SelectedSchema7RecoverySuffix))
                    return ResumeSelectedSchema7Recovery(primary, catalog);
                if (HasSelectedMigrationHandoff(primary))
                    throw new InvalidDataException("Finish the selected schema migration before schema 7 recovery.");

                long resetFloor = Math.Max(ReadSelectedResetMarker(primary), ResetFloor(primary));
                HandoffIdentity damagedPrimaryIdentity = null;
                if (File.Exists(primary))
                {
                    if (IsDatabase(primary))
                    {
                        using (var db = new SqliteNative(primary, true, create: false))
                        {
                            db.Exec("BEGIN");
                            try
                            {
                                ClassifySelectedSchema4Pragmas(db, allowSchema7: true);
                                if (db.Scalar("PRAGMA user_version") != SelectedSchema7Version.ToString(CultureInfo.InvariantCulture))
                                    throw new NotSupportedException("Schema 7 recovery refuses an older-format primary.");
                                if (VerifySelectedAuthorityIdentity(db, allowSchema7: true) != SelectedSchema7Version)
                                    throw new InvalidDataException("Selected primary has an invalid schema 7 identity.");
                                damagedPrimaryIdentity = ReadSelectedMetadataIdentity(db);
                                try
                                {
                                    if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
                                    if (damagedPrimaryIdentity.Generation >= resetFloor)
                                    {
                                        var current = ReadSelectedSchema7InTransaction(db, catalog);
                                        db.Exec("COMMIT");
                                        return current;
                                    }
                                }
                                catch (Exception error) when (IsSelectedSchema7RowDamage(error))
                                {
                                    // Verified metadata still fences the recovery copy when rows are damaged.
                                }
                            }
                            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
                        }
                    }
                    // A non-SQLite header is treated as a damaged primary. File
                    // open/read errors from IsDatabase are intentionally allowed
                    // to propagate instead of being treated as corruption.
                }

                var recoveredIdentity = VerifyV7Copy(backup, catalog, requireCommittedProfile: true);
                if (recoveredIdentity.Generation < resetFloor)
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                if (damagedPrimaryIdentity != null)
                {
                    if (recoveredIdentity.Generation < damagedPrimaryIdentity.Generation ||
                        recoveredIdentity.Generation == damagedPrimaryIdentity.Generation &&
                        recoveredIdentity.Commit < damagedPrimaryIdentity.Commit)
                        throw new NotSupportedException("Schema 7 recovery copy is older than the damaged primary.");
                    if (recoveredIdentity.Generation == damagedPrimaryIdentity.Generation &&
                        recoveredIdentity.Commit == damagedPrimaryIdentity.Commit &&
                        !SameIdentity(damagedPrimaryIdentity, recoveredIdentity))
                        throw new NotSupportedException("Schema 7 recovery copy differs from the damaged primary at the same commit.");
                }

                BeginSelectedSchema7Recovery(primary, backup, recoveredIdentity, catalog);
                return ResumeSelectedSchema7Recovery(primary, catalog);
            }
        }

        static void RequireEstablishedSelectedSchema7(string primary)
        {
            string authority = primary + SelectedSchema7AuthoritySuffix;
            if (!File.Exists(authority))
                throw new NotSupportedException("Schema 7 recovery requires established schema 7 authority.");
            string value = File.ReadAllText(authority, System.Text.Encoding.UTF8);
            if (value != SelectedSchema7Version.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Selected schema 7 authority marker is invalid.");
        }

        static HandoffIdentity ReadSelectedMetadataIdentity(SqliteNative db)
        {
            long Required(string name)
            {
                string text = Meta(db, name);
                if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value < 0)
                    throw new InvalidDataException("Selected save has invalid ownership metadata.");
                return value;
            }
            string physics = Meta(db, "physics_identity");
            string digest = Meta(db, "records_digest");
            if (string.IsNullOrEmpty(physics) || string.IsNullOrEmpty(digest))
                throw new InvalidDataException("Selected save has incomplete ownership metadata.");
            return new HandoffIdentity(Required("reset_generation"), Required("commit_id"),
                Required("ledger_revision"), Required("content_revision"), physics, digest);
        }

        sealed class SelectedSchema7RecoveryIntent
        {
            internal readonly string Token;
            internal readonly HandoffIdentity Target;
            internal readonly string PrimaryHash;
            internal readonly string[] SidecarHashes;

            internal SelectedSchema7RecoveryIntent(string token, HandoffIdentity target, string primaryHash, string[] sidecarHashes)
            { Token = token; Target = target; PrimaryHash = primaryHash; SidecarHashes = sidecarHashes; }
        }

        static readonly string[] SelectedSchema7RecoverySidecars = { "-wal", "-shm", "-journal" };

        static void BeginSelectedSchema7Recovery(string primary, string backup, HandoffIdentity target, MechanicalCatalog catalog)
        {
            string marker = primary + SelectedSchema7RecoverySuffix;
            if (File.Exists(marker)) throw new InvalidDataException("A selected schema 7 recovery intent is already pending.");
            string stage = primary + ".schema-7-restore";
            try
            {
                var intent = CaptureSelectedSchema7RecoveryIntent(primary, target);
                CopySelfContained(backup, stage);
                RequireSameIdentity(target, VerifyV7Copy(stage, catalog, requireCommittedProfile: true),
                    "Schema 7 recovery stage differs from its authenticated backup.");
                if (target.Generation < Math.Max(ReadSelectedResetMarker(primary), ResetFloor(primary)))
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                VerifySelectedSchema7RecoverySource(primary, intent);
                AtomicText(marker, EncodeSelectedSchema7RecoveryIntent(intent));
                FailureInjection?.Invoke("selected-schema7:recovery-intent-durable");
            }
            finally { DeleteFamily(stage); }
        }

        static SqliteStateLoadResult ResumeSelectedSchema7Recovery(string primary, MechanicalCatalog catalog)
        {
            RequireEstablishedSelectedSchema7(primary);
            if (File.Exists(primary + SelectedSchema5HandoffSuffix) || File.Exists(primary + SelectedSchema6HandoffSuffix) ||
                File.Exists(primary + SelectedSchema7HandoffSuffix))
                throw new InvalidDataException("A competing selected schema migration prevents schema 7 recovery.");

            string marker = primary + SelectedSchema7RecoverySuffix;
            if (!File.Exists(marker)) throw new FileNotFoundException("Selected schema 7 recovery intent is missing.", marker);
            var intent = DecodeSelectedSchema7RecoveryIntent(File.ReadAllText(marker, Encoding.UTF8));
            string backup = primary + ".bak";
            var approved = VerifyV7Copy(backup, catalog, requireCommittedProfile: true);
            RequireSameIdentity(intent.Target, approved, "Selected schema 7 backup changed after recovery was authorized.");
            long resetFloor = Math.Max(ReadSelectedResetMarker(primary), ResetFloor(primary));
            if (approved.Generation < resetFloor)
                throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");

            if ((!string.Equals(HashRawFile(primary), intent.PrimaryHash, StringComparison.Ordinal) ||
                 File.Exists(SelectedSchema7RecoveryArchivePath(primary, intent))) &&
                IsSelectedSchema7RecoveryTargetLive(primary, intent.Target, catalog))
            {
                VerifySelectedSchema7RecoveryArchives(primary, intent, published: true);
                if (approved.Generation < Math.Max(ReadSelectedResetMarker(primary), ResetFloor(primary)))
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                File.Delete(marker);
                FailureInjection?.Invoke("selected-schema7:recovery-intent-retired");
                return ReadSelectedSchema7(primary, catalog);
            }

            VerifySelectedSchema7RecoverySource(primary, intent);
            string stage = primary + ".schema-7-restore";
            try
            {
                CopySelfContained(backup, stage);
                RequireSameIdentity(intent.Target, VerifyV7Copy(stage, catalog, requireCommittedProfile: true),
                    "Schema 7 recovery stage differs from its authenticated backup.");
                if (approved.Generation < Math.Max(ReadSelectedResetMarker(primary), ResetFloor(primary)))
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");

                ArchiveSelectedSchema7RecoverySidecars(primary, intent);
                FailureInjection?.Invoke("selected-schema7:recovery-sidecars-archived");
                VerifySelectedSchema7RecoverySource(primary, intent);
                VerifySelectedSchema7RecoveryArchives(primary, intent, published: false);
                if (approved.Generation < Math.Max(ReadSelectedResetMarker(primary), ResetFloor(primary)))
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");

                string archive = SelectedSchema7RecoveryArchivePath(primary, intent);
                if (intent.PrimaryHash == "absent") File.Move(stage, primary);
                else File.Replace(stage, primary, archive);
                Invalidate();
                FailureInjection?.Invoke("selected-schema7:recovery-primary-published");

                RequireSameIdentity(intent.Target, VerifyV7Copy(primary, catalog, requireCommittedProfile: true),
                    "Published schema 7 primary differs from its approved recovery copy.");
                VerifySelectedSchema7RecoveryArchives(primary, intent, published: true);
                if (approved.Generation < Math.Max(ReadSelectedResetMarker(primary), ResetFloor(primary)))
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                File.Delete(marker);
                FailureInjection?.Invoke("selected-schema7:recovery-intent-retired");
                return ReadSelectedSchema7(primary, catalog);
            }
            finally { DeleteFamily(stage); }
        }

        static SelectedSchema7RecoveryIntent CaptureSelectedSchema7RecoveryIntent(string primary, HandoffIdentity target)
        {
            string token;
            string archive;
            do
            {
                token = Guid.NewGuid().ToString("N");
                archive = primary + ".corrupt-" + token;
            }
            while (File.Exists(archive) || SelectedSchema7RecoverySidecars.Any(suffix => File.Exists(archive + suffix)));

            string[] sidecarHashes = SelectedSchema7RecoverySidecars
                .Select(suffix => suffix == "-shm" ? "ephemeral" : HashRawFile(primary + suffix)).ToArray();
            return new SelectedSchema7RecoveryIntent(token, target, HashRawFile(primary), sidecarHashes);
        }

        static string EncodeSelectedSchema7RecoveryIntent(SelectedSchema7RecoveryIntent intent)
        {
            if (intent == null) throw new ArgumentNullException(nameof(intent));
            string target = Convert.ToBase64String(Encoding.UTF8.GetBytes(EncodeHandoff(intent.Target, intent.Target)));
            string body = string.Join("|", "S07R1", intent.Token, target, intent.PrimaryHash,
                string.Join("|", intent.SidecarHashes));
            return body + "|" + Hash(body);
        }

        static SelectedSchema7RecoveryIntent DecodeSelectedSchema7RecoveryIntent(string text)
        {
            var fields = (text ?? string.Empty).Split('|');
            if (fields.Length != 8 || fields[0] != "S07R1" || !Guid.TryParseExact(fields[1], "N", out _))
                throw new InvalidDataException("Selected schema 7 recovery intent is malformed.");
            string body = string.Join("|", fields.Take(7));
            if (!string.Equals(Hash(body), fields[7], StringComparison.Ordinal))
                throw new InvalidDataException("Selected schema 7 recovery intent checksum is invalid.");
            HandoffIdentity target;
            try
            {
                target = DecodeHandoff(Encoding.UTF8.GetString(Convert.FromBase64String(fields[2]))).Item2;
            }
            catch (Exception error) when (error is FormatException || error is InvalidDataException || error is ArgumentException)
            { throw new InvalidDataException("Selected schema 7 recovery target identity is malformed.", error); }
            if (fields[3] != "absent" && !IsSha256Base64(fields[3]))
                throw new InvalidDataException("Selected schema 7 recovery primary hash is malformed.");
            string[] sidecars = fields.Skip(4).Take(3).ToArray();
            if (sidecars.Length != 3 || sidecars[1] != "ephemeral" ||
                sidecars.Where((value, index) => index != 1).Any(value => value != "absent" && !IsSha256Base64(value)))
                throw new InvalidDataException("Selected schema 7 recovery sidecar hashes are malformed.");
            return new SelectedSchema7RecoveryIntent(fields[1], target, fields[3], sidecars);
        }

        static bool IsSha256Base64(string value)
        {
            try { return Convert.FromBase64String(value).Length == 32; }
            catch (FormatException) { return false; }
        }

        static string HashRawFile(string path)
        {
            if (!File.Exists(path)) return "absent";
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(input));
        }

        static bool IsSelectedSchema7RecoveryTargetLive(string primary, HandoffIdentity target, MechanicalCatalog catalog)
        {
            if (!IsDatabase(primary)) return false;
            using var db = new SqliteNative(primary, true, create: false);
            db.Exec("BEGIN");
            try
            {
                ClassifySelectedSchema4Pragmas(db, allowSchema7: true);
                if (db.Scalar("PRAGMA user_version") != SelectedSchema7Version.ToString(CultureInfo.InvariantCulture))
                    throw new NotSupportedException("Schema 7 recovery retry refuses an older-format primary.");
                if (VerifySelectedAuthorityIdentity(db, allowSchema7: true) != SelectedSchema7Version)
                    throw new InvalidDataException("Selected primary has an invalid schema 7 identity.");
                if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
                try
                {
                    var state = ReadSelectedSchema7InTransaction(db, catalog);
                    return SameIdentity(target, Identity(state, primary, db));
                }
                catch (InvalidDataException) { return false; }
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static void VerifySelectedSchema7RecoverySource(string primary, SelectedSchema7RecoveryIntent intent)
        {
            string rawHash = HashRawFile(primary);
            if (!string.Equals(rawHash, intent.PrimaryHash, StringComparison.Ordinal))
                throw new NotSupportedException("Selected schema 7 recovery primary changed after intent publication.");
        }

        static void ArchiveSelectedSchema7RecoverySidecars(string primary, SelectedSchema7RecoveryIntent intent)
        {
            string archive = SelectedSchema7RecoveryArchivePath(primary, intent);
            for (int i = 0; i < SelectedSchema7RecoverySidecars.Length; i++)
            {
                string source = primary + SelectedSchema7RecoverySidecars[i];
                string destination = archive + SelectedSchema7RecoverySidecars[i];
                string expected = intent.SidecarHashes[i];
                bool hasSource = File.Exists(source), hasArchive = File.Exists(destination);
                if (expected == "absent")
                {
                    if (hasSource || hasArchive) throw new NotSupportedException("Selected schema 7 recovery sidecars changed after intent publication.");
                    continue;
                }
                if (expected == "ephemeral")
                {
                    if (hasSource && hasArchive)
                        throw new NotSupportedException("Selected schema 7 recovery sidecar exists at both its live and archive paths.");
                    if (hasSource) File.Move(source, destination);
                    continue;
                }
                if (hasSource && hasArchive)
                    throw new NotSupportedException("Selected schema 7 recovery sidecar exists at both its live and archive paths.");
                if (hasSource)
                {
                    if (HashRawFile(source) != expected) throw new NotSupportedException("Selected schema 7 recovery sidecar changed after intent publication.");
                    File.Move(source, destination);
                    hasArchive = true;
                }
                if (!hasArchive || HashRawFile(destination) != expected)
                    throw new InvalidDataException("Selected schema 7 recovery sidecar archive is incomplete or changed.");
            }
        }

        static void VerifySelectedSchema7RecoveryArchives(string primary, SelectedSchema7RecoveryIntent intent, bool published)
        {
            string archive = SelectedSchema7RecoveryArchivePath(primary, intent);
            if (intent.PrimaryHash == "absent")
            {
                if (File.Exists(archive)) throw new InvalidDataException("Unexpected primary exists in the schema 7 recovery archive.");
            }
            else if (File.Exists(archive))
            {
                if (!published) throw new InvalidDataException("Schema 7 recovery archive already contains an unpublished primary.");
                if (HashRawFile(archive) != intent.PrimaryHash)
                    throw new InvalidDataException("Archived schema 7 recovery primary differs from its pinned raw identity.");
            }
            else if (published)
                throw new InvalidDataException("Archived original schema 7 primary is missing after recovery publication.");
            else if (!string.Equals(HashRawFile(primary), intent.PrimaryHash, StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected primary state during schema 7 recovery publication.");

            for (int i = 0; i < SelectedSchema7RecoverySidecars.Length; i++)
            {
                string source = primary + SelectedSchema7RecoverySidecars[i];
                string archived = archive + SelectedSchema7RecoverySidecars[i];
                string expected = intent.SidecarHashes[i];
                bool hasSource = File.Exists(source), hasArchive = File.Exists(archived);
                if (published && hasSource)
                    throw new NotSupportedException("Unexpected live sidecar appeared after schema 7 recovery publication.");
                if (!published && hasSource)
                    throw new NotSupportedException("A live sidecar remains during schema 7 recovery publication.");
                if (expected == "absent")
                {
                    if (hasArchive) throw new InvalidDataException("Unexpected sidecar exists in the schema 7 recovery archive.");
                }
                else if (expected == "ephemeral")
                {
                    // The shm file is transient SQLite coordination state. Its
                    // bytes are archived, but its contents are not an identity.
                }
                else if (!hasArchive || HashRawFile(archived) != expected)
                    throw new InvalidDataException("Schema 7 recovery sidecar archive is incomplete or changed.");
            }
        }

        static string SelectedSchema7RecoveryArchivePath(string primary, SelectedSchema7RecoveryIntent intent)
            => primary + ".corrupt-" + intent.Token;

        internal static void ResumeSelectedSchema7Handoff(string path, MechanicalCatalog catalog)
        {
            if (File.Exists(path + SelectedSchema7RecoverySuffix))
                throw new InvalidDataException("A selected schema 7 recovery intent must finish before migration resume.");
            string marker = path + SelectedSchema7HandoffSuffix;
            if (!File.Exists(marker)) return;
            if (File.Exists(path + SelectedSchema5HandoffSuffix) || File.Exists(path + SelectedSchema6HandoffSuffix))
                throw new InvalidDataException("A prior selected-schema handoff must be resolved before schema 7 recovery.");
            var pair = DecodeHandoff(File.ReadAllText(marker, System.Text.Encoding.UTF8));
            var source = pair.Item1;
            var next = pair.Item2;
            RequireSameOwner(source, next, "Schema 7 handoff marker describes different player transactions.");
            HandoffIdentity archivedSource;
            try { archivedSource = VerifyV6Copy(path + ".schema-6.bak", catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException)
            { throw new InvalidDataException("Schema 6 archive does not match the durable schema 7 handoff marker.", error); }
            RequireSameIdentity(source, archivedSource, "Schema 6 archive does not match the durable schema 7 handoff marker.");
            RequireReplaceableSelectedSchema7Backup(path, source, next, catalog);

            string candidate = path + SelectedSchema7CandidateSuffix;
            HandoffIdentity candidateIdentity;
            try { candidateIdentity = VerifyV7Copy(candidate, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException)
            {
                RegenerateSelectedSchema7Candidate(path, candidate, catalog, source, next);
                candidateIdentity = VerifyV7Copy(candidate, catalog);
            }
            RequireSameIdentity(next, candidateIdentity, "Schema 7 candidate no longer matches its durable marker.");

            if (!IsDatabase(path))
            {
                RestoreSelectedSchema7Candidate(path, candidate, catalog, next);
            }
            else
            {
                // Do not treat busy or permission I/O as evidence that the
                // primary is replaceable. Authenticate its marked header first.
                int version = VerifySelectedSchema7MarkedHeader(path, source, next);
                HandoffIdentity current;
                try
                {
                    current = version == SelectedSchema6Version
                        ? Identity(ReadSelectedSchema6(path, catalog), path)
                        : Identity(ReadSelectedSchema7(path, catalog), path);
                }
                catch (InvalidDataException)
                {
                    RestoreSelectedSchema7Candidate(path, candidate, catalog, next);
                    version = SelectedSchema7Version;
                    current = next;
                }

                if (version == SelectedSchema6Version)
                {
                    if (!SameIdentity(source, current)) throw new NotSupportedException("Readable schema 6 primary advanced after handoff preparation.");
                    ApplyMarkedSelectedSchema7(path, catalog, source, next);
                }
                else if (!SameIdentity(next, current))
                    throw new NotSupportedException("Readable schema 7 primary does not match the handoff marker.");
            }

            FinishSelectedSchema7Handoff(path, candidate, catalog, source, next);
        }

        static int SelectedSchema7SourceVersion(string path)
        {
            if (!IsDatabase(path)) throw new InvalidDataException("Selected primary has a damaged SQLite header.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db, allowSchema7: true);
                    string stored = db.Scalar("PRAGMA user_version");
                    int version = VerifySelectedAuthorityIdentity(db, allowSchema7: true);
                    if (version != SelectedSchema6Version && version != SelectedSchema7Version)
                        throw new NotSupportedException("Selected schema 7 installation accepts only schema 6 or schema 7.");
                    if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
                    if (stored != version.ToString(CultureInfo.InvariantCulture))
                        throw new InvalidDataException("Selected save version changed during schema 7 classification.");
                    db.Exec("COMMIT");
                    return version;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static void ReconcileSelectedSchema7Reset(string path, MechanicalCatalog catalog)
        {
            if (!File.Exists(path + ".reset-intent")) return;
            using var db = new SqliteNative(path, create: false);
            db.Exec("BEGIN IMMEDIATE");
            try
            {
                var state = ReadSelectedSchema6InTransaction(db, catalog);
                ResolveResetIntent(path, state.Generation, state.Commit);
                if (state.Generation < ResetFloor(path)) throw new InvalidDataException("Schema 6 primary predates the committed reset floor.");
                db.Exec("COMMIT");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static SqliteStateLoadResult ReadSelectedSchema6InTransaction(SqliteNative db, MechanicalCatalog catalog)
        {
            if (VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version)
                throw new NotSupportedException("Schema 7 migration requires the exact schema 6 source.");
            if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
            return ReadSelectedAuthoritySnapshot(db, catalog, schema4Only: false, verifiedVersion: SelectedSchema6Version);
        }

        static void BeginSelectedSchema7Handoff(string path, MechanicalCatalog catalog)
        {
            if (File.Exists(path + SelectedSchema7HandoffSuffix)) throw new InvalidDataException("An unresolved schema 7 handoff already exists.");
            RejectFutureSelectedSchema7Backup(path);
            string archive = path + ".schema-6.bak";
            string candidate = path + SelectedSchema7CandidateSuffix;
            string archiveStage = archive + ".next";
            string candidateStage = candidate + ".next";
            try
            {
                var state = ReadSelectedSchema6(path, catalog);
                if (state.Generation < ResetFloor(path)) throw new InvalidDataException("Schema 6 primary predates the committed reset floor.");
                var source = Identity(state, path);
                CopySelfContained(path, candidateStage);
                MigrateSchema6Copy(candidateStage, catalog, "selected-schema7:candidate");
                var next = VerifyV7Copy(candidateStage, catalog);
                RequireSameOwner(source, next, "Schema 7 candidate changed the player transaction identity.");
                RequireReplaceableSelectedSchema7Backup(path, source, next, catalog);
                if (next.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 7 candidate predates the committed reset floor.");

                PublishSelectedHandoffArchive(path, archive, archiveStage,
                    staged => RequireSameIdentity(source, VerifyV6Copy(staged, catalog),
                        "Schema 6 archive does not exactly match the handoff source."),
                    "selected-schema7:v6-archive-durable");
                DeleteFamily(candidate);
                File.Move(candidateStage, candidate);
                FailureInjection?.Invoke("selected-schema7:candidate-durable");
                AtomicText(path + SelectedSchema7HandoffSuffix, EncodeHandoff(source, next));
                FailureInjection?.Invoke("selected-schema7:marker-durable");
                ApplyMarkedSelectedSchema7(path, catalog, source, next);
            }
            finally
            {
                DeleteFamily(archiveStage);
                DeleteFamily(candidateStage);
            }
        }

        static void ApplyMarkedSelectedSchema7(string path, MechanicalCatalog catalog, HandoffIdentity source, HandoffIdentity next)
        {
            using (var db = new SqliteNative(path, create: false))
            {
                db.Exec("BEGIN IMMEDIATE");
                try
                {
                    var locked = ReadSelectedSchema6InTransaction(db, catalog);
                    if (!SameIdentity(source, Identity(locked, path, db)))
                        throw new NotSupportedException("Schema 6 primary changed after the schema 7 handoff marker was written.");
                    MigrateSchema6Transaction(db, catalog, "selected-schema7:primary");
                    var migrated = ReadSelectedSchema7InTransaction(db, catalog);
                    RequireSameIdentity(next, Identity(migrated, path, db), "Schema 7 primary differs from the authenticated candidate.");
                    FailureInjection?.Invoke("selected-schema7:before-primary-commit");
                    if (migrated.Generation < ResetFloor(path)) throw new NotSupportedException("Schema 7 handoff would cross a newer reset floor.");
                    db.Exec("COMMIT");
                    Invalidate();
                    FailureInjection?.Invoke("selected-schema7:after-primary-commit");
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }

        static int VerifySelectedSchema7MarkedHeader(string path, HandoffIdentity predecessor, HandoffIdentity successor)
        {
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    ClassifySelectedSchema4Pragmas(db, allowSchema7: true);
                    int version = int.Parse(db.Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture);
                    if (version != SelectedSchema6Version && version != SelectedSchema7Version)
                        throw new NotSupportedException("Selected primary has an unsupported schema during schema 7 handoff.");
                    var expected = version == SelectedSchema6Version ? predecessor : successor;
                    bool DifferentLong(string key, long value) => long.TryParse(Meta(db, key), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out long observed) && observed != value;
                    bool DifferentText(string key, string value) => !string.IsNullOrEmpty(Meta(db, key)) &&
                        !string.Equals(Meta(db, key), value, StringComparison.Ordinal);
                    if (DifferentLong("reset_generation", expected.Generation) || DifferentLong("commit_id", expected.Commit) ||
                        DifferentLong("ledger_revision", expected.Ledger) || DifferentLong("content_revision", expected.Content) ||
                        DifferentText("physics_identity", expected.Physics) || DifferentText("records_digest", expected.Digest))
                        throw new NotSupportedException("Readable primary metadata differs from the schema 7 handoff identities; its save was retained.");
                    if (db.Scalar("SELECT COUNT(*) FROM profile_economy") != "0") ValidateSelectedLogicalContract(db);
                    if (VerifySelectedAuthorityIdentity(db, allowSchema7: version == SelectedSchema7Version) != version)
                        throw new InvalidDataException("Selected schema 7 handoff primary has invalid authenticated history.");
                    db.Exec("COMMIT");
                    return version;
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
        }

        static void RegenerateSelectedSchema7Candidate(string primary, string candidate, MechanicalCatalog catalog,
            HandoffIdentity source, HandoffIdentity next)
        {
            if (!IsDatabase(primary)) throw new InvalidDataException("Schema 7 candidate is corrupt and no readable primary can reproduce it.");
            int version = SelectedSchema7SourceVersion(primary);
            HandoffIdentity identity = version == SelectedSchema6Version
                ? Identity(ReadSelectedSchema6(primary, catalog), primary)
                : version == SelectedSchema7Version ? Identity(ReadSelectedSchema7(primary, catalog), primary)
                : throw new NotSupportedException("Selected primary cannot regenerate the schema 7 candidate.");
            if (!(version == SelectedSchema6Version && SameIdentity(source, identity) ||
                version == SelectedSchema7Version && SameIdentity(next, identity)))
                throw new NotSupportedException("Readable primary does not match the schema 7 handoff identities.");
            string stage = candidate + ".repair";
            try
            {
                CopySelfContained(primary, stage);
                if (version == SelectedSchema6Version) MigrateSchema6Copy(stage, catalog, "selected-schema7:candidate-repair");
                RequireSameIdentity(next, VerifyV7Copy(stage, catalog), "Regenerated schema 7 candidate differs from its marked identity.");
                DeleteFamily(candidate);
                File.Move(stage, candidate);
                FailureInjection?.Invoke("selected-schema7:candidate-regenerated");
            }
            finally { DeleteFamily(stage); }
        }

        static void RestoreSelectedSchema7Candidate(string path, string candidate, MechanicalCatalog catalog, HandoffIdentity next)
        {
            RequireSameIdentity(next, VerifyV7Copy(candidate, catalog), "Marked schema 7 candidate is invalid.");
            if (next.Generation < ResetFloor(path)) throw new NotSupportedException("Marked schema 7 candidate predates the committed reset floor.");
            PublishVerifiedSelectedSchema7Copy(path, candidate, next, catalog,
                "Schema 7 restore stage differs from its candidate.", "selected-schema7:candidate-restored");
        }

        static void PublishVerifiedSelectedSchema7Copy(string primary, string source, HandoffIdentity expected,
            MechanicalCatalog catalog, string verificationError, string publishedHook, bool requireCommittedProfile = false)
        {
            string stage = primary + ".schema-7-restore";
            string corrupt = primary + ".corrupt-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>();
            bool published = false;
            try
            {
                CopySelfContained(source, stage);
                RequireSameIdentity(expected, VerifyV7Copy(stage, catalog, requireCommittedProfile), verificationError);
                if (expected.Generation < ResetFloor(primary))
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                moved = ArchiveSelectedSidecars(primary, corrupt);
                if (expected.Generation < ResetFloor(primary))
                    throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                if (File.Exists(primary)) File.Replace(stage, primary, corrupt);
                else File.Move(stage, primary);
                published = true;
                Invalidate();
                if (publishedHook != null) FailureInjection?.Invoke(publishedHook);
            }
            catch
            {
                if (!published) RestoreArchivedSidecars(moved);
                throw;
            }
            finally { DeleteFamily(stage); }
        }

        static bool TryRestoreNewerSelectedSchema7Backup(string primary, MechanicalCatalog catalog)
        {
            string backup = primary + ".bak";
            if (!File.Exists(backup) || !IsSelfContainedBackup(backup)) return false;
            HandoffIdentity archived;
            try { archived = VerifyV7Copy(backup, catalog); }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is NotSupportedException) { return false; }

            HandoffIdentity current;
            using (var db = new SqliteNative(primary, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db) != SelectedSchema6Version)
                        throw new NotSupportedException("Schema 7 recovery requires an authenticated schema 6 primary.");
                    var currentState = ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema6Version);
                    current = Identity(currentState, primary, db);
                }
                finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
            }
            if (archived.Generation < current.Generation || archived.Generation < ResetFloor(primary) ||
                archived.Generation == current.Generation && archived.Commit < current.Commit) return false;
            if (archived.Generation == current.Generation && archived.Commit == current.Commit)
                RequireSameOwner(current, archived, "Schema 7 backup does not belong to the exact schema 6 transaction being restored.");

            string stage = primary + ".schema-7-restore";
            string displaced = primary + ".schema-6-regressed-" + RuntimeEntropy.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);
            var moved = ArchiveSelectedSidecars(primary, displaced);
            bool published = false;
            try
            {
                CopySelfContained(backup, stage);
                RequireSameIdentity(archived, VerifyV7Copy(stage, catalog), "Schema 7 recovery copy changed before restore.");
                if (archived.Generation < ResetFloor(primary)) throw new NotSupportedException("Schema 7 recovery copy predates the committed reset floor.");
                if (File.Exists(primary)) File.Replace(stage, primary, displaced); else File.Move(stage, primary);
                published = true;
                Invalidate();
                RecordSelectedSchema7Authority(primary);
                return true;
            }
            catch { if (!published) RestoreArchivedSidecars(moved); throw; }
            finally { DeleteFamily(stage); }
        }

        static void RejectFutureSelectedSchema7Backup(string primary)
        {
            string backup = primary + ".bak";
            if (!File.Exists(backup) || !IsDatabase(backup)) return;
            using var db = new SqliteNative(backup, true, create: false);
            if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture)) return;
            string stored = db.Scalar("PRAGMA user_version");
            if (int.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) &&
                version > SelectedSchema7Version)
                throw new NotSupportedException("Schema 7 handoff cannot replace a recognized future recovery copy.");
        }

        static void RequireReplaceableSelectedSchema7Backup(string primary, HandoffIdentity source, HandoffIdentity successor,
            MechanicalCatalog catalog)
        {
            string backup = primary + ".bak";
            if (!IsDatabase(backup)) return;
            using var db = new SqliteNative(backup, true, create: false);
            db.Exec("BEGIN");
            try
            {
                if (db.Scalar("PRAGMA application_id") != ApplicationId.ToString(CultureInfo.InvariantCulture)) return;
                string stored = db.Scalar("PRAGMA user_version");
                int version = int.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
                if (version > SelectedSchema7Version)
                    throw new NotSupportedException("Schema 7 handoff cannot replace a recognized future recovery copy.");
                if (version != SelectedSchema6Version && version != SelectedSchema7Version) return;
                if (VerifySelectedAuthorityIdentity(db, allowSchema7: version == SelectedSchema7Version) != version)
                    throw new InvalidDataException("Selected recovery copy has an invalid schema identity.");
                if (!long.TryParse(Meta(db, "reset_generation"), NumberStyles.None, CultureInfo.InvariantCulture, out long generation) ||
                    !long.TryParse(Meta(db, "commit_id"), NumberStyles.None, CultureInfo.InvariantCulture, out long commit)) return;
                if (generation > successor.Generation || generation == successor.Generation && commit > successor.Commit)
                    throw new NotSupportedException("Schema 7 handoff cannot replace an advanced recovery copy.");
                if (generation != successor.Generation || commit != successor.Commit) return;
                var state = version == SelectedSchema6Version
                    ? ReadValidatedSelectedSnapshot(db, catalog, SelectedSchema6Version)
                    : ReadSelectedSchema7InTransaction(db, catalog);
                var observed = Identity(state, backup, db);
                var expected = version == SelectedSchema6Version ? source : successor;
                if (!SameIdentity(expected, observed))
                    throw new NotSupportedException("Schema 7 handoff cannot replace a different recovery copy at the same commit.");
            }
            finally { if (db.IsInTransaction) db.Exec("ROLLBACK"); }
        }

        static void FinishSelectedSchema7Handoff(string path, string candidate, MechanicalCatalog catalog,
            HandoffIdentity source, HandoffIdentity expected)
        {
            RequireSameIdentity(expected, Identity(ReadSelectedSchema7(path, catalog), path), "Schema 7 primary is not the exact marked candidate.");
            string backup = path + ".bak";
            string stage = backup + ".schema-7-next";
            try
            {
                CopySelfContained(candidate, stage);
                RequireSameIdentity(expected, VerifyV7Copy(stage, catalog), "Schema 7 recovery copy differs from the handoff candidate.");
                RequireReplaceableSelectedSchema7Backup(path, source, expected, catalog);
                string archived = backup + ".before-schema-7-" + Guid.NewGuid().ToString("N");
                var moved = ArchiveSelectedSidecars(backup, archived);
                try { if (File.Exists(backup)) File.Replace(stage, backup, moved.Count == 0 ? null : archived); else File.Move(stage, backup); }
                catch { RestoreArchivedSidecars(moved); throw; }
                RequireSameIdentity(expected, VerifyV7Copy(backup, catalog), "Published schema 7 backup failed exact verification.");
                FailureInjection?.Invoke("selected-schema7:backup-durable");
                FailureInjection?.Invoke("selected-schema7:before-retire");
                RecordSelectedSchema7Authority(path);
                File.Delete(path + SelectedSchema7HandoffSuffix);
                DeleteFamily(candidate);
            }
            finally { DeleteFamily(stage); }
        }

        static HandoffIdentity VerifyV7Copy(string path, MechanicalCatalog catalog, bool requireCommittedProfile = false)
        {
            if (!File.Exists(path) || !IsSelfContainedBackup(path)) throw new InvalidDataException("Schema 7 candidate is missing or not self-contained.");
            using (var db = new SqliteNative(path, true, create: false))
            {
                db.Exec("BEGIN");
                try
                {
                    if (VerifySelectedAuthorityIdentity(db, allowSchema7: true) != SelectedSchema7Version)
                        throw new InvalidDataException("Schema 7 candidate has the wrong version.");
                    var state = ReadSelectedSchema7InTransaction(db, catalog);
                    if (requireCommittedProfile && state.LoadedProfile == null)
                        throw new NotSupportedException("Schema 7 recovery copy has no committed profile.");
                    var identity = Identity(state, path, db);
                    db.Exec("COMMIT");
                    return identity;
                }
                catch
                {
                    if (db.IsInTransaction) db.Exec("ROLLBACK");
                    throw;
                }
            }
        }
    }
}
