namespace Reactifact.Knowledge;

/// <summary>Flow recipe helpers for mounting knowledge ingestion as a typed node.</summary>
public static class IngestStepExtensions
{
    /// <summary>
    /// Mounts a pipeline as an <see cref="IngestReportArtifact"/> node. The
    /// resulting artifact id is <c>ingest:{sourceId}</c> so repeated runs refresh it.
    /// </summary>
    public static NodeHandle<IngestReportArtifact> AddIngestStep(
        this Flow flow,
        KnowledgePipeline pipeline,
        Port<IngestRequest> request,
        string name = "ingest")
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(request);
        var step = new IngestStep(pipeline);
        return flow.Node<IngestReportArtifact>(
            name,
            async ctx =>
            {
                var input = ctx.Get<IngestRequest>("request").Data;
                var artifact = await step.RunAsync(
                    input,
                    ctx.AsProgress(ProgressKind.Agent),
                    ctx.CancellationToken).ConfigureAwait(false);
                return NodeOutput.Create(artifact, $"ingest:{pipeline.SourceId}");
            },
            Inputs.Of(("request", request)));
    }
}
