namespace EcoFlow.Mqtt.Api.History;

// What an odd value token says, see history.proto. Scale and every code above it give the field a new decimal scale.
internal enum HistoryCode
{
    Missing,
    Null,
    False,
    True,
    Text,
    Number,
    Scale
}
