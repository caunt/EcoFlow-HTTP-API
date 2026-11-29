namespace EcoFlow.Mqtt.Api.History.Blocks;

// Reads the value tokens that HistoryValueWriter writes, keeping the same state for every field.
internal sealed class HistoryValueReader(int fieldCount)
{
    private readonly long[] _deltas = new long[fieldCount];
    private readonly long[] _mantissas = new long[fieldCount];
    private readonly byte[] _scales = new byte[fieldCount];
    private readonly long[] _times = new long[fieldCount];

    // The strings and numbers that tokens point at, taken in the order they are met.
    private IReadOnlyList<long> _numbers = [];
    private int _numberIndex;
    private int _textIndex;
    private IReadOnlyList<string> _texts = [];

    // How far into the tokens the reader is.
    private int _position;

    // The keyframe is over: no field has changed in this block yet.
    public void ClearPredictions()
    {
        Array.Clear(_deltas);
    }

    public HistoryValue Read(ReadOnlySpan<byte> tokens, int fieldId, HistoryPrediction prediction, long time)
    {
        long elapsed = time - _times[fieldId];

        _times[fieldId] = time;

        HistoryCode code = HistoryCodec.ReadToken(tokens, ref _position, out long payload);

        switch (code)
        {
            case HistoryCode.Difference:
                {
                    long delta = prediction switch
                    {
                        HistoryPrediction.DifferenceOfDifferences => unchecked(payload + _deltas[fieldId]),
                        HistoryPrediction.ElapsedTime => unchecked(payload + elapsed),
                        _ => payload
                    };

                    _deltas[fieldId] = delta;
                    _mantissas[fieldId] = unchecked(_mantissas[fieldId] + delta);

                    return HistoryCodec.ToValue(_mantissas[fieldId], _scales[fieldId]);
                }
            case HistoryCode.Missing:
                return default;
            case HistoryCode.Null:
                return new HistoryValue(HistoryValueKind.Null);
            case HistoryCode.False:
                return new HistoryValue(HistoryValueKind.False);
            case HistoryCode.True:
                return new HistoryValue(HistoryValueKind.True);
            case HistoryCode.Text:
                return HistoryValue.FromText(_texts[_textIndex++]);
            case HistoryCode.Number:
                return new HistoryValue(HistoryValueKind.Number, _numbers[_numberIndex++]);
            default:
                {
                    // A value written whole starts the prediction over.
                    _scales[fieldId] = byte.CreateChecked((int)code - (int)HistoryCode.Scale);
                    _mantissas[fieldId] = payload;
                    _deltas[fieldId] = 0;

                    return HistoryCodec.ToValue(_mantissas[fieldId], _scales[fieldId]);
                }
        }
    }

    public void Reset(long startTime, IReadOnlyList<string> texts, IReadOnlyList<long> numbers)
    {
        Array.Clear(_mantissas);
        Array.Clear(_scales);
        Array.Clear(_deltas);
        Array.Fill(_times, startTime);

        // Every block has its own strings and numbers.
        _texts = texts;
        _numbers = numbers;
        _textIndex = 0;
        _numberIndex = 0;

        // The tokens are read from their start.
        _position = 0;
    }
}
