using Microsoft.Extensions.Logging;
using Reactifact.Knowledge;

namespace Reactifact.KnowledgeExample;

/// <summary>Lazy IndexSource that runs incremental ingestion once before its first search/resolve.</summary>
public sealed class LazyKnowledgeSource : IndexSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;

    /// <summary>Creates a lazy knowledge source over a pipeline and docstore.</summary>
    public LazyKnowledgeSource(KnowledgePipeline pipeline, IDocStore docStore, string sourceId = "knowledge")
        : base(pipeline, sourceId: sourceId, hybrid: true, maxPerDocument: 1)
    {
        Pipeline = pipeline;
        DocStore = docStore;
    }

    /// <summary>Underlying ingestion pipeline.</summary>
    public KnowledgePipeline Pipeline { get; }

    /// <summary>Incremental docstore used for readiness.</summary>
    public IDocStore DocStore { get; }

    /// <summary>Runs incremental ingestion once; safe under concurrent searches.</summary>
    public async ValueTask EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_ready)
        {
            return;
        }
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ready)
            {
                return;
            }
            var report = await Pipeline.RunAsync(incremental: true, docStore: DocStore, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            _ready = true;
            ReactifactLog.CreateLogger("Reactifact.KnowledgeExample").LogInformation(
                "knowledge demo indexed source={SourceId} documents={Documents} chunks={Chunks} changed={Changed}",
                Pipeline.SourceId, report.DocumentsIngested, report.ChunksIndexed, report.DocumentsChanged);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public override async ValueTask<IReadOnlyList<SourceRef>> SearchAsync(
        string query, int limit = 10, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        return await base.SearchAsync(query, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
        return await base.ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
    }
}
