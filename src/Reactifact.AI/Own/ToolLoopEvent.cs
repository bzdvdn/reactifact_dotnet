namespace Reactifact.AI;

/// <summary>Base type for typed lifecycle events emitted by <see cref="ToolLoop"/>.</summary>
public abstract record ToolLoopEvent
{
    /// <summary>Wire-friendly event kind, for example <c>round_start</c>.</summary>
    public abstract string Kind { get; }

    /// <summary>Event payload fields without <see cref="Kind"/>.</summary>
    public abstract IReadOnlyDictionary<string, object?> ToPayload();

    /// <summary>JSON-friendly event representation including <see cref="Kind"/>.</summary>
    public Dictionary<string, object?> ToDictionary()
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal) { ["kind"] = Kind };
        foreach (var pair in ToPayload())
        {
            result[pair.Key] = pair.Value;
        }
        return result;
    }
}
