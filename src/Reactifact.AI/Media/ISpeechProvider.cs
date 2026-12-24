namespace Reactifact.AI;

/// <summary>Text-to-speech provider returning audio bytes.</summary>
public interface ISpeechProvider
{
    /// <summary>Synthesizes speech for <paramref name="text"/> and returns audio bytes.</summary>
    ValueTask<byte[]> SynthesizeAsync(
        string text,
        string? voice = null,
        string? model = null,
        string? responseFormat = null,
        double? speed = null,
        string? instructions = null,
        CancellationToken cancellationToken = default);
}
