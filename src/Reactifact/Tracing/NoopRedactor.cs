namespace Reactifact;

/// <summary>Explicit no-op redactor; leaves trace text unchanged.</summary>
public sealed class NoopRedactor : IRedactor
{
    /// <summary>Shared instance.</summary>
    public static NoopRedactor Instance { get; } = new();

    /// <inheritdoc />
    public string Redact(string text) => text;
}
