namespace Reactifact.AI;

/// <summary>Emitted when older tool observations are replaced with compact summaries.</summary>
/// <param name="Round">1-based round number.</param>
/// <param name="Folded">Number of messages folded in this step.</param>
/// <param name="Kept">Number of recent observations kept inline.</param>
/// <param name="CharsBefore">Total character count before folding.</param>
/// <param name="CharsAfter">Total character count after folding.</param>
/// <param name="Tools">Tool names whose observations were folded.</param>
public sealed record ObservationsFoldedEvent(
    int Round,
    int Folded,
    int Kept,
    int CharsBefore,
    int CharsAfter,
    IReadOnlyList<string> Tools) : ToolLoopEvent
{
    /// <inheritdoc />
    public override string Kind => "observations_folded";

    /// <inheritdoc />
    public override IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["round"] = Round,
        ["folded"] = Folded,
        ["kept"] = Kept,
        ["chars_before"] = CharsBefore,
        ["chars_after"] = CharsAfter,
        ["tools"] = Tools,
    };
}
