#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DragLab.Domain;
using DragLab.Domain.Mechanics;
using DragLab.Infrastructure;
using UnityEditor;
using UnityEngine;

namespace DragLab.Runtime
{
    // Pure codec checks for the canonical checkout receipt bodies. SQL bridge
    // coverage intentionally lives in its own partial/check file.
    public static partial class CheckoutReceiptBodyChecks
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        sealed class Suite
        {
            readonly StringBuilder report;
            internal int Count { get; private set; }

            internal Suite(StringBuilder report) { this.report = report; }

            void Check(bool condition, string label)
            {
                if (!condition) throw new InvalidOperationException(label);
                Count++;
                report.AppendLine("PASS " + label);
            }

            void Reject<T>(Action action, string label) where T : Exception
            {
                try { action(); }
                catch (T) { Check(true, label); return; }
                throw new InvalidOperationException("Expected " + typeof(T).Name + ": " + label);
            }

            static CartRowsSnapshot Rows(int count, bool maximumQuantity = false)
            {
                var rows = new List<PartCartLine>(count);
                for (int i = 0; i < count; i++)
                {
                    rows.Add(new PartCartLine
                    {
                        definitionId = "part-" + i.ToString(CultureInfo.InvariantCulture),
                        quantity = maximumQuantity ? 99 : i + 1,
                        action = (CartAction)(i % 6),
                        positions = i % 2 == 0 ? null : new List<string> { "left-" + i, "right-" + i }
                    });
                }
                return CartRowsSnapshot.Capture(rows);
            }

            static CheckoutReceiptIntentBody Intent(int count, bool maximumQuantity = false)
                => new CheckoutReceiptIntentBody("car-body", "quote-body", 1234567890123L,
                    1234567890999L, -2147483000, Rows(count, maximumQuantity));

            static CheckoutReceiptLineOutcome Outcome(CartAction action, IEnumerable<string> acquired = null,
                IEnumerable<string> disposed = null, IEnumerable<string> retained = null,
                int net = 10, int fee = 2, int local = 17, int held = 23, int express = 31)
                => new CheckoutReceiptLineOutcome(action, net, fee, local, held, express,
                    acquired ?? Array.Empty<string>(), disposed ?? Array.Empty<string>(), retained ?? Array.Empty<string>());

            static CheckoutReceiptResultBody Result(int count, IEnumerable<string> acquired = null,
                IEnumerable<string> disposed = null, IEnumerable<string> retained = null)
                => new CheckoutReceiptResultBody("car-body", "receipt-body", 1000, 1000 - ResultNet(count),
                    9007199254740000L, 9007199254740001L, 8007199254740000L, 8007199254740001L,
                    Enumerable.Range(0, count).Select(i =>
                    {
                        var action = (CartAction)(i % 6);
                        if (action == CartAction.NewSet || action == CartAction.NewUnits || action == CartAction.BuyUsed)
                            return Outcome(action, acquired ?? new[] { "acquired-" + i }, null, null, 10, 0, action == CartAction.BuyUsed ? 0 : 1, 0, 0);
                        if (action == CartAction.SellPart || action == CartAction.SellUnit)
                            return Outcome(action, null, disposed ?? new[] { "disposed-" + i }, null, -20, 0, 0, 0, 0);
                        return Outcome(action, null, null, retained ?? new[] { "retained-" + i }, 0, 0, 0, 0, 0);
                    }));

            static int ResultNet(int count)
                => Enumerable.Range(0, count).Sum(i => i % 6 < 3 ? 10 : i % 6 < 5 ? -20 : 0);

            internal void IntentRoundTrips()
            {
                var body = Intent(40);
                byte[] encoded = CheckoutReceiptIntentCodec.Encode(body);
                Check(encoded.Length > 2048, "intent canonical body exceeds 2 KiB");
                Check(Encoding.ASCII.GetString(encoded, 0, 4) == "DCI1", "intent magic is pinned to DCI1");
                Check(ReadInt32(encoded, 4) == 8 && Encoding.UTF8.GetString(encoded, 8, 8) == "car-body" &&
                    ReadInt32(encoded, 16) == 10 && Encoding.UTF8.GetString(encoded, 20, 10) == "quote-body" &&
                    ReadInt64(encoded, 30) == body.IssuedTick && ReadInt64(encoded, 38) == body.ExpiresTick &&
                    ReadInt32(encoded, 46) == body.NetTotal && ReadInt32(encoded, 50) == 40,
                    "intent header fields follow constructor order in little-endian form");
                byte[] second = CheckoutReceiptIntentCodec.Encode(CheckoutReceiptIntentCodec.Decode(encoded));
                Check(encoded.SequenceEqual(second), "intent encode-decode-encode is byte exact and deterministic");
                var decoded = CheckoutReceiptIntentCodec.Decode(encoded);
                Check(decoded.CarId == body.CarId && decoded.QuoteId == body.QuoteId &&
                    decoded.IssuedTick == body.IssuedTick && decoded.ExpiresTick == body.ExpiresTick &&
                    decoded.NetTotal == body.NetTotal && decoded.Rows.Count == 40 &&
                    decoded.Rows.GetRow(0).PositionsWasNull && !decoded.Rows.GetRow(1).PositionsWasNull &&
                    decoded.Rows.GetRow(1).PositionAt(0) == "left-1" && decoded.Rows.GetRow(1).PositionAt(1) == "right-1",
                    "intent preserves ordered row snapshot and signed money and tick values");

                byte[] max = CheckoutReceiptIntentCodec.Encode(Intent(100, true));
                Check(max.Length <= CheckoutReceiptIntentCodec.MaximumBytes &&
                    CheckoutReceiptIntentCodec.Decode(max).Rows.Count == 100,
                    "intent accepts maximum 100 lines with quantity 99");
            }

            internal void ResultRoundTrips()
            {
                var acquired = Enumerable.Range(0, 32).Select(i => "new-part-position-" + i).ToArray();
                var disposed = Enumerable.Range(0, 32).Select(i => "disposed-part-position-" + i).ToArray();
                var retained = Enumerable.Range(0, 32).Select(i => "retained-part-position-" + i).ToArray();
                var body = Result(6, acquired, disposed, retained);
                byte[] encoded = CheckoutReceiptResultCodec.Encode(body);
                Check(encoded.Length > 2048, "result canonical body exceeds 2 KiB");
                Check(Encoding.ASCII.GetString(encoded, 0, 4) == "DCR1", "result magic is pinned to DCR1");
                Check(ReadInt32(encoded, 4) == 8 && Encoding.UTF8.GetString(encoded, 8, 8) == "car-body" &&
                    ReadInt32(encoded, 16) == 12 && Encoding.UTF8.GetString(encoded, 20, 12) == "receipt-body" &&
                    ReadInt32(encoded, 32) == body.CashBefore && ReadInt32(encoded, 36) == body.CashAfter &&
                    ReadInt64(encoded, 40) == body.LedgerBefore && ReadInt64(encoded, 48) == body.LedgerAfter &&
                    ReadInt64(encoded, 56) == body.CommitBefore && ReadInt64(encoded, 64) == body.CommitAfter &&
                    ReadInt32(encoded, 72) == 6,
                    "result header fields follow constructor order in little-endian form");
                Check(encoded.SequenceEqual(CheckoutReceiptResultCodec.Encode(CheckoutReceiptResultCodec.Decode(encoded))),
                    "result encode-decode-encode is byte exact and deterministic");
                var decoded = CheckoutReceiptResultCodec.Decode(encoded);
                Check(decoded.Lines.Count == 6 && Enum.GetValues(typeof(CartAction)).Length == 6 &&
                    decoded.Lines.Select(line => line.Action).SequenceEqual(Enumerable.Range(0, 6).Select(i => (CartAction)i)) &&
                    decoded.CashBefore == body.CashBefore && decoded.CashAfter == body.CashAfter &&
                    decoded.LedgerBefore == body.LedgerBefore && decoded.LedgerAfter == body.LedgerAfter &&
                    decoded.CommitBefore == body.CommitBefore && decoded.CommitAfter == body.CommitAfter,
                    "result preserves all actions and money and version arithmetic");
                Check(decoded.Lines[0].Acquired.SequenceEqual(acquired) &&
                    decoded.Lines[0].Disposed.Count == 0 && decoded.Lines[0].Retained.Count == 0 &&
                    decoded.Lines[3].Disposed.SequenceEqual(disposed) &&
                    decoded.Lines[5].Retained.SequenceEqual(retained),
                    "result retains ordered identities and empty outcome lists");
                foreach (CheckoutReceiptHoldDisposition hold in Enum.GetValues(typeof(CheckoutReceiptHoldDisposition)))
                {
                    var distinct = new CheckoutReceiptResultBody(body.CarId, body.ReceiptId, body.CashBefore, body.CashAfter,
                        body.LedgerBefore, body.LedgerAfter, body.CommitBefore, body.CommitAfter, body.Lines, hold);
                    byte[] disposition = CheckoutReceiptResultCodec.Encode(distinct);
                    Check(ReadInt32(disposition, disposition.Length - 4) == (int)hold &&
                        CheckoutReceiptResultCodec.Decode(disposition).HoldDisposition == hold,
                        "zero-consumption hold disposition round trips as " + hold);
                }
                var unknown = (byte[])encoded.Clone();
                unknown[unknown.Length - 4] = byte.MaxValue;
                Reject<InvalidDataException>(() => CheckoutReceiptResultCodec.Decode(unknown), "unknown hold disposition rejected");

                byte[] max = CheckoutReceiptResultCodec.Encode(Result(100,
                    Enumerable.Range(0, 99).Select(i => "a" + i),
                    Enumerable.Range(0, 257).Select(i => "d" + i),
                    Enumerable.Range(0, 257).Select(i => "r" + i)));
                Check(max.Length <= CheckoutReceiptResultCodec.MaximumBytes &&
                    CheckoutReceiptResultCodec.Decode(max).Lines.Count == 100,
                    "result accepts maximum legal lines and acquired/disposed/retained counts");
            }

            internal void DefensiveChecks()
            {
                var intent = CheckoutReceiptIntentCodec.Encode(Intent(1));
                var result = CheckoutReceiptResultCodec.Encode(Result(1));
                Reject<InvalidDataException>(() => CheckoutReceiptIntentCodec.Decode(new byte[] { 0x44, 0x43, 0x49 }), "truncated intent header rejected");
                Reject<InvalidDataException>(() => CheckoutReceiptResultCodec.Decode(new byte[] { 0x44, 0x43, 0x52, 0x31 }), "truncated result body rejected");
                Reject<InvalidDataException>(() => CheckoutReceiptIntentCodec.Decode(intent.Concat(new byte[] { 0 }).ToArray()), "extra intent bytes rejected");
                Reject<InvalidDataException>(() => CheckoutReceiptResultCodec.Decode(result.Concat(new byte[] { 0 }).ToArray()), "extra result bytes rejected");
                Reject<InvalidDataException>(() => CheckoutReceiptResultCodec.Decode(intent), "cross-codec magic rejected");

                // Replace an encoded marker byte with an invalid UTF-8 continuation
                // lead while retaining body shape and length.
                byte[] marked = CheckoutReceiptIntentCodec.Encode(new CheckoutReceiptIntentBody(
                    "utf8-marker", "q", 1, 2, 3, Rows(1)));
                byte[] marker = Encoding.UTF8.GetBytes("utf8-marker");
                int markerAt = Find(marked, marker);
                if (markerAt < 0) throw new InvalidOperationException("Intent string marker not found in canonical body.");
                marked[markerAt] = 0xff;
                Reject<InvalidDataException>(() => CheckoutReceiptIntentCodec.Decode(marked), "invalid UTF-8 rejected strictly");

                byte[] markedResult = CheckoutReceiptResultCodec.Encode(new CheckoutReceiptResultBody(
                    "utf8-marker", "receipt", 100, 90, 1, 2, 3, 4,
                    new[] { Outcome(CartAction.NewSet, new[] { "part" }, null, null, 10, 0, 1, 0, 0) }));
                int resultMarkerAt = Find(markedResult, marker);
                if (resultMarkerAt < 0) throw new InvalidOperationException("Result string marker not found in canonical body.");
                markedResult[resultMarkerAt] = 0xff;
                Reject<InvalidDataException>(() => CheckoutReceiptResultCodec.Decode(markedResult), "invalid result UTF-8 rejected strictly");

                byte[] badIntentCount = (byte[])intent.Clone();
                SetInt32LittleEndian(badIntentCount, 50, 101);
                Reject<InvalidDataException>(() => CheckoutReceiptIntentCodec.Decode(badIntentCount), "intent row count above 100 rejected");
                byte[] badResultCount = (byte[])result.Clone();
                SetInt32LittleEndian(badResultCount, 72, 101);
                Reject<InvalidDataException>(() => CheckoutReceiptResultCodec.Decode(badResultCount), "result line count above 100 rejected");

                var source = new List<string> { "before" };
                var snapshot = Outcome(CartAction.NewSet, source);
                source[0] = "after";
                Check(snapshot.Acquired.Count == 1 && snapshot.Acquired[0] == "before",
                    "result constructor isolates mutable acquired source");
                var row = new PartCartLine { definitionId = "positions", action = CartAction.NewUnits,
                    positions = new List<string> { "first", "second" } };
                var rows = CartRowsSnapshot.Capture(new[] { row });
                row.positions[0] = "changed";
                Check(rows.GetRow(0).PositionAt(0) == "first" && rows.GetRow(0).PositionAt(1) == "second",
                    "intent row snapshot isolates mutable ordered positions");
                Reject<InvalidDataException>(() => CheckoutReceiptIntentCodec.Decode(new byte[CheckoutReceiptIntentCodec.MaximumBytes + 1]), "over-limit intent rejected");
                Reject<InvalidDataException>(() => CheckoutReceiptResultCodec.Decode(new byte[CheckoutReceiptResultCodec.MaximumBytes + 1]), "over-limit result rejected");
            }

            static int Find(byte[] haystack, byte[] needle)
            {
                for (int i = 0; i <= haystack.Length - needle.Length; i++)
                {
                    int j = 0;
                    while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                    if (j == needle.Length) return i;
                }
                return -1;
            }

            static void SetInt32LittleEndian(byte[] bytes, int offset, int value)
            {
                bytes[offset] = (byte)value;
                bytes[offset + 1] = (byte)(value >> 8);
                bytes[offset + 2] = (byte)(value >> 16);
                bytes[offset + 3] = (byte)(value >> 24);
            }

            static int ReadInt32(byte[] bytes, int offset)
                => bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16 | bytes[offset + 3] << 24;

            static long ReadInt64(byte[] bytes, int offset)
            {
                ulong value = 0;
                for (int i = 0; i < 8; i++) value |= (ulong)bytes[offset + i] << (8 * i);
                return unchecked((long)value);
            }
        }

        public static void RunStandalone()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("S07 receipt body checks require Editor batch outside Play Mode.");
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "--draglab-s07-body-run");
            string run = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
            if (!run.StartsWith("diagnostic-", StringComparison.Ordinal) || run.Length <= "diagnostic-".Length ||
                run != Path.GetFileName(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Provide --draglab-s07-body-run diagnostic-<name>.");
            string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "../../reports/save-refactor/S07BODY", run));
            Directory.CreateDirectory(folder);
            string reportPath = Path.Combine(folder, "checkout-receipt-body-checks.txt");
            var report = new StringBuilder();
            var suite = new Suite(report);
            try
            {
                suite.IntentRoundTrips();
                suite.ResultRoundTrips();
                suite.DefensiveChecks();
                string status = "S07 checkout receipt body RESULT PASS count=" + suite.Count.ToString(CultureInfo.InvariantCulture);
                report.AppendLine(status);
                Debug.Log(status);
            }
            catch (Exception error)
            {
                report.AppendLine("S07 checkout receipt body RESULT FAIL count=" + suite.Count.ToString(CultureInfo.InvariantCulture));
                report.AppendLine(error.ToString());
                throw;
            }
            finally { File.WriteAllText(reportPath, report.ToString(), Utf8); }
        }
    }
}
#endif
