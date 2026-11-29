using System.Buffers;

namespace EcoFlow.Mqtt.Api.History.Blocks;

// Collects the changes of the block that is still open, in the order they arrive. They are put in the layout blocks are
// kept in, and compressed, once the block is full.
internal sealed class HistoryBlockWriter
{
    private readonly ArrayBufferWriter<byte> _fields = new();
    private readonly ArrayBufferWriter<byte> _times = new();
    private readonly HistoryValueWriter _values = new();

    // What the next change is measured from, and where the changes start after the keyframe.
    private long _endTime;
    private int _fieldCount;
    private int _fieldId;
    private int _keyframeCount;

    // How many bytes of the values are the keyframe.
    private int _keyframeLength;

    public int ChangesLength => _values.Tokens.WrittenCount - _keyframeLength + _fields.WrittenCount + _times.WrittenCount;
    public int Size => _values.Size + _fields.Capacity + _times.Capacity;

    public int ChangeCount { get; private set; }
    public bool IsStarted { get; private set; }
    public long StartTime { get; private set; }

    public void Append(long time, int fieldId, HistoryValue value)
    {
        HistoryCodec.WriteVariableInteger(_times, ulong.CreateChecked(time - _endTime));
        HistoryCodec.WriteVariableInteger(_fields, HistoryCodec.EncodeSigned(fieldId - _fieldId));
        _values.Write(value, fieldId, HistoryPrediction.Difference, time);

        _fieldCount = Math.Max(_fieldCount, fieldId + 1);
        _fieldId = fieldId;
        _endTime = time;
        ChangeCount++;
    }

    public void Start(long time, ReadOnlySpan<HistoryValue> keyframe)
    {
        _values.Reset(keyframe.Length, time);
        _fields.ResetWrittenCount();
        _times.ResetWrittenCount();

        for (int fieldId = 0; fieldId < keyframe.Length; fieldId++)
            _values.Write(keyframe[fieldId], fieldId, HistoryPrediction.Difference, time);

        // Where the changes start, and what the first of them is measured from.
        _keyframeLength = _values.Tokens.WrittenCount;
        _keyframeCount = keyframe.Length;
        _fieldCount = keyframe.Length;
        _fieldId = 0;

        // Nothing has changed yet.
        _endTime = time;
        StartTime = time;
        ChangeCount = 0;
        IsStarted = true;
    }

    // Reads the changes back and lays them out the way blocks are kept, see HistoryBlockEncoder.
    public HistoryBlock ToBlock()
    {
        HistoryValue[] keyframe = new HistoryValue[_keyframeCount];
        long[] times = new long[ChangeCount];
        int[] fieldIds = new int[ChangeCount];
        HistoryValue[] values = new HistoryValue[ChangeCount];

        // The open block is written with plain differences, in the order the changes arrived.
        HistoryValueReader reader = new(_fieldCount);
        ReadOnlySpan<byte> tokens = _values.Tokens.WrittenSpan;

        reader.Reset(StartTime, _values.Texts, _values.Numbers);

        for (int fieldId = 0; fieldId < keyframe.Length; fieldId++)
            keyframe[fieldId] = reader.Read(tokens, fieldId, HistoryPrediction.Difference, StartTime);

        int fieldsPosition = 0;
        int timesPosition = 0;
        int currentFieldId = 0;
        long currentTime = StartTime;

        for (int index = 0; index < ChangeCount; index++)
        {
            currentTime += long.CreateChecked(HistoryCodec.ReadVariableInteger(_times.WrittenSpan, ref timesPosition));
            currentFieldId += int.CreateChecked(HistoryCodec.DecodeSigned(HistoryCodec.ReadVariableInteger(_fields.WrittenSpan, ref fieldsPosition)));

            // Time and field are kept as the difference from the change before.
            times[index] = currentTime;
            fieldIds[index] = currentFieldId;
            values[index] = reader.Read(tokens, currentFieldId, HistoryPrediction.Difference, currentTime);
        }

        return HistoryBlockEncoder.Encode(StartTime, _endTime, keyframe, times, fieldIds, values);
    }
}
