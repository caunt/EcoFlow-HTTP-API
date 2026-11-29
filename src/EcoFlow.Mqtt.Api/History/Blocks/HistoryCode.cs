namespace EcoFlow.Mqtt.Api.History.Blocks;

// What a value token says, see history.proto. Scale and every code above it give the field a new decimal scale.
internal enum HistoryCode
{
    // Not a code that is written: what an even token is read as.
    Difference = -1,
    Missing = 0,
    Null = 1,
    False = 2,
    True = 3,
    Text = 4,
    Number = 5,
    Scale = 6
}
