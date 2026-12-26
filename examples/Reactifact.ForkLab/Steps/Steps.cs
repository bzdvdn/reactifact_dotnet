using System.Globalization;
using Reactifact.AI;

namespace Reactifact.ForkLabExample;

/// <summary>Typed steps for fork-lab investigation and evaluation.</summary>
internal static class ForkLabSteps
{
    private static readonly (string Source, string Snippet, double Quality)[] Catalog =
    [
        ("doc:overview", "The system reaches ~38% thermal efficiency at steady load.", 0.90),
        ("doc:design", "Heat recovery is coupled to the exhaust loop by design.", 0.80),
        ("doc:field-trial", "Field trials saw a 12% efficiency drop in cold climates.", 0.70),
        ("doc:spec", "The unit is rated 3.2 kW with a 5-minute ramp to full power.", 0.60),
    ];

    [Node]
    public static async Task<NodeOutput<Evidence>> Investigate(
        Strategy strategy,
        Artifact<Question> question,
        Changes changes,
        Progress progress,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var questionData = question.Data;
        var llm = resources.TryGet<ILLMProvider>();
        var items = strategy.Kind == "depth"
            ? new[] { (Index: 0, Index1: 1) }
            : Enumerable.Range(1, Math.Min(3, Catalog.Length - 1)).Select(index => (Index: index, Index1: index + 1));
        var position = 0;
        foreach (var (index, total) in items)
        {
            progress.Report(strategy.Kind == "depth"
                ? "depth: wording 1 finding…"
                : $"breadth: wording finding {++position}/{total}…", ProgressKind.Agent);
            var (source, snippet, quality) = Catalog[index];
            var text = await ForkLabExample.WordingAsync(llm, questionData, snippet, cancellationToken).ConfigureAwait(false);
            changes.Create(
                new Evidence(strategy.Branch, source, text, quality),
                $"evidence:{strategy.Branch}:{source}");
        }
        return NodeOutput<Evidence>.None;
    }

    [Node]
    public static async Task<NodeOutput<Answer>> Evaluate(
        Artifact<Question> question,
        IReadOnlyList<Artifact<Evidence>> evidences,
        Progress progress,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var items = evidences
            .OrderByDescending(item => item.Data.Score)
            .ThenBy(item => item.Data.Source, StringComparer.Ordinal)
            .ToArray();
        if (items.Length == 0)
        {
            return NodeOutput<Answer>.None;
        }
        var top = items.Take(3).ToArray();
        var questionData = question.Data;
        var llm = resources.TryGet<ILLMProvider>();
        progress.Report("synthesizing the answer over the merged evidence…", ProgressKind.Agent);
        string text;
        if (llm is null)
        {
            text = string.Join("\n", top.Select(item => $"[{item.Data.Branch}] {item.Data.Text}"));
        }
        else
        {
            var facts = string.Join("\n", items.Select(item =>
                $"- [{item.Data.Branch} / score {item.Data.Score.ToString("0.##", CultureInfo.InvariantCulture)}] {item.Data.Text}"));
            try
            {
                var body = await StructuredLLM.CompleteAsync<AnswerBody>(
                    llm,
                    new LLMRequest
                    {
                        SystemPrompt = ForkLabPrompts.SynthesizeSystem,
                        Messages =
                        [
                            LLMMessage.User($"""
                                Topic: {questionData.Topic}
                                Question: {questionData.Text}
                                Facts:
                                {facts}

                                Return JSON with a concise answer.
                                """),
                        ],
                    },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                text = string.IsNullOrWhiteSpace(body.Text)
                    ? facts
                    : body.Text;
            }
            catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
            {
                text = facts;
            }
        }
        var links = items.Select(item => new ProvenanceLink(Relations.SupportedBy, item.Id)).ToArray();
        var answer = new Answer(text, top.Select(item => item.Data.Source).ToArray());
        return NodeOutput.Create(answer, "answer:merged", links);
    }
}
