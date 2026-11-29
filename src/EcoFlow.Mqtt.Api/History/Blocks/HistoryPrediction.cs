namespace EcoFlow.Mqtt.Api.History.Blocks;

// What the next change of a numeric field is expected to be, so that only the mismatch has to be stored.
internal enum HistoryPrediction
{
    // Nothing is expected: the change itself is stored.
    Difference = 0,

    // The value is expected to change by as much as it did the last time, like a counter that grows steadily.
    DifferenceOfDifferences = 1,

    // The value is expected to grow by the milliseconds that passed since its last change, like a clock.
    ElapsedTime = 2
}
