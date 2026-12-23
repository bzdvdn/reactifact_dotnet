namespace Reactifact.Knowledge;

/// <summary>A stored chunk matched against a query vector or keyword query.</summary>
public sealed record SearchHit
{
    /// <summary>Chunk text.</summary>
    public string Text { get; init; } = "";
    /// <summary>Parent document URI.</summary>
    public string SourceUri { get; init; } = "";
    /// <summary>Chunk metadata.</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();
    /// <summary>Similarity or fused rank score.</summary>
    public double Score { get; init; }
    /// <summary>1-based dense rank, when dense retrieval matched.</summary>
    public int? DenseRank { get; init; }
    /// <summary>1-based keyword rank, when keyword retrieval matched.</summary>
    public int? KeywordRank { get; init; }
    /// <summary>1-based rerank position, when reranked.</summary>
    public int? RerankRank { get; init; }
    /// <summary>Score family: <c>dense</c> or <c>rrf</c>.</summary>
    public string ScoreKind { get; init; } = "dense";
    /// <summary>Stable chunk point id.</summary>
    public Guid ChunkId => PointIds.ChunkPointId(new Chunk
    {
        Text = Text,
        SourceUri = SourceUri,
        Metadata = Metadata,
    });
}
