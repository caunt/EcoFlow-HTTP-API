using System.Buffers;

namespace EcoFlow.Mqtt.Api.History.Blocks;

// The pieces the history is written with. Blocks are protobuf messages, see history.proto: variable-length integers and
// length-delimited fields are written the way protobuf does, so any protobuf parser can take a block apart.
internal static class HistoryCodec
{
    private const int LengthDelimited = 2;
    private const int MaximumScale = 9;
    private const int VariableInteger = 0;

    private static readonly long[] PowersOfTen = [1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000];

    public static long DecodeSigned(ulong value)
    {
        return long.CreateTruncating(value >> 1) ^ -long.CreateTruncating(value & 1);
    }

    public static ulong EncodeSigned(long value)
    {
        return ulong.CreateTruncating((value << 1) ^ (value >> 63));
    }

    // Reads one value token. A difference comes back with the difference, a new scale with the new mantissa.
    public static HistoryCode ReadToken(ReadOnlySpan<byte> values, ref int position, out long payload)
    {
        ulong token = ReadVariableInteger(values, ref position);

        if ((token & 1) is 0)
        {
            payload = DecodeSigned(token >> 1);

            return HistoryCode.Difference;
        }

        HistoryCode code = (HistoryCode)int.CreateTruncating(token >> 1);

        payload = code >= HistoryCode.Scale ? DecodeSigned(ReadVariableInteger(values, ref position)) : 0;

        return code;
    }

    public static ulong ReadVariableInteger(ReadOnlySpan<byte> bytes, ref int position)
    {
        ulong value = 0;
        int shift = 0;
        byte current;

        do
        {
            current = bytes[position++];
            value |= ulong.CreateTruncating(current & 0x7F) << shift;
            shift += 7;
        }
        while (current >= 0x80);

        return value;
    }

    public static HistoryValue ToValue(long mantissa, byte scale)
    {
        return scale is 0
            ? HistoryValue.FromInteger(mantissa)
            : HistoryValue.FromNumber(double.CreateChecked(mantissa) / PowersOfTen[scale]);
    }

    public static ulong Token(HistoryCode code)
    {
        return (ulong.CreateChecked((int)code) << 1) | 1;
    }

    // Finds the integer that, divided by a power of ten, gives back exactly the same number. Telemetry is decimal text
    // with a few fraction digits, so nearly every value fits and consecutive values differ by a small integer.
    public static bool TryGetMantissa(HistoryValue value, int minimumScale, out int scale, out long mantissa)
    {
        if (value.Kind is HistoryValueKind.Integer)
        {
            // An integer stays at the scale of its field only while the scaled value survives the division on read.
            bool fitsScale = Math.Abs(double.CreateChecked(value.Bits)) * PowersOfTen[minimumScale] <= HistoryValue.MaximumExactInteger;

            scale = fitsScale ? minimumScale : 0;
            mantissa = fitsScale ? value.Bits * PowersOfTen[minimumScale] : value.Bits;

            return true;
        }

        double number = value.Number;

        for (scale = minimumScale; scale <= MaximumScale; scale++)
        {
            double scaled = Math.Round(number * PowersOfTen[scale]);

            if (!(Math.Abs(scaled) <= HistoryValue.MaximumExactInteger))
                break;

            if (scaled / PowersOfTen[scale] == number)
            {
                mantissa = long.CreateTruncating(scaled);

                return true;
            }
        }

        scale = 0;
        mantissa = 0;

        return false;
    }

    public static void WriteField(IBufferWriter<byte> writer, int field, ReadOnlySpan<byte> payload)
    {
        WriteVariableInteger(writer, ulong.CreateChecked((field << 3) | LengthDelimited));
        WriteVariableInteger(writer, ulong.CreateChecked(payload.Length));
        writer.Write(payload);
    }

    public static void WriteField(IBufferWriter<byte> writer, int field, ulong value)
    {
        WriteVariableInteger(writer, ulong.CreateChecked((field << 3) | VariableInteger));
        WriteVariableInteger(writer, value);
    }

    public static void WriteVariableInteger(IBufferWriter<byte> writer, ulong value)
    {
        Span<byte> span = writer.GetSpan(sizeHint: 10);
        int count = 0;

        for (; value >= 0x80; value >>= 7)
            span[count++] = byte.CreateTruncating(value | 0x80);

        span[count] = byte.CreateTruncating(value);

        writer.Advance(count + 1);
    }
}
