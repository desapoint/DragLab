#if UNITY_EDITOR
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    public static class TypedCheckoutReceiptChecks
    {
        const int BodyLimit = 128 * 1024;
        const long Accepted = 638950000000000000;
        const string ReceiptId = "checkout-receipt-A";
        const string IntentTable = "cart_checkout_intents";
        const string ResultTable = "cart_checkout_results";
        const string WhereOperation = " WHERE save_slot='slot-1' AND reset_generation=7 AND operation_id='cart-A'";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        sealed class Suite
        {
            readonly StringBuilder report;
            internal int Count { get; private set; }

            internal Suite(StringBuilder report) { this.report = report; }

            void Check(bool ok, string message)
            {
                if (!ok) throw new InvalidOperationException(message);
                Count++;
                report.AppendLine("PASS: " + message);
            }

            void Throws<T>(Action action, string message) where T : Exception
            {
                try { action(); }
                catch (T) { Check(true, message); return; }
                throw new InvalidOperationException("Expected " + typeof(T).Name + ": " + message);
            }

            static TypedCheckoutReceiptIntent Intent(byte[] body, string slot = "slot-1", long generation = 7,
                string id = "cart-A", long revision = 11, long commit = 22, long content = 3,
                string physics = "physics-test", long tick = Accepted)
                => new TypedCheckoutReceiptIntent(new StateCommandIdentity(slot, generation, id),
                    new StateCommandVersionFence(revision, commit, content), physics, tick, body);

            static byte[] Body(int size, int seed)
                => Enumerable.Range(0, size).Select(i => unchecked((byte)(i * 37 + seed))).ToArray();

            static CheckoutReceiptObservation Read(SqliteNative db, TypedCheckoutReceiptIntent request,
                int intentLimit = BodyLimit, int resultLimit = BodyLimit)
                => TypedCheckoutReceiptStorage.Read(db, request, intentLimit, resultLimit);

            static byte[] Insert(SqliteNative db, TypedCheckoutReceiptIntent request, byte[] result, byte[] digest)
                => TypedCheckoutReceiptStorage.Insert(db, request, ReceiptId, result, digest);

            static void Initialize(SqliteNative db, bool checkoutSchema = true)
            {
                string migration = Path.Combine(Application.dataPath, "DragLab/Resources/Persistence/Migrations");
                foreach (string name in new[] { "001-records.sql.txt", "002-ownership.sql.txt", "003-typed-economy-fluids-integrity.sql.txt" })
                    db.Exec(File.ReadAllText(Path.Combine(migration, name), Utf8));
                if (checkoutSchema)
                    db.Exec(File.ReadAllText(Path.Combine(Application.dataPath,
                        "../../tools/fixtures/save-refactor-s07/004-checkout-authority.sql"), Utf8));
            }

            static void Execute(SqliteNative db, string sql, params object[] values)
            {
                using (var statement = db.Prepare(sql)) statement.Execute(values);
            }

            static void SetIntegrity(SqliteNative db, TypedStateRecord record)
                => Execute(db, "INSERT OR REPLACE INTO record_integrity VALUES(?,?,?)",
                    record.TableName, record.RecordKey, record.HashHex());

            internal void Codec()
            {
                var request = Intent(new byte[] { 0, 128, 255 });
                var rows = TypedCheckoutReceiptRecords.Capture(request, ReceiptId, new byte[] { 1, 0, 197, 255 });
                Check(rows[0].ReadText("intent_hex") == "647261676c61622d636172742d636865636b6f75742f7631005240672d7b51756b829ad0ef8d9468b7a078afa2f410484fd3892dab47becb722a0225be562e53d685baa62d65422a644735d66453274e5138b969edfc26a6ac",
                    "independent envelope byte framing and exact child SHA-256 order");
                Check(rows[0].ReadText("intent_sha256_hex") == "76fdf50b4731615257d530251871a5d5aa03a029bc348e30afa2652f70181eb2",
                    "existing operation checksum hashes the compact envelope bytes");
                Check(rows.Select(r => r.HashHex()).SequenceEqual(new[] { "b7adfbbe9096918541ad76045d5430aaa11f5dea5b28ef785444ed265ea7cc8e", "37c6e89fd089ffd0f5cd3e2ec630c812875628083f4e6fa8a1ac3d61e27e1c21", "310ce9074e2ea13d2ad6f7c702e3a09f2829ac698e7cf095a25529549f2e9380" }),
                    "independent canonical hashes across operation, intent and result layouts");
                var header = TypedCheckoutReceiptRecords.ReadOperation(rows[0]);
                TypedCheckoutReceiptRecords.VerifyCheckoutBodies(header, rows[1], rows[2]);
                Check(header.ReceiptId == ReceiptId && header.AcceptedTick == Accepted &&
                    header.CommitAfter == 23 && header.LedgerAfter == 12,
                    "committed envelope retains acceptance tick and advances both fences exactly once");
                Throws<ArgumentException>(() => Intent(Array.Empty<byte>()), "fresh empty intent rejected");
                Throws<ArgumentException>(() =>
                    TypedCheckoutReceiptRecords.Capture(request, ReceiptId, Array.Empty<byte>()), "fresh empty result rejected");
                Throws<InvalidDataException>(() => TypedCheckoutReceiptRecords.VerifyCheckoutBodies(header, rows[2], rows[1]),
                    "intent and result cannot substitute for each other");
                Throws<InvalidDataException>(() => TypedCheckoutReceiptRecords.Materialize(ResultTable, request.Identity,
                    new object[] { "slot-1", 7L, "cart-A", 1L, "not a BLOB" }), "wrong SQLite storage class rejected");
                Throws<InvalidDataException>(() => TypedCheckoutReceiptRecords.Materialize(ResultTable, request.Identity,
                    new object[] { "slot-1", 8L, "cart-A", 1L, new byte[] { 0 } }), "canonical row cannot substitute a different stored key");
            }

            internal void Durable(string path)
            {
                var input = Body(96001, 11);
                var exactInput = (byte[])input.Clone();
                var request = Intent(input);
                input[0] ^= 0xff;
                var result = Body(85019, 29);
                var exactResult = (byte[])result.Clone();
                var baseline = Enumerable.Repeat((byte)0x5a, 32).ToArray();
                using (var db = new SqliteNative(path))
                {
                    Initialize(db);
                    Throws<InvalidOperationException>(() => Read(db, request), "lookup requires stable transaction");
                    Throws<InvalidOperationException>(() => Insert(db, request, result, baseline), "writer cannot autocommit partial receipt");
                    db.Exec("BEGIN IMMEDIATE");
                    Check(Read(db, request).Status == CheckoutReceiptStatus.Absent, "complete keyed absence permits fresh attempt");
                    var next = Insert(db, request, result, baseline);
                    var expected = (byte[])baseline.Clone();
                    var integrity = db.QueryValues("SELECT row_hash_hex FROM record_integrity", 0);
                    Check(integrity.Count == 3 && baseline.All(value => value == 0x5a),
                        "writes all three keyed hashes without modifying the caller digest");
                    foreach (var row in integrity)
                    {
                        string hex = (string)row[0];
                        for (int i = 0; i < expected.Length; i++)
                            expected[i] ^= byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    }
                    Check(next.SequenceEqual(expected), "returns XOR contribution for surrounding atomic save");
                    db.Exec("INSERT INTO profile_economy VALUES(1,800,12,638950000000000000)");
                    db.Exec("INSERT INTO economy_receipts VALUES('checkout-receipt-A',0,'checkout','car-A',12,638950000000000000,1000,800,0,0,0)");
                    db.Exec("COMMIT");
                }
                result[0] ^= 0xff;

                // Reopen without retaining an insertion outcome. Independent later
                // state advances and the rolling economy receipt is evicted.
                using (var db = new SqliteNative(path))
                {
                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec("UPDATE profile_economy SET cash=500,revision=525");
                    db.Exec("DELETE FROM economy_receipts WHERE id='checkout-receipt-A'");
                    db.Exec("COMMIT");
                    db.Exec("BEGIN");
                    var replay = Read(db, Intent(exactInput));
                    Check(replay.Status == CheckoutReceiptStatus.Replayed && replay.Envelope.ReceiptId == ReceiptId &&
                        replay.Envelope.CommitAfter == 23 && replay.Envelope.LedgerAfter == 12 &&
                        replay.Result.ReadBlob("value_blob").SequenceEqual(exactResult),
                        "reopen recovers original large result after later revisions and domain receipt eviction");
                    Check(db.Scalar("SELECT cash FROM profile_economy") == "500" &&
                        db.Scalar("SELECT count(*) FROM economy_receipts") == "0", "replay leaves later balances and receipt history alone");

                    var changed = (byte[])exactInput.Clone();
                    changed[changed.Length - 1] ^= 0x40;
                    var conflict = Read(db, Intent(changed));
                    Check(conflict.Status == CheckoutReceiptStatus.Conflict && conflict.Result == null,
                        "same ID with a single changed body byte conflicts without returning effects");
                    Check(Read(db, Intent(exactInput, revision: 12)).Status == CheckoutReceiptStatus.Conflict, "original revision participates in identity");
                    Check(Read(db, Intent(exactInput, commit: 40)).Status == CheckoutReceiptStatus.Conflict, "original commit participates in identity");
                    Check(Read(db, Intent(exactInput, content: 4)).Status == CheckoutReceiptStatus.Conflict, "original content participates in identity");
                    Check(Read(db, Intent(exactInput, physics: "changed")).Status == CheckoutReceiptStatus.Conflict, "original physics participates in identity");
                    Check(Read(db, Intent(exactInput, tick: Accepted + 1)).Status == CheckoutReceiptStatus.Conflict, "original acceptance tick participates in identity");
                    Check(Read(db, Intent(exactInput, generation: 8)).Status == CheckoutReceiptStatus.Absent, "different generation keys do not replay an older checkout");
                    Check(Read(db, Intent(exactInput, slot: "slot-2")).Status == CheckoutReceiptStatus.Absent, "different save slot cannot replay another slot's checkout");
                    Check(Read(db, Intent(new byte[] { 0 }), intentLimit: 1).Status == CheckoutReceiptStatus.OutcomeUnknown,
                        "reader bounds existing intent before allocating it");
                    Check(Read(db, request, resultLimit: 1).Status == CheckoutReceiptStatus.OutcomeUnknown,
                        "reader bounds existing result before allocating it");
                    db.Exec("COMMIT");

                    db.Exec("BEGIN IMMEDIATE");
                    Throws<IOException>(() => Insert(db, request, result, baseline), "duplicate operation cannot overwrite committed evidence");
                    db.Exec("ROLLBACK");
                    db.Exec("BEGIN");
                    Check(Read(db, request).Result.ReadBlob("value_blob").SequenceEqual(exactResult),
                        "duplicate insert leaves original committed replay available");
                    db.Exec("COMMIT");
                    Check(db.Scalar("PRAGMA integrity_check") == "ok" && db.QueryValues("PRAGMA foreign_key_check", 0).Count == 0,
                        "durable SQLite file passes integrity and foreign-key checks");
                }
            }

            internal void FailureAndIntegrity()
            {
                var intent = Intent(new byte[] { 0, 201, 42 });
                var result = new byte[] { 18, 0, 255 };
                var digest = new byte[32];
                using (var db = new SqliteNative(":memory:"))
                {
                    Initialize(db);
                    db.Exec("CREATE TRIGGER reject_result_hash BEFORE INSERT ON record_integrity "
                        + "WHEN NEW.family='cart_checkout_results' BEGIN SELECT RAISE(ABORT,'injected write failure'); END");
                    db.Exec("BEGIN IMMEDIATE");
                    Throws<IOException>(() => Insert(db, intent, result, digest), "injected final integrity write fails");
                    db.Exec("ROLLBACK");
                    db.Exec("DROP TRIGGER reject_result_hash");
                    db.Exec("BEGIN IMMEDIATE");
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.Absent &&
                        db.Scalar("SELECT count(*) FROM record_integrity") == "0", "outer rollback removes all staged receipt evidence");
                    Insert(db, intent, result, digest);
                    db.Exec("COMMIT");

                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec("DELETE FROM " + ResultTable + WhereOperation);
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown, "missing result with known receipt is ambiguous");
                    db.Exec("ROLLBACK");

                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec("DELETE FROM " + IntentTable + WhereOperation);
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown, "missing intent with known receipt is ambiguous");
                    db.Exec("ROLLBACK");

                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec("DELETE FROM record_integrity WHERE family='operation_receipts'");
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown, "parent without keyed hash is ambiguous");
                    db.Exec("ROLLBACK");

                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec("UPDATE " + ResultTable + " SET value_blob=x'9900'" + WhereOperation);
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown, "result corruption detected by keyed integrity");
                    var wrong = TypedCheckoutReceiptRecords.Capture(intent, ReceiptId, new byte[] { 0x99, 0 })[2];
                    SetIntegrity(db, wrong);
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown, "locally rehashed result still fails envelope binding");
                    Check(Read(db, Intent(new byte[] { 3 })).Status == CheckoutReceiptStatus.OutcomeUnknown,
                        "changed incoming intent cannot hide corrupt stored result");
                    db.Exec("ROLLBACK");

                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec("UPDATE " + IntentTable + " SET value_blob=x'0123'" + WhereOperation);
                    var wrongIntent = TypedCheckoutReceiptRecords.Capture(Intent(new byte[] { 1, 0x23 }), ReceiptId, result)[1];
                    SetIntegrity(db, wrongIntent);
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown, "locally rehashed intent still fails envelope binding");
                    db.Exec("ROLLBACK");

                    db.Exec("BEGIN IMMEDIATE");
                    db.Exec("DELETE FROM operation_receipts" + WhereOperation);
                    Check(db.Scalar("SELECT count(*) FROM " + IntentTable) == "0" &&
                        db.Scalar("SELECT count(*) FROM " + ResultTable) == "0",
                        "reset owner deletion cascades to both exact children");
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown, "orphaned integrity forbids fresh write");
                    db.Exec("DELETE FROM record_integrity");
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.Absent, "valid reset also removes the keyed integrity entries");
                    db.Exec("COMMIT");
                }
            }

            internal void ForeignAndOrphan()
            {
                var intent = Intent(new byte[] { 0, 32 });
                using (var db = new SqliteNative(":memory:"))
                {
                    Initialize(db, checkoutSchema: false);
                    db.Exec("BEGIN IMMEDIATE");
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown,
                        "missing schema with no exact receipt cannot authorize checkout");
                    var template = TypedCheckoutReceiptRecords.Capture(intent, ReceiptId, new byte[] { 0 })[0];
                    var foreign = new TypedStateRecord(template.TableName, template.RecordKey,
                        template.Fields().Select(field => field.Name switch {
                            "command_kind" => TypedStateField.Text(field.Name, "FluidTopUp"),
                            "intent_hex" => TypedStateField.Text(field.Name, "00"),
                            "intent_sha256_hex" => TypedStateField.Text(field.Name,
                                "6e340b9cffb37a989ca544e6bb780a2c78901d3fb33738768511a30617afa01d"),
                            "domain_receipt_id" => TypedStateField.Null(field.Name),
                            _ => field
                        }));
                    Execute(db, "INSERT INTO operation_receipts VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", foreign.SqlValues());
                    SetIntegrity(db, foreign);
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.Conflict,
                        "valid foreign command conflicts even when checkout child tables do not exist");
                    db.Exec("UPDATE operation_receipts SET intent_hex='01'");
                    var corrupt = new TypedStateRecord(foreign.TableName, foreign.RecordKey,
                        foreign.Fields().Select(field => field.Name == "intent_hex" ? TypedStateField.Text(field.Name, "01") : field));
                    SetIntegrity(db, corrupt);
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown,
                        "foreign receipt with inconsistent command digest remains ambiguous");
                    db.Exec("ROLLBACK");
                }

                using (var db = new SqliteNative(":memory:"))
                {
                    Initialize(db);
                    db.Exec("BEGIN IMMEDIATE");
                    Execute(db, "INSERT INTO " + IntentTable + " VALUES(?,?,?,?,?)", "slot-1", 7L, "cart-A", 1L, new byte[] { 9 });
                    Check(Read(db, intent).Status == CheckoutReceiptStatus.OutcomeUnknown,
                        "orphan child alone forbids fresh write");
                    db.Exec("ROLLBACK");
                }
            }
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S07 receipt checks require Editor batch outside Play Mode.");
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "--draglab-s07-receipt-run");
            string run = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= "diagnostic-".Length ||
                run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide --draglab-s07-receipt-run diagnostic-<name>.");
            string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07RECEIPTS", run));
            Directory.CreateDirectory(folder);
            string database = Path.Combine(folder, "isolated-checkout.sqlite3");
            if (File.Exists(database)) throw new IOException("Use a new receipt run directory.");
            var report = new StringBuilder();
            var suite = new Suite(report);
            try
            {
                report.AppendLine("Unity " + Application.unityVersion + ", SQLite " + SqliteNative.Version);
                suite.Codec();
                suite.Durable(database);
                suite.FailureAndIntegrity();
                suite.ForeignAndOrphan();
                string status = "S07 checkout receipt RESULT PASS count=" + suite.Count.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(status);
                Debug.Log(status);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 checkout receipt RESULT FAIL count=" + suite.Count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(Path.Combine(folder, "checkout-receipt-checks.txt"), report.ToString(), Utf8); }
        }
    }
}
#endif
