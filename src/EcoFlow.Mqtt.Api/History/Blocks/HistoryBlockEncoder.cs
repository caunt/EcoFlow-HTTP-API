using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace EcoFlow.Mqtt.Api.History.Blocks;

// Lays the changes of a block out the way they compress best, see history.proto: the changes of a field next to each
// other, every field with the prediction that suits its values, and a time kept once for all the changes that share it.
internal static class HistoryBlockEncoder
{
    private static readonly HistoryPrediction[] Predictions = [HistoryPrediction.Difference, HistoryPrediction.DifferenceOfDifferences, HistoryPrediction.ElapsedTime];

    // Takes the changes in the order they happened.
    public static HistoryBlock Encode(long startTime,
        long endTime,
        ReadOnlySpan<HistoryValue> keyframe,
        ReadOnlySpan<long> times,
        ReadOnlySpan<int> fieldIds,
        ReadOnlySpan<HistoryValue> values)
    {
        int fieldCount = keyframe.Length;

        foreach (int fieldId in fieldIds)
            fieldCount = Math.Max(fieldCount, fieldId + 1);

        // Changes that share a time are one update, and only updates have a time.
        ArrayBufferWriter<byte> updateTimes = new();
        int[] updates = new int[times.Length];
        int updateCount = 0;
        long updateTime = startTime;

        for (int index = 0; index < times.Length; index++)
        {
            if (index is 0 || times[index] != updateTime)
            {
                HistoryCodec.WriteVariableInteger(updateTimes, ulong.CreateChecked(times[index] - updateTime));

                updateTime = times[index];
                updateCount++;
            }

            updates[index] = updateCount - 1;
        }

        int[] changeCounts = new int[fieldCount];

        foreach (int fieldId in fieldIds)
            changeCounts[fieldId]++;

        int[] order = Group(fieldIds, changeCounts);

        // The same changes are written once with every prediction, and each field keeps the shortest result.
        HistoryValueWriter[] writers = new HistoryValueWriter[Predictions.Length];

        for (int index = 0; index < writers.Length; index++)
            writers[index] = Start(startTime, keyframe, fieldCount);

        ArrayBufferWriter<byte> tokens = new();
        ArrayBufferWriter<byte> counts = new();
        ArrayBufferWriter<byte> predictions = new();
        ArrayBufferWriter<byte> gaps = new();

        tokens.Write(writers[0].Tokens.WrittenSpan);

        for (int fieldId = 0, position = 0; fieldId < fieldCount; position += changeCounts[fieldId++])
        {
            ReadOnlySpan<int> changes = order.AsSpan(position, changeCounts[fieldId]);
            int shortest = 0;
            int shortestLength = int.MaxValue;

            for (int index = 0; index < writers.Length; index++)
            {
                int start = writers[index].Tokens.WrittenCount;

                foreach (int change in changes)
                    writers[index].Write(values[change], fieldId, Predictions[index], times[change]);

                int length = writers[index].Tokens.WrittenCount - start;

                if (length >= shortestLength)
                    continue;

                shortest = index;
                shortestLength = length;
            }

            tokens.Write(writers[shortest].Tokens.WrittenSpan[^shortestLength..]);
            HistoryCodec.WriteVariableInteger(counts, ulong.CreateChecked(changes.Length));
            HistoryCodec.WriteVariableInteger(predictions, ulong.CreateChecked((int)Predictions[shortest]));

            // Where a change belongs in time: how many updates passed since the field changed last.
            int update = 0;

            foreach (int change in changes)
            {
                HistoryCodec.WriteVariableInteger(gaps, ulong.CreateChecked(updates[change] - update));

                update = updates[change];
            }
        }

        ArrayBufferWriter<byte> data = new();

        HistoryCodec.WriteField(data, (int)HistoryBlockField.Values, tokens.WrittenSpan);
        HistoryCodec.WriteField(data, (int)HistoryBlockField.ChangeCounts, counts.WrittenSpan);
        HistoryCodec.WriteField(data, (int)HistoryBlockField.Predictions, predictions.WrittenSpan);

        // When every change happened.
        HistoryCodec.WriteField(data, (int)HistoryBlockField.UpdateGaps, gaps.WrittenSpan);
        HistoryCodec.WriteField(data, (int)HistoryBlockField.UpdateTimeDeltas, updateTimes.WrittenSpan);

        // Strings and numbers do not depend on the prediction, so every writer holds the same ones.
        foreach (string text in writers[0].Texts)
            HistoryCodec.WriteField(data, (int)HistoryBlockField.Texts, Encoding.UTF8.GetBytes(text));

        byte[] numbers = new byte[writers[0].Numbers.Count * sizeof(long)];

        for (int index = 0; index < writers[0].Numbers.Count; index++)
            BinaryPrimitives.WriteInt64LittleEndian(numbers.AsSpan(index * sizeof(long)), writers[0].Numbers[index]);

        HistoryCodec.WriteField(data, (int)HistoryBlockField.Numbers, numbers);

        return new HistoryBlock(startTime,
            endTime,
            keyframe.Length,
            times.Length,
            data.WrittenCount,
            data.WrittenSpan.ToArray(),
            IsCompressed: false);
    }

    // The indexes of the changes, those of the first field first, and for every field in the order they happened.
    private static int[] Group(ReadOnlySpan<int> fieldIds, ReadOnlySpan<int> changeCounts)
    {
        int[] positions = new int[changeCounts.Length];
        int[] order = new int[fieldIds.Length];

        for (int fieldId = 1; fieldId < positions.Length; fieldId++)
            positions[fieldId] = positions[fieldId - 1] + changeCounts[fieldId - 1];

        for (int index = 0; index < fieldIds.Length; index++)
            order[positions[fieldIds[index]]++] = index;

        return order;
    }

    private static HistoryValueWriter Start(long startTime, ReadOnlySpan<HistoryValue> keyframe, int fieldCount)
    {
        HistoryValueWriter writer = new();

        writer.Reset(fieldCount, startTime);

        for (int fieldId = 0; fieldId < keyframe.Length; fieldId++)
            writer.Write(keyframe[fieldId], fieldId, HistoryPrediction.Difference, startTime);

        writer.ClearPredictions();

        return writer;
    }
}
