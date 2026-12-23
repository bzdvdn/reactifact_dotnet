namespace Reactifact.Masking;

/// <summary>Base exception for masking failures; messages never contain sensitive values.</summary>
/// <param name="message">Human-readable failure message.</param>
public class MaskingException(string message) : Exception(message);
