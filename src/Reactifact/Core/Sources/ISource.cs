namespace Reactifact;

/// <summary>Query-time retrieval capability: search for references and resolve them.</summary>
public interface ISource
{
    /// <summary>Stable source id registered in <see cref="RuntimeResources"/>.</summary>
    string SourceId { get; }

    /// <summary>Sorting hint: preferred sources (for example vector RAG) are polled first.</summary>
    bool Preferred { get; }

    /// <summary>Finds references relevant to a query; default is no search support.</summary>
    ValueTask<IReadOnlyList<SourceRef>> SearchAsync(string query, int limit = 10, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<SourceRef>>([]);

    /// <summary>Resolves a reference into text or a <see cref="SourceTable"/>.</summary>
    ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves a reference plus capture metadata for audit receipts. The
    /// default hashes a canonical representation of the returned content and
    /// marks the capture partial because it did not see original source bytes;
    /// sources that can expose raw bytes/revisions override this method.
    /// </summary>
    async ValueTask<ResolvedSource> ResolveCapturedAsync(
        SourceRef reference,
        CancellationToken cancellationToken = default)
    {
        var content = await ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
        return new ResolvedSource
        {
            Content = content,
            Raw = Capture.CanonicalContentBytes(content),
            Complete = false,
        };
    }

    /// <summary>
    /// Identity of the extraction step; override for custom parsers or models.
    /// </summary>
    ExtractorIdentity CaptureIdentity(SourceRef reference)
    {
        _ = reference;
        return new ExtractorIdentity
        {
            Id = GetType().Name,
            Version = Capture.PackageVersion(),
        };
    }
}
