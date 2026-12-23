using Reactifact;
using Reactifact.Knowledge;

namespace Reactifact.KnowledgeExample;

/// <summary>Offline retrieval evaluation for the knowledge demo (HashEmbedder, no network).</summary>
public static class KnowledgeEvalDemo
{
    private static readonly RetrievalCase[] Cases =
    [
        new("install the platform", ["guide/install.md"]),
        new("authentication token SSO", ["guide/auth.md"]),
        new("REST API pagination", ["guide/api.md"]),
        new("monitoring alerts retention", ["guide/monitoring.md"]),
        new("invoice payment autopay", ["pricing/billing.md"]),
        new("plans GPU inference pricing", ["pricing/tiers.md"]),
        new("what happens when payment fails", ["pricing/billing.md"]),
        new("connect SAML provider", ["guide/auth.md"]),
        new("CPU cores and RAM requirements", ["guide/install.md"]),
        new("response error 429", ["guide/api.md"]),
        new("extend data retention period", ["guide/monitoring.md"]),
        new("Starter Professional Enterprise plans", ["pricing/tiers.md"]),
    ];

    /// <summary>Runs dense and hybrid retrieval evaluation and prints aggregate metrics.</summary>
    public static async Task<bool> RunAsync(TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var pipeline = new KnowledgePipeline(
            new FilesystemConnector(KnowledgeBackend.DefaultDocsDir(), sourceId: "docs"),
            new HashEmbedder(256),
            index: new MemoryIndex());
        await pipeline.RunAsync().ConfigureAwait(false);
        foreach (var hybrid in new[] { false, true })
        {
            var report = await KnowledgeEval.EvaluatePipelineAsync(pipeline, Cases, k: 5, hybrid: hybrid)
                .ConfigureAwait(false);
            var mode = hybrid ? "hybrid" : "dense";
            await output.WriteLineAsync($"{mode}: " +
                string.Join(", ", report.Aggregate().OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => FormattableString.Invariant($"{pair.Key}={pair.Value:F3}")))).ConfigureAwait(false);
            if (report.Aggregate()["recall"] < 0.9)
            {
                await output.WriteLineAsync($"{mode}: recall below 0.9 threshold").ConfigureAwait(false);
                return false;
            }
            report.AssertPassed(new Dictionary<string, double> { ["recall"] = 0.9 });
        }
        return true;
    }
}
