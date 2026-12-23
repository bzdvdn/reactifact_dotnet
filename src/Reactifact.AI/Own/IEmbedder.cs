namespace Reactifact.AI;

/// <summary>Provider-agnostic embedding contract (the counterpart of <see cref="ILLMProvider"/>).</summary>
public interface IEmbedder
{
    /// <summary>Embeds the supplied inputs, returning vectors in the same order.</summary>
    ValueTask<EmbeddingResponse> EmbedAsync(EmbeddingRequest request, CancellationToken cancellationToken = default);
}
