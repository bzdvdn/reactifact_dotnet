namespace Reactifact;

/// <summary>One tag vocabulary entry with its usage count.</summary>
/// <param name="Name">Tag name.</param>
/// <param name="Color">Optional display color.</param>
/// <param name="Count">Number of runs carrying the tag.</param>
/// <param name="CreatedAt">Creation timestamp, when known.</param>
public sealed record TraceTag(string Name, string Color = "", int Count = 0, DateTimeOffset? CreatedAt = null);
