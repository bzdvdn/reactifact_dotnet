using Reactifact.AI;

namespace Reactifact.CodeReviewExample;

/// <summary>Typed steps for the code-review flow.</summary>
internal static class CodeReviewSteps
{
    [Node]
    public static NodeOutput<ChangedFile> ParseDiff(Artifact<ReviewRequest> request, Changes changes)
    {
        var index = 0;
        foreach (var (path, patch) in CodeReviewExample.SplitDiff(request.Data.Diff))
        {
            changes.Create(new ChangedFile(request.Id, path, patch), $"file:{request.Id}:{index++}");
        }
        return NodeOutput<ChangedFile>.None;
    }

    [Node]
    public static async Task<NodeOutput<FileReview>> ReviewFile(
        Artifact<ChangedFile> file,
        Artifact<ReviewRequest> request,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var findings = CodeReviewExample.DeterministicFindings(file.Data.Path, file.Data.Patch).ToList();
        if (resources.TryGet<ILLMProvider>() is { } llm)
        {
            try
            {
                var instructions = string.IsNullOrWhiteSpace(request.Data.Instructions)
                    ? "(none)"
                    : request.Data.Instructions;
                var body = await StructuredLLM.CompleteAsync<ReviewBody>(
                    llm,
                    new LLMRequest
                    {
                        SystemPrompt = CodeReviewPrompts.ReviewSystem,
                        Messages =
                        [
                            LLMMessage.User($"""
                                File: {file.Data.Path}

                                {file.Data.Patch}

                                Instructions: {instructions}
                                """),
                        ],
                    },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                findings.AddRange(body.Findings.Select(item => item with
                {
                    File = file.Data.Path,
                    Rule = string.IsNullOrWhiteSpace(item.Rule) ? "llm" : item.Rule,
                    Severity = string.IsNullOrWhiteSpace(item.Severity) ? "warning" : item.Severity.ToLowerInvariant(),
                }));
            }
            catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
            {
                // Deterministic findings remain authoritative when optional LLM review fails.
            }
        }
        var deduped = CodeReviewExample.Deduplicate(findings);
        return NodeOutput.Create(
            new FileReview(file.Data.RequestId, file.Data.Path, deduped),
            $"review:{file.Id}",
            new ProvenanceLink(Relations.DerivedFrom, file.Id));
    }

    [Node]
    public static NodeOutput<ReviewReport> BuildReport(
        Artifact<FileReview> review,
        IReadOnlyList<Artifact<FileReview>> reviews)
    {
        var current = review.Data;
        var ordered = reviews
            .Where(item => item.Data.RequestId == current.RequestId)
            .OrderBy(item => item.Data.Path, StringComparer.Ordinal)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length == 0)
        {
            ordered = [review];
        }
        var rendered = CodeReviewExample.RenderReport(current.RequestId, ordered.Select(item => item.Data).ToArray());
        var links = ordered.Select(item => new ProvenanceLink("reviewed", item.Id)).ToArray();
        return NodeOutput.Create(rendered, $"review-report:{current.RequestId}", links);
    }
}
