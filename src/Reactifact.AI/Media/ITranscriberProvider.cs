namespace Reactifact.AI;

/// <summary>Speech-to-text provider returning a transcript from audio bytes.</summary>
public interface ITranscriberProvider
{
    /// <summary>Transcribes <paramref name="audio"/> and returns text.</summary>
    ValueTask<string> TranscribeAsync(
        byte[] audio,
        string? filename = null,
        string? mimeType = null,
        string? model = null,
        string? language = null,
        string? prompt = null,
        string? responseFormat = null,
        CancellationToken cancellationToken = default);
}
