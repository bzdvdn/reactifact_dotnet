namespace Reactifact.Knowledge;

/// <summary>Optional lexical search capability used by hybrid retrieval.</summary>
public interface IKeywordIndexer
{
    /// <summary>Ranks points by BM25 keyword score.</summary>
    ValueTask<IReadOnlyList<SearchHit>> KeywordSearchAsync(string text, IndexQuery? query = null,
        CancellationToken cancellationToken = default);
}
