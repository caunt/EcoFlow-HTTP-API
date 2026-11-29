using System.Buffers.Binary;
using System.Text;

namespace EcoFlow.Mqtt.Api.History.Blocks;

// Reads blocks one after another. A block keeps the changes of every field together, so it is read whole and its
// changes are then given back in the order they happened.
internal sealed class HistoryBlockReader(int fieldCount)
{
    private readonly List<long> _numbers = [];
    private readonly List<string> _texts = [];
    private readonly HistoryValueReader _values = new(fieldCount);

    // The changes of the block, field after field: the field, the update it belongs to and the value.
    private int[] _fieldIds = [];
    private HistoryValue[] _changes = [];
    private int[] _updates = [];

    // The time of every update, and the changes in the order they happened.
    private int[] _order = [];
    private int _changeCount;
    private int _index;
    private long[] _updateTimes = [];

    // Reads the keyframe into the values, indexed by field id. Fields that did not exist yet are left missing.
    public void Open(HistoryBlock block, Span<HistoryValue> values)
    {
        ReadOnlySpan<byte> data = block.Decompress().Span;
        ReadOnlySpan<byte> tokens = default;
        ReadOnlySpan<byte> counts = default;
        ReadOnlySpan<byte> predictions = default;

        // When every change happened, and the numbers that values point at.
        ReadOnlySpan<byte> gaps = default;
        ReadOnlySpan<byte> timeDeltas = default;
        ReadOnlySpan<byte> numbers = default;
        int position = 0;

        _texts.Clear();
        _numbers.Clear();

        // Every field of the message is length-delimited.
        while (position < data.Length)
        {
            ulong tag = HistoryCodec.ReadVariableInteger(data, ref position);
            int length = int.CreateChecked(HistoryCodec.ReadVariableInteger(data, ref position));
            ReadOnlySpan<byte> payload = data.Slice(position, length);

            switch ((HistoryBlockField)(tag >> 3))
            {
                case HistoryBlockField.Values:
                    {
                        tokens = payload;

                        break;
                    }
                case HistoryBlockField.ChangeCounts:
                    {
                        counts = payload;

                        break;
                    }
                case HistoryBlockField.Predictions:
                    {
                        predictions = payload;

                        break;
                    }
                case HistoryBlockField.UpdateGaps:
                    {
                        gaps = payload;

                        break;
                    }
                case HistoryBlockField.UpdateTimeDeltas:
                    {
                        timeDeltas = payload;

                        break;
                    }
                case HistoryBlockField.Texts:
                    {
                        _texts.Add(Encoding.UTF8.GetString(payload));

                        break;
                    }
                case HistoryBlockField.Numbers:
                    {
                        numbers = payload;

                        break;
                    }
                default:
                    break;
            }

            position += length;
        }

        for (; !numbers.IsEmpty; numbers = numbers[sizeof(long)..])
            _numbers.Add(BinaryPrimitives.ReadInt64LittleEndian(numbers));

        Grow(block.ChangeCount);

        int updateCount = ReadUpdateTimes(timeDeltas, block.StartTime);

        _values.Reset(block.StartTime, _texts, _numbers);
        values.Clear();

        for (int fieldId = 0; fieldId < block.KeyframeCount; fieldId++)
            values[fieldId] = _values.Read(tokens, fieldId, HistoryPrediction.Difference, block.StartTime);

        _values.ClearPredictions();

        // The changes, field after field.
        int countsPosition = 0;
        int predictionsPosition = 0;
        int gapsPosition = 0;
        int changeCount = 0;

        for (int fieldId = 0; countsPosition < counts.Length; fieldId++)
        {
            int count = int.CreateChecked(HistoryCodec.ReadVariableInteger(counts, ref countsPosition));
            HistoryPrediction prediction = (HistoryPrediction)int.CreateChecked(HistoryCodec.ReadVariableInteger(predictions, ref predictionsPosition));
            int update = 0;

            for (int index = 0; index < count; index++, changeCount++)
            {
                update += int.CreateChecked(HistoryCodec.ReadVariableInteger(gaps, ref gapsPosition));
                _fieldIds[changeCount] = fieldId;
                _updates[changeCount] = update;
                _changes[changeCount] = _values.Read(tokens, fieldId, prediction, _updateTimes[update]);
            }
        }

        _changeCount = changeCount;
        _index = 0;

        Order(updateCount);
    }

    public bool TryRead(out long time, out int fieldId, out HistoryValue value)
    {
        if (_index >= _changeCount)
        {
            time = 0;
            fieldId = 0;
            value = default;

            return false;
        }

        int change = _order[_index++];

        time = _updateTimes[_updates[change]];
        fieldId = _fieldIds[change];
        value = _changes[change];

        return true;
    }

    private void Grow(int changeCount)
    {
        if (changeCount <= _changes.Length)
            return;

        _fieldIds = new int[changeCount];
        _updates = new int[changeCount];
        _changes = new HistoryValue[changeCount];

        // There are never more updates than changes.
        _order = new int[changeCount];
        _updateTimes = new long[changeCount];
    }

    // Puts the changes in the order of their updates. Changes of one update stay in the order of their fields.
    private void Order(int updateCount)
    {
        int[] positions = new int[updateCount + 1];

        for (int change = 0; change < _changeCount; change++)
            positions[_updates[change] + 1]++;

        for (int update = 1; update < positions.Length; update++)
            positions[update] += positions[update - 1];

        for (int change = 0; change < _changeCount; change++)
            _order[positions[_updates[change]]++] = change;
    }

    private int ReadUpdateTimes(ReadOnlySpan<byte> timeDeltas, long startTime)
    {
        int updateCount = 0;
        int position = 0;
        long time = startTime;

        while (position < timeDeltas.Length)
        {
            time += long.CreateChecked(HistoryCodec.ReadVariableInteger(timeDeltas, ref position));
            _updateTimes[updateCount++] = time;
        }

        return updateCount;
    }
}
