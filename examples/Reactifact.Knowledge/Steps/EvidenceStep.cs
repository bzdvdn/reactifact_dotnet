using Reactifact.AI;

namespace Reactifact.KnowledgeExample;

/// <summary>Evidence step: extract a short factual digest from a resolved document.</summary>
internal static class KnowledgeEvidenceStep
{
    [Node]
    public static async Task<Linked<Evidence>?> Extract(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("evidence builder requires a trigger");
        }
        var docArtifact = context.Get<TypedDoc>(trigger.ArtifactId)
                          ?? throw new InvalidOperationException("evidence builder trigger is not a TypedDoc");
        var doc = docArtifact.Data;
        progress.Report($"Extracting key facts from «{doc.Path}»...", ProgressKind.Agent,
            new Dictionary<string, object?> { ["path"] = doc.Path });
        var body = await KnowledgeCompletion.CompleteAsync<AnswerBody>(resources.TryGet<ILLMProvider>(), $"""
            Extract a short factual digest from the document:
            {doc.Content}
            """, cancellationToken).ConfigureAwait(false);
        var text = body?.Text.Trim() is { Length: > 0 } value
            ? value
            : KnowledgeCommon.TruncateAtWord(string.Join(" ", doc.Content.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries)), 200);
        var evidence = new Evidence(doc.QueryId, text, $"{doc.SourceId}:{doc.Path}", doc.Score);
        return new Linked<Evidence>(
            evidence,
            $"evidence:{doc.QueryId}:{doc.Path}:{docArtifact.Id}",
            new ProvenanceLink(Relations.ExtractedFrom, docArtifact.Id));
    }
}
