namespace EcoFlow.Mqtt.Api.History;

// The field numbers of the BlockData message in history.proto.
internal enum HistoryBlockField
{
    Values = 1,
    FieldDeltas = 2,
    TimeDeltas = 3,
    Texts = 4,
    Numbers = 5
}
