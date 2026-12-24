namespace Reactifact.AI;

/// <summary>Image generation provider (e.g. OpenAI-compatible or OpenRouter <c>/images</c>).</summary>
public interface IImageProvider
{
    /// <summary>Generates an image and returns PNG/JPEG bytes, or null when no image is available.</summary>
    ValueTask<byte[]?> GenerateAsync(
        string prompt,
        string? size = null,
        int? n = null,
        string? quality = null,
        string? style = null,
        string? aspectRatio = null,
        string? resolution = null,
        string? outputFormat = null,
        CancellationToken cancellationToken = default);
}
