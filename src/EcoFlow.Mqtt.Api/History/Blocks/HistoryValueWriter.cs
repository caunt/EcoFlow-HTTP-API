using System.Buffers;

namespace EcoFlow.Mqtt.Api.History.Blocks;

// Writes value tokens. Every field has a decimal scale and a last value, and a number is written as its difference from
// that value, or as how far that difference is from what was predicted.
internal sealed class HistoryValueWriter
{
    private const ulong MaximumResidual = ulong.MaxValue >> 1;

    // What is known of every field: its last value, the last change of it, and when that was.
    private long[] _deltas = [];
    private long[] _mantissas = [];
    private byte[] _scales = [];
    private long[] _times = [];

    // The time a field that appears later starts from.
    private long _startTime;

    public List<long> Numbers { get; } = [];
    public int Size => Tokens.Capacity + (Numbers.Capacity * sizeof(long)) + TextLength + (_mantissas.Length * ((sizeof(long) * 3) + sizeof(byte)));
    public List<string> Texts { get; } = [];
    public ArrayBufferWriter<byte> Tokens { get; } = new();

    public int TextLength { get; private set; }

    // How far a change is from what the prediction expected.
    public static long Predict(HistoryPrediction prediction, long delta, long previousDelta, long elapsed)
    {
        return prediction switch
        {
            HistoryPrediction.DifferenceOfDifferences => unchecked(delta - previousDelta),
            HistoryPrediction.ElapsedTime => unchecked(delta - elapsed),
            _ => delta
        };
    }

    // The keyframe is over: no field has changed in this block yet.
    public void ClearPredictions()
    {
        Array.Clear(_deltas);
    }

    public void Reset(int fieldCount, long startTime)
    {
        Tokens.ResetWrittenCount();
        Texts.Clear();
        Numbers.Clear();
        Grow(fieldCount);

        // Every field starts over, so a block can be read without the ones before it.
        Array.Clear(_mantissas);
        Array.Clear(_scales);
        Array.Clear(_deltas);
        Array.Fill(_times, startTime);

        _startTime = startTime;
        TextLength = 0;
    }

    public void Write(HistoryValue value, int fieldId, HistoryPrediction prediction, long time)
    {
        Grow(fieldId + 1);

        long elapsed = time - _times[fieldId];

        _times[fieldId] = time;

        switch (value.Kind)
        {
            case HistoryValueKind.Missing:
                {
                    HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.Token(HistoryCode.Missing));

                    return;
                }
            case HistoryValueKind.Null:
                {
                    HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.Token(HistoryCode.Null));

                    return;
                }
            case HistoryValueKind.False:
                {
                    HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.Token(HistoryCode.False));

                    return;
                }
            case HistoryValueKind.True:
                {
                    HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.Token(HistoryCode.True));

                    return;
                }
            case HistoryValueKind.Text:
                {
                    HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.Token(HistoryCode.Text));
                    Texts.Add(value.Text ?? string.Empty);

                    TextLength += (value.Text?.Length ?? 0) * sizeof(char);

                    return;
                }
            default:
                break;
        }

        if (!HistoryCodec.TryGetMantissa(value, _scales[fieldId], out int scale, out long mantissa))
        {
            // No decimal with a few digits gives this number back, so its bits are kept as they are.
            HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.Token(HistoryCode.Number));
            Numbers.Add(value.Bits);

            return;
        }

        long delta = unchecked(mantissa - _mantissas[fieldId]);
        ulong residual = HistoryCodec.EncodeSigned(Predict(prediction, delta, _deltas[fieldId], elapsed));
        bool isDifference = scale == _scales[fieldId] && residual <= MaximumResidual;

        if (isDifference)
        {
            HistoryCodec.WriteVariableInteger(Tokens, residual << 1);
        }
        else
        {
            HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.Token((HistoryCode)((int)HistoryCode.Scale + scale)));
            HistoryCodec.WriteVariableInteger(Tokens, HistoryCodec.EncodeSigned(mantissa));
        }

        // A value written whole starts the prediction over.
        _deltas[fieldId] = isDifference ? delta : 0;
        _mantissas[fieldId] = mantissa;
        _scales[fieldId] = byte.CreateChecked(scale);
    }

    private void Grow(int fieldCount)
    {
        if (fieldCount <= _mantissas.Length)
            return;

        int capacity = Math.Max(fieldCount, _mantissas.Length * 2);
        int previousCapacity = _times.Length;

        Array.Resize(ref _mantissas, capacity);
        Array.Resize(ref _scales, capacity);
        Array.Resize(ref _deltas, capacity);
        Array.Resize(ref _times, capacity);

        // A field that appears later has not changed in this block yet, like every field at its start.
        Array.Fill(_times, _startTime, previousCapacity, capacity - previousCapacity);
    }
}
