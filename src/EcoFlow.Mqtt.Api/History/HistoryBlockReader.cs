using System.Buffers.Binary;
using System.Text;

namespace EcoFlow.Mqtt.Api.History;

// Reads blocks one after another, reusing the decoder state of every field between them.
internal sealed class HistoryBlockReader(int fieldCount)
{
    private readonly long[] _mantissas = new long[fieldCount];
    private readonly byte[] _scales = new byte[fieldCount];
    private readonly List<string> _texts = [];

    // The block being read and how far into its streams of field ids, times and values the reader is.
    private ReadOnlyMemory<byte> _data;
    private int _fieldsPosition;
    private int _timesPosition;
    private int _valuesPosition;

    // How far the reader is into the strings and the numbers that values point at.
    private int _numbersPosition;
    private int _textIndex;

    // The change read last, which the next one is measured from.
    private int _fieldId;
    private int _remainingChanges;
    private long _time;

    // Reads the keyframe into the values, indexed by field id. Fields that did not exist yet are left missing.
    public void Open(HistoryBlock block, Span<HistoryValue> values)
    {
        Array.Clear(_mantissas);
        Array.Clear(_scales);
        _texts.Clear();

        _data = block.Decompress();
        _textIndex = 0;

        // The first change is measured from the start of the block.
        _remainingChanges = block.ChangeCount;
        _fieldId = 0;
        _time = block.StartTime;

        ReadOnlySpan<byte> data = _data.Span;
        int position = 0;

        // Every field of the message is length-delimited; the reader remembers where each one starts.
        while (position < data.Length)
        {
            ulong tag = HistoryCodec.ReadVariableInteger(data, ref position);
            int length = int.CreateChecked(HistoryCodec.ReadVariableInteger(data, ref position));

            switch ((HistoryBlockField)(tag >> 3))
            {
                case HistoryBlockField.Values:
                    {
                        _valuesPosition = position;

                        break;
                    }
                case HistoryBlockField.FieldDeltas:
                    {
                        _fieldsPosition = position;

                        break;
                    }
                case HistoryBlockField.TimeDeltas:
                    {
                        _timesPosition = position;

                        break;
                    }
                case HistoryBlockField.Texts:
                    {
                        _texts.Add(Encoding.UTF8.GetString(data.Slice(position, length)));

                        break;
                    }
                case HistoryBlockField.Numbers:
                    {
                        _numbersPosition = position;

                        break;
                    }
                default:
                    break;
            }

            position += length;
        }

        values.Clear();

        for (int fieldId = 0; fieldId < block.KeyframeCount; fieldId++)
            values[fieldId] = Read(fieldId);
    }

    public bool TryRead(out long time, out int fieldId, out HistoryValue value)
    {
        if (_remainingChanges is 0)
        {
            time = 0;
            fieldId = 0;
            value = default;

            return false;
        }

        ReadOnlySpan<byte> data = _data.Span;

        _remainingChanges--;
        _time += long.CreateChecked(HistoryCodec.ReadVariableInteger(data, ref _timesPosition));
        _fieldId += int.CreateChecked(HistoryCodec.DecodeSigned(HistoryCodec.ReadVariableInteger(data, ref _fieldsPosition)));

        // Time and field are stored as the difference from the change before.
        time = _time;
        fieldId = _fieldId;
        value = Read(_fieldId);

        return true;
    }

    private HistoryValue Read(int fieldId)
    {
        ReadOnlySpan<byte> data = _data.Span;
        ulong token = HistoryCodec.ReadVariableInteger(data, ref _valuesPosition);

        if ((token & 1) is 0)
        {
            _mantissas[fieldId] = unchecked(_mantissas[fieldId] + HistoryCodec.DecodeSigned(token >> 1));

            return HistoryCodec.ToValue(_mantissas[fieldId], _scales[fieldId]);
        }

        int code = int.CreateTruncating(token >> 1);

        switch ((HistoryCode)code)
        {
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
                {
                    long bits = BinaryPrimitives.ReadInt64LittleEndian(data[_numbersPosition..]);

                    _numbersPosition += sizeof(long);

                    return new HistoryValue(HistoryValueKind.Number, bits);
                }
            default:
                {
                    _scales[fieldId] = byte.CreateChecked(code - (int)HistoryCode.Scale);
                    _mantissas[fieldId] = HistoryCodec.DecodeSigned(HistoryCodec.ReadVariableInteger(data, ref _valuesPosition));

                    return HistoryCodec.ToValue(_mantissas[fieldId], _scales[fieldId]);
                }
        }
    }
}
