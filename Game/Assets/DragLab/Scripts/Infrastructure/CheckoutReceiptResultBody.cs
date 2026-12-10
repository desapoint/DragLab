using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DragLab.Domain.Mechanics;

namespace DragLab.Infrastructure
{
    internal enum CheckoutReceiptHoldDisposition
    {
        None = 0,
        Retained = 1,
        Released = 2
    }

    /// <summary>One ordered cart-line outcome retained for checkout acknowledgement.</summary>
    internal sealed class CheckoutReceiptLineOutcome
    {
        internal readonly CartAction Action;
        internal readonly int Net;
        internal readonly int Fee;
        internal readonly int LocalUnits;
        internal readonly int HeldUnits;
        internal readonly int ExpressUnits;
        internal readonly IReadOnlyList<string> Acquired;
        internal readonly IReadOnlyList<string> Disposed;
        internal readonly IReadOnlyList<string> Retained;

        internal CheckoutReceiptLineOutcome(CartAction action, int net, int fee, int localUnits, int heldUnits,
            int expressUnits, IEnumerable<string> acquired, IEnumerable<string> disposed, IEnumerable<string> retained)
        {
            Action = action; Net = net; Fee = fee; LocalUnits = localUnits; HeldUnits = heldUnits; ExpressUnits = expressUnits;
            Acquired = CopyIds(acquired, CheckoutReceiptResultCodec.MaximumAcquired, nameof(acquired));
            Disposed = CopyIds(disposed, CheckoutReceiptResultCodec.MaximumDisposed, nameof(disposed));
            Retained = CopyIds(retained, CheckoutReceiptResultCodec.MaximumRetained, nameof(retained));
        }

        static IReadOnlyList<string> CopyIds(IEnumerable<string> values, int maximum, string name)
        {
            if (values == null) throw new ArgumentNullException(name);
            var owned = values.Take(maximum + 1).ToArray();
            if (owned.Length > maximum) throw new InvalidDataException("Checkout identity count exceeds its bound.");
            return Array.AsReadOnly(owned);
        }
    }

    /// <summary>Immutable, exact outcome of a committed checkout.</summary>
    internal sealed class CheckoutReceiptResultBody
    {
        internal readonly string CarId;
        internal readonly string ReceiptId;
        internal readonly int CashBefore;
        internal readonly int CashAfter;
        internal readonly long LedgerBefore;
        internal readonly long LedgerAfter;
        internal readonly long CommitBefore;
        internal readonly long CommitAfter;
        internal readonly IReadOnlyList<CheckoutReceiptLineOutcome> Lines;
        internal readonly CheckoutReceiptHoldDisposition HoldDisposition;
        internal readonly CheckoutEngineSwap Swap;

        internal CheckoutReceiptResultBody(string carId, string receiptId, int cashBefore, int cashAfter,
            long ledgerBefore, long ledgerAfter, long commitBefore, long commitAfter,
            IEnumerable<CheckoutReceiptLineOutcome> lines, CheckoutReceiptHoldDisposition holdDisposition = CheckoutReceiptHoldDisposition.None,
            CheckoutEngineSwap swap = null)
        {
            CarId = carId; ReceiptId = receiptId; CashBefore = cashBefore; CashAfter = cashAfter;
            LedgerBefore = ledgerBefore; LedgerAfter = ledgerAfter; CommitBefore = commitBefore; CommitAfter = commitAfter;
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            var owned = lines.Take(CheckoutReceiptResultCodec.MaximumLines + 1).ToArray();
            if (owned.Length > CheckoutReceiptResultCodec.MaximumLines) throw new InvalidDataException("Checkout outcome exceeds its line bound.");
            Lines = Array.AsReadOnly(owned);
            HoldDisposition = holdDisposition;
            Swap = swap;
        }
    }

    /// <summary>Canonical bounded DCR1 encoding for a durable checkout result.</summary>
    internal static class CheckoutReceiptResultCodec
    {
        const int Magic = 0x31524344;
        const int SwapMagic = 0x32524344;
        internal const int MaximumLines = 100;
        internal const int MaximumAcquired = 99;
        internal const int MaximumDisposed = 257;
        internal const int MaximumRetained = 257;
        const int MaximumUnits = 99 * 256;
        const int MaximumTextBytes = CheckoutReceiptWireWriter.MaxTextBytes;
        static readonly System.Text.UTF8Encoding StrictUtf8 = new System.Text.UTF8Encoding(false, true);

        // Header (magic, two IDs, balances and four versions), line fixed data and all bounded UTF-8 IDs.
        internal const int MaximumV1Bytes = 4 + 2 * (4 + MaximumTextBytes) + 2 * 4 + 4 * 8 + 4 + 4 +
            MaximumLines * (6 * 4 + 3 * 4 + (MaximumAcquired + MaximumDisposed + MaximumRetained) * (4 + MaximumTextBytes));
        internal const int MaximumBytes = MaximumV1Bytes + 4 * (4 + MaximumTextBytes);

        internal static byte[] Encode(CheckoutReceiptResultBody value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            Validate(value);
            using (var writer = new CheckoutReceiptWireWriter(value.Swap == null ? MaximumV1Bytes : MaximumBytes))
            {
                writer.WriteInt(value.Swap == null ? Magic : SwapMagic); writer.WriteText(value.CarId); writer.WriteText(value.ReceiptId);
                writer.WriteInt(value.CashBefore); writer.WriteInt(value.CashAfter);
                writer.WriteLong(value.LedgerBefore); writer.WriteLong(value.LedgerAfter);
                writer.WriteLong(value.CommitBefore); writer.WriteLong(value.CommitAfter);
                if (value.Swap != null)
                {
                    writer.WriteText(value.Swap.EngineId);
                    writer.WriteText(value.Swap.TargetCarId);
                    writer.WriteText(value.Swap.ExpectedOutgoingEngineId);
                    writer.WriteText(value.Swap.OutgoingEngineId);
                }
                writer.WriteInt(value.Lines.Count);
                foreach (var line in value.Lines)
                {
                    writer.WriteInt((int)line.Action); writer.WriteInt(line.Net); writer.WriteInt(line.Fee);
                    writer.WriteInt(line.LocalUnits); writer.WriteInt(line.HeldUnits); writer.WriteInt(line.ExpressUnits);
                    WriteIds(writer, line.Acquired); WriteIds(writer, line.Disposed); WriteIds(writer, line.Retained);
                }
                writer.WriteInt((int)value.HoldDisposition);
                return writer.Finish();
            }
        }

        internal static CheckoutReceiptResultBody Decode(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 4) throw new InvalidDataException("Checkout result is truncated.");
            int observedMagic = bytes[0] | bytes[1] << 8 | bytes[2] << 16 | bytes[3] << 24;
            var reader = new CheckoutReceiptWireReader(bytes, observedMagic == SwapMagic ? MaximumBytes : MaximumV1Bytes);
            int magic = reader.ReadInt();
            if (magic != Magic && magic != SwapMagic) throw new InvalidDataException("Invalid checkout result magic.");
            string carId = reader.ReadText(), receiptId = reader.ReadText();
            int cashBefore = reader.ReadInt(), cashAfter = reader.ReadInt();
            long ledgerBefore = reader.ReadLong(), ledgerAfter = reader.ReadLong();
            long commitBefore = reader.ReadLong(), commitAfter = reader.ReadLong();
            CheckoutEngineSwap swap = magic == SwapMagic
                ? new CheckoutEngineSwap(reader.ReadText(), reader.ReadText(), reader.ReadText(), reader.ReadText()) : null;
            int count = reader.ReadCount(MaximumLines);
            if (count < 1 && swap == null) throw new InvalidDataException("Checkout result must contain at least one line.");
            var lines = new CheckoutReceiptLineOutcome[count];
            for (int i = 0; i < count; i++)
            {
                int action = reader.ReadInt();
                if (action < (int)CartAction.NewSet || action > (int)CartAction.Move)
                    throw new InvalidDataException("Unknown checkout cart action.");
                int net = reader.ReadInt(), fee = reader.ReadInt(), local = reader.ReadInt(), held = reader.ReadInt(), express = reader.ReadInt();
                lines[i] = new CheckoutReceiptLineOutcome((CartAction)action, net, fee, local, held, express,
                    ReadIds(ref reader, MaximumAcquired), ReadIds(ref reader, MaximumDisposed), ReadIds(ref reader, MaximumRetained));
            }
            var hold = (CheckoutReceiptHoldDisposition)reader.ReadInt();
            reader.RequireEnd();
            var result = new CheckoutReceiptResultBody(carId, receiptId, cashBefore, cashAfter,
                ledgerBefore, ledgerAfter, commitBefore, commitAfter, lines, hold, swap);
            Validate(result);
            return result;
        }

        static void WriteIds(CheckoutReceiptWireWriter writer, IReadOnlyList<string> ids)
        {
            writer.WriteInt(ids.Count);
            foreach (string id in ids) writer.WriteText(id);
        }

        static string[] ReadIds(ref CheckoutReceiptWireReader reader, int maximum)
        {
            int count = reader.ReadCount(maximum);
            var values = new string[count];
            for (int i = 0; i < count; i++) values[i] = reader.ReadText();
            return values;
        }

        internal static void Validate(CheckoutReceiptResultBody value)
        {
            if (!StateCommandIdentity.ValidToken(value.CarId, 192) || !StateCommandIdentity.ValidToken(value.ReceiptId, 192))
                throw Invalid("Checkout result has an invalid target or receipt identity.");
            if (value.CashBefore < 0 || value.CashAfter < 0) throw Invalid("Negative checkout balance.");
            if (!Enum.IsDefined(typeof(CheckoutReceiptHoldDisposition), value.HoldDisposition))
                throw Invalid("Unknown checkout hold disposition.");
            if (value.LedgerBefore < 0 || value.LedgerBefore == long.MaxValue ||
                value.LedgerAfter != checked(value.LedgerBefore + 1) ||
                value.CommitBefore < 0 || value.CommitBefore == long.MaxValue || value.CommitAfter != checked(value.CommitBefore + 1))
                throw Invalid("Checkout result versions must advance exactly once.");
            if (value.Lines == null || (value.Lines.Count < 1 && value.Swap == null) || value.Lines.Count > MaximumLines) throw Invalid("Checkout line count is outside its bound.");
            long totalNet = 0;
            foreach (var line in value.Lines)
            {
                if (line == null) throw Invalid("Checkout result contains a null line.");
                totalNet = checked(totalNet + (long)line.Net);
                ValidateLine(line);
            }
            if (checked((long)value.CashBefore - value.CashAfter) != totalNet) throw Invalid("Checkout net totals do not match the cash delta.");
        }

        static void ValidateLine(CheckoutReceiptLineOutcome line)
        {
            if (line.Action < CartAction.NewSet || line.Action > CartAction.Move) throw Invalid("Unknown checkout action.");
            if (line.LocalUnits < 0 || line.HeldUnits < 0 || line.ExpressUnits < 0 ||
                (long)line.LocalUnits + line.HeldUnits + line.ExpressUnits > MaximumUnits)
                throw Invalid("Checkout supply units are outside their bound.");
            ValidateIds(line.Acquired, MaximumAcquired, "acquired");
            ValidateIds(line.Disposed, MaximumDisposed, "disposed");
            ValidateIds(line.Retained, MaximumRetained, "retained");
            bool buy = line.Action == CartAction.NewSet || line.Action == CartAction.NewUnits || line.Action == CartAction.BuyUsed;
            bool sale = line.Action == CartAction.SellPart || line.Action == CartAction.SellUnit;
            if (buy)
            {
                if (line.Net < 0 || line.Fee < 0 || line.Fee > line.Net || line.Acquired.Count == 0 ||
                    line.Disposed.Count != 0 || (line.ExpressUnits == 0 && line.Fee != 0))
                    throw Invalid("Invalid purchase outcome.");
            }
            else if (sale)
            {
                if (line.Net > 0 || line.Fee != 0 || line.LocalUnits != 0 || line.HeldUnits != 0 || line.ExpressUnits != 0 ||
                    line.Disposed.Count == 0 || line.Acquired.Count != 0 || line.Retained.Count != 0)
                    throw Invalid("Invalid sale outcome.");
            }
            else if (line.Net != 0 || line.Fee != 0 || line.LocalUnits != 0 || line.HeldUnits != 0 || line.ExpressUnits != 0 ||
                line.Acquired.Count != 0 || line.Disposed.Count != 0 || line.Retained.Count == 0)
                throw Invalid("Invalid move outcome.");
        }

        static void ValidateIds(IReadOnlyList<string> ids, int maximum, string name)
        {
            if (ids == null || ids.Count > maximum) throw Invalid("Invalid " + name + " ID count.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                RequireId(id, name);
                if (!seen.Add(id)) throw Invalid("Duplicate " + name + " identity.");
            }
        }

        static void RequireId(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value)) throw Invalid("Invalid " + name + " identity.");
            try
            {
                if (StrictUtf8.GetByteCount(value) > MaximumTextBytes) throw Invalid("Invalid " + name + " identity.");
            }
            catch (System.Text.EncoderFallbackException error)
            {
                throw new InvalidDataException("Invalid UTF-8 " + name + " identity.", error);
            }
        }

        static InvalidDataException Invalid(string message) => new InvalidDataException(message);
    }
}
