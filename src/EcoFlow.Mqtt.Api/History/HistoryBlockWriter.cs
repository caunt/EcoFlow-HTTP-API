using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace EcoFlow.Mqtt.Api.History;

// Collects the changes of the block that is still open. It is not compressed until it is full.
internal sealed class HistoryBlockWriter
{
    private const ulong MaximumDelta = ulong.MaxValue >> 1;

    // One buffer for every stream of the BlockData message: field ids, times and values.
    private readonly ArrayBufferWriter<byte> _fields = new();
    private readonly ArrayBufferWriter<byte> _times = new();
    private readonly ArrayBufferWriter<byte> _values = new();

    // The strings and the numbers that values point at.
    private readonly ArrayBufferWriter<byte> _numbers = new();
    private readonly ArrayBufferWriter<byte> _texts = new();

    // The decimal scale and the last value of every field, which the next value is written against.
    private long[] _mantissas = [];
    private byte[] _scales = [];

    // What the next change is measured from, and where the changes start after the keyframe.
    private long _endTime;
    private int _fieldId;
    private int _keyframeCount;
    private int _keyframeLength;

    public int ChangesLength => _values.WrittenCount - _keyframeLength + _fields.WrittenCount + _times.WrittenCount;
    public int Size => _values.Capacity + _fields.Capacity + _times.Capacity + _texts.Capacity + _numbers.Capacity + (_mantissas.Length * sizeof(long)) + _scales.Length;

    public int ChangeCount { get; private set; }
    public bool IsStarted { get; private set; }
    public long StartTime { get; private set; }

    public void Append(long time, int fieldId, HistoryValue value)
    {
        Grow(fieldId + 1);
        HistoryCodec.WriteVariableInteger(_times, ulong.CreateChecked(time - _endTime));
        HistoryCodec.WriteVariableInteger(_fields, HistoryCodec.EncodeSigned(fieldId - _fieldId));
        Write(value, fieldId);

        _fieldId = fieldId;
        _endTime = time;
        ChangeCount++;
    }

    public void Start(long time, ReadOnlySpan<HistoryValue> keyframe)
    {
        _values.ResetWrittenCount();
        _fields.ResetWrittenCount();
        _times.ResetWrittenCount();
        _texts.ResetWrittenCount();

        // Every field starts over, so the block can be read without the ones before it.
        _numbers.ResetWrittenCount();
        Array.Clear(_mantissas);
        Array.Clear(_scales);
        Grow(keyframe.Length);

        for (int fieldId = 0; fieldId < keyframe.Length; fieldId++)
            Write(keyframe[fieldId], fieldId);

        // Where the changes start, and what the first of them is measured from.
        _keyframeLength = _values.WrittenCount;
        _keyframeCount = keyframe.Length;
        _fieldId = 0;
        _endTime = time;

        // Nothing has changed yet.
        StartTime = time;
        ChangeCount = 0;
        IsStarted = true;
    }

    public HistoryBlock ToBlock()
    {
        ArrayBufferWriter<byte> data = new(_values.WrittenCount + _fields.WrittenCount + _times.WrittenCount + _texts.WrittenCount + _numbers.WrittenCount + 32);

        HistoryCodec.WriteField(data, (int)HistoryBlockField.Values, _values.WrittenSpan);
        HistoryCodec.WriteField(data, (int)HistoryBlockField.FieldDeltas, _fields.WrittenSpan);
        HistoryCodec.WriteField(data, (int)HistoryBlockField.TimeDeltas, _times.WrittenSpan);

        // Texts are already written as one field each.
        data.Write(_texts.WrittenSpan);
        HistoryCodec.WriteField(data, (int)HistoryBlockField.Numbers, _numbers.WrittenSpan);

        return new HistoryBlock(StartTime,
            _endTime,
            _keyframeCount,
            ChangeCount,
            data.WrittenCount,
            data.WrittenSpan.ToArray(),
            IsCompressed: false);
    }

    private void Grow(int fieldCount)
    {
        if (fieldCount <= _mantissas.Length)
            return;

        int capacity = Math.Max(fieldCount, _mantissas.Length * 2);

        Array.Resize(ref _mantissas, capacity);
        Array.Resize(ref _scales, capacity);
    }

    private void Write(HistoryValue value, int fieldId)
    {
        switch (value.Kind)
        {
            case HistoryValueKind.Missing:
                {
                    HistoryCodec.WriteVariableInteger(_values, HistoryCodec.Token(HistoryCode.Missing));

                    return;
                }
            case HistoryValueKind.Null:
                {
                    HistoryCodec.WriteVariableInteger(_values, HistoryCodec.Token(HistoryCode.Null));

                    return;
                }
            case HistoryValueKind.False:
                {
                    HistoryCodec.WriteVariableInteger(_values, HistoryCodec.Token(HistoryCode.False));

                    return;
                }
            case HistoryValueKind.True:
                {
                    HistoryCodec.WriteVariableInteger(_values, HistoryCodec.Token(HistoryCode.True));

                    return;
                }
            case HistoryValueKind.Text:
                {
                    HistoryCodec.WriteVariableInteger(_values, HistoryCodec.Token(HistoryCode.Text));

                    HistoryCodec.WriteField(_texts,
                        (int)HistoryBlockField.Texts,
                        Encoding.UTF8.GetBytes(value.Text ?? string.Empty));

                    return;
                }
            default:
                break;
        }

        if (!HistoryCodec.TryGetMantissa(value, _scales[fieldId], out int scale, out long mantissa))
        {
            // No decimal with a few digits gives this number back, so its bits are kept as they are.
            HistoryCodec.WriteVariableInteger(_values, HistoryCodec.Token(HistoryCode.Number));
            BinaryPrimitives.WriteInt64LittleEndian(_numbers.GetSpan(sizeof(long)), value.Bits);
            _numbers.Advance(sizeof(long));

            return;
        }

        ulong delta = HistoryCodec.EncodeSigned(unchecked(mantissa - _mantissas[fieldId]));

        if (scale == _scales[fieldId] && delta <= MaximumDelta)
        {
            HistoryCodec.WriteVariableInteger(_values, delta << 1);
        }
        else
        {
            HistoryCodec.WriteVariableInteger(_values, HistoryCodec.Token((HistoryCode)((int)HistoryCode.Scale + scale)));
            HistoryCodec.WriteVariableInteger(_values, HistoryCodec.EncodeSigned(mantissa));
        }

        _mantissas[fieldId] = mantissa;
        _scales[fieldId] = byte.CreateChecked(scale);
    }
}
