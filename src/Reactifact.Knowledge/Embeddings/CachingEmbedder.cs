namespace Reactifact.Knowledge;

/// <summary>Wraps an embedder, serving known texts from a cache.</summary>
public sealed class CachingEmbedder : IKnowledgeEmbedder
{
    private readonly IKnowledgeEmbedder _delegate;
    private readonly IEmbeddingCache _cache;
    private int _hits;
    private int _misses;

    /// <summary>Creates a caching embedder.</summary>
    public CachingEmbedder(IKnowledgeEmbedder embedder, IEmbeddingCache? cache = null)
    {
        _delegate = embedder ?? throw new ArgumentNullException(nameof(embedder));
        _cache = cache ?? new InMemoryEmbeddingCache();
        Signature = embedder.Signature;
    }

    /// <inheritdoc />
    public string Signature { get; }

    /// <summary>The wrapped embedder.</summary>
    public IKnowledgeEmbedder Delegate => _delegate;

    /// <summary>The embedding cache backing this embedder.</summary>
    public IEmbeddingCache Cache => _cache;

    /// <summary>Number of cache hits.</summary>
    public int CacheHits => Volatile.Read(ref _hits);

    /// <summary>Number of cache misses.</summary>
    public int CacheMisses => Volatile.Read(ref _misses);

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
        var keys = chunks.Select(chunk => EmbeddingCacheKey.Create(Signature, chunk.Text)).ToArray();
        var vectors = new IReadOnlyList<float>?[chunks.Count];
        var missing = new List<int>();
        for (var index = 0; index < chunks.Count; index++)
        {
            var cached = await _cache.GetAsync(keys[index], cancellationToken).ConfigureAwait(false);
            if (cached is null)
            {
                Interlocked.Increment(ref _misses);
                missing.Add(index);
            }
            else
            {
                Interlocked.Increment(ref _hits);
                vectors[index] = cached;
            }
        }
        if (missing.Count > 0)
        {
            var computed = await _delegate.EmbedBatchAsync(
                missing.Select(index => chunks[index]).ToArray(), cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < missing.Count; i++)
            {
                var position = missing[i];
                vectors[position] = computed[i];
                await _cache.SetAsync(keys[position], computed[i], cancellationToken).ConfigureAwait(false);
            }
        }
        return vectors.Select(vector => vector ?? throw new InvalidOperationException("embedding cache returned null")).ToArray();
    }
}
