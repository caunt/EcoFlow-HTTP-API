namespace EcoFlow.Mqtt.Api.History.Blocks;

// The field numbers of the BlockData message in history.proto.
internal enum HistoryBlockField
{
    Values = 1,
    ChangeCounts = 2,
    Predictions = 3,
    UpdateGaps = 4,
    UpdateTimeDeltas = 5,
    Texts = 6,
    Numbers = 7
}
