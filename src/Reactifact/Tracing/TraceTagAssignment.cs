namespace Reactifact;

/// <summary>One tag assignment attached to a run, with optional note and color.</summary>
/// <param name="Tag">Tag name.</param>
/// <param name="Note">Optional reviewer note.</param>
/// <param name="Color">Optional display color.</param>
/// <param name="CreatedAt">Creation timestamp.</param>
/// <param name="UpdatedAt">Last update timestamp.</param>
public sealed record TraceTagAssignment(
    string Tag,
    string Note = "",
    string Color = "",
    DateTimeOffset? CreatedAt = null,
    DateTimeOffset? UpdatedAt = null);
