namespace Reactifact.Masking;

/// <summary>Detects sensitive spans in text. Implementations must be synchronous and side-effect free.</summary>
public interface IDetector
{
    /// <summary>Detector name used in errors and events.</summary>
    string Name { get; }

    /// <summary>Finds all sensitive spans in <paramref name="text"/>.</summary>
    IEnumerable<MaskSpan> Find(string text);
}
