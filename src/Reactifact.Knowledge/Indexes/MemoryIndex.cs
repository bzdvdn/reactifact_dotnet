using System.Collections.Concurrent;

namespace Reactifact.Knowledge;

/// <summary>In-memory vector + keyword index for tests, prototypes and small corpora.</summary>
public sealed class MemoryIndex : IIndexer, IKeywordIndexer, IBatchIndexer, ICountableIndex
{
    private sealed record Point(string SourceId, string ArtifactHash, Chunk Chunk, IReadOnlyList<float> Vector);

    private readonly ConcurrentDictionary<Guid, Point> _points = new();
    private int _dimensions;

    /// <summary>Inserts or replaces one point.</summary>
    public ValueTask UpsertAsync(Chunk chunk, IReadOnlyList<float> vector, string sourceId, string artifactHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        cancellationToken.ThrowIfCancellationRequested();
        var dimensions = VectorMath.CheckDimensions(_dimensions == 0 ? null : _dimensions, vector, "memory");
        SetDimensions(dimensions, vector);
        _points[PointIds.ChunkPointId(chunk)] = new Point(sourceId, artifactHash, chunk, vector.ToArray());
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask UpsertBatchAsync(
        IReadOnlyList<(Chunk Chunk, IReadOnlyList<float> Vector, string ArtifactHash)> items,
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var (chunk, vector, artifactHash) in items)
        {
            var dimensions = VectorMath.CheckDimensions(_dimensions == 0 ? null : _dimensions, vector, "memory");
            SetDimensions(dimensions, vector);
            _points[PointIds.ChunkPointId(chunk)] = new Point(sourceId, artifactHash, chunk, vector.ToArray());
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ReconcileAsync(string sourceId, IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var pair in _points.ToArray())
        {
            var point = pair.Value;
            if (point.SourceId == sourceId &&
                (!current.TryGetValue(point.Chunk.SourceUri, out var hash) ||
                 !string.Equals(hash, point.ArtifactHash, StringComparison.Ordinal)))
            {
                _points.TryRemove(pair.Key, out _);
            }
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SearchHit>> SearchAsync(IReadOnlyList<float> vector, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        query ??= new IndexQuery();
        VectorMath.CheckDimensions(_dimensions == 0 ? null : _dimensions, vector, "memory");
        var points = Filter(query).ToList();
        points.Sort((left, right) =>
            VectorMath.Cosine(vector, right.Vector).CompareTo(VectorMath.Cosine(vector, left.Vector)));
        var hits = points.Take(Math.Max(0, query.TopK))
            .Select(point => Hit(point, VectorMath.Clamp(VectorMath.Cosine(vector, point.Vector))))
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<SearchHit>>(hits);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SearchHit>> KeywordSearchAsync(string text, IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        query ??= new IndexQuery();
        var queryTokens = KeywordSearch.Tokenize(text);
        if (queryTokens.Count == 0)
        {
            return ValueTask.FromResult<IReadOnlyList<SearchHit>>([]);
        }
        var points = Filter(query).ToList();
        var documents = points.Select(point => KeywordSearch.Tokenize(point.Chunk.Text)).ToArray();
        var scores = KeywordSearch.Bm25Scores(queryTokens, documents);
        var hits = points.Select((point, index) => (Point: point, Score: scores[index]))
            .Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score)
            .Take(Math.Max(0, query.TopK))
            .Select(item => Hit(item.Point, item.Score))
            .ToArray();
        return ValueTask.FromResult<IReadOnlyList<SearchHit>>(hits);
    }

    /// <inheritdoc />
    public ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_points.Count);
    }

    /// <summary>Every stored chunk and vector for inspection/tests.</summary>
    public IReadOnlyList<(Chunk Chunk, IReadOnlyList<float> Vector)> Entries() =>
        _points.Values.Select(point => (point.Chunk, point.Vector)).ToArray();

    private IEnumerable<Point> Filter(IndexQuery query) =>
        _points.Values.Where(point =>
            (query.SourceId is null || string.Equals(point.SourceId, query.SourceId, StringComparison.Ordinal)) &&
            FilterSupport.Matches(point.Chunk.Metadata, query.Filters) &&
            FilterSupport.AclVisible(point.Chunk.Metadata, query.Principals));

    private static SearchHit Hit(Point point, double score) => new()
    {
        Text = point.Chunk.Text,
        SourceUri = point.Chunk.SourceUri,
        Metadata = new Dictionary<string, object?>(point.Chunk.Metadata),
        Score = score,
    };

    private void SetDimensions(int dimensions, IReadOnlyList<float> vector)
    {
        if (_dimensions == 0)
        {
            Interlocked.CompareExchange(ref _dimensions, dimensions, 0);
        }
    }
}
