using Reactifact.AI;

namespace Reactifact.Knowledge;

/// <summary>Adapts a core <see cref="IEmbedder"/> to the knowledge embedder contract.</summary>
public sealed class ProviderEmbedder : IKnowledgeEmbedder
{
    private readonly IEmbedder _provider;
    private readonly int _batchSize;
    private readonly int _maxConcurrency;

    /// <summary>Creates a provider embedder.</summary>
    public ProviderEmbedder(
        IEmbedder provider,
        string? signature = null,
        int? dimensions = null,
        int batchSize = 32,
        int maxConcurrency = 4)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        if (dimensions is < 1)
        {
            throw new ConfigException("dimensions must be >= 1");
        }
        if (batchSize < 1)
        {
            throw new ConfigException("batchSize must be >= 1");
        }
        if (maxConcurrency < 1)
        {
            throw new ConfigException("maxConcurrency must be >= 1");
        }
        Dimensions = dimensions;
        _batchSize = batchSize;
        _maxConcurrency = maxConcurrency;
        var baseSignature = string.IsNullOrWhiteSpace(signature)
            ? provider.GetType().Name
            : signature;
        Signature = dimensions is not null ? $"{baseSignature}:dimensions={dimensions}" : baseSignature;
    }

    /// <summary>The wrapped core embedder.</summary>
    public IEmbedder Provider => _provider;

    /// <summary>Batch size sent to the provider.</summary>
    public int BatchSize => _batchSize;

    /// <summary>Maximum concurrent provider calls.</summary>
    public int MaxConcurrency => _maxConcurrency;

    /// <summary>Optional expected vector dimension guard.</summary>
    public int? Dimensions { get; }

    /// <inheritdoc />
    public string Signature { get; }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<float>> EmbedAsync(Chunk chunk, CancellationToken cancellationToken = default)
    {
        var vectors = await EmbedBatchAsync([chunk], cancellationToken).ConfigureAwait(false);
        return vectors[0];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedBatchAsync(
        IReadOnlyList<Chunk> chunks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        cancellationToken.ThrowIfCancellationRequested();
        if (chunks.Count == 0)
        {
            return [];
        }
        var batches = chunks.Chunk(_batchSize).ToArray();
        using var semaphore = new SemaphoreSlim(_maxConcurrency);
        var tasks = batches.Select(async batch =>
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var response = await _provider.EmbedAsync(new EmbeddingRequest
                {
                    Inputs = batch.Select(chunk => chunk.Text).ToArray(),
                }, cancellationToken).ConfigureAwait(false);
                return response.Vectors;
            }
            finally
            {
                semaphore.Release();
            }
        }).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var vectors = new List<IReadOnlyList<float>>(chunks.Count);
        foreach (var batch in results)
        {
            foreach (var vector in batch)
            {
                if (Dimensions is { } expected && vector.Length != expected)
                {
                    throw new ConfigException(
                        $"embedding model returned a {vector.Length}-dimensional vector, but expected {expected}");
                }
                vectors.Add(vector);
            }
        }
        if (vectors.Count != chunks.Count)
        {
            throw new ConfigException(
                $"embedding model returned {vectors.Count} vectors for {chunks.Count} chunks");
        }
        return vectors;
    }
}
