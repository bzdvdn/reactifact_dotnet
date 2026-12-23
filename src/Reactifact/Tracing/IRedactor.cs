namespace Reactifact;

/// <summary>Hook that redacts text recorded in traces (never live context state).</summary>
public interface IRedactor
{
    /// <summary>Returns a redacted copy of <paramref name="text"/>.</summary>
    string Redact(string text);
}
