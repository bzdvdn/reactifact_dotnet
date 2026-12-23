namespace Reactifact.Masking;

/// <summary>One detected sensitive value inside a text.</summary>
/// <param name="Start">Inclusive start offset.</param>
/// <param name="End">Exclusive end offset.</param>
/// <param name="Value">Matched value.</param>
/// <param name="Kind">Detector kind.</param>
/// <param name="Label">Optional readable placeholder label.</param>
public sealed record MaskSpan(int Start, int End, string Value, string Kind, string Label = "");
