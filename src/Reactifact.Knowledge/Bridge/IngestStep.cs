namespace Reactifact.Knowledge;

/// <summary>Runs a <see cref="KnowledgePipeline"/> as a flow step and returns an <see cref="IngestReportArtifact"/>.</summary>
public sealed class IngestStep
{
    /// <summary>Creates a step over a pipeline.</summary>
    public IngestStep(KnowledgePipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        Pipeline = pipeline;
    }

    /// <summary>Underlying ingestion pipeline.</summary>
    public KnowledgePipeline Pipeline { get; }

    /// <summary>Runs ingestion for a request and maps the report to its artifact payload.</summary>
    public async ValueTask<IngestReportArtifact> RunAsync(
        IngestRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var report = await Pipeline.RunAsync(
            incremental: request.Incremental,
            statePath: request.StatePath,
            onError: request.OnError,
            onProgress: request.OnError == DocumentErrorMode.FailFast || progress is null
                ? null
                : eventData =>
                {
                    if (eventData.Stage != "document")
                    {
                        progress.Report(
                            $"knowledge {eventData.SourceId}: {eventData.Stage} " +
                            $"({eventData.Documents} docs, {eventData.Chunks} chunks, {eventData.Failed} failed)");
                    }
                },
            batchSize: request.BatchSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return IngestReportArtifact.FromReport(Pipeline.SourceId, report);
    }
}
