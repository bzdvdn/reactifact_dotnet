using Reactifact;

namespace Reactifact.Support;

/// <summary>
/// Audit receipt helpers for the support example: builds a reviewable
/// <see cref="AuditReport"/> behind a <see cref="Reply"/> with provenance,
/// policy version metadata and the pre-registered expectation manifest.
/// </summary>
public static class SupportReceipt
{
    /// <summary>Example prompt marker recorded beside the state hash.</summary>
    public const string PromptVersion = "support-reply-v1";

    /// <summary>Returns the most recently created reply in the context, if any.</summary>
    public static Artifact<Reply>? LatestReply(IReadOnlyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.List<Reply>().OrderByDescending(item => item.CreatedAt).FirstOrDefault();
    }

    /// <summary>Builds the audit receipt for a support reply.</summary>
    public static AuditReport Build(
        Context context,
        Artifact<Reply> reply,
        string promptVersion = PromptVersion,
        string? modelId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(reply);
        var decision = DecisionForReply(context, reply);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (decision is not null && !string.IsNullOrEmpty(decision.Data.PolicyVersion))
        {
            metadata["policy_version"] = decision.Data.PolicyVersion;
        }
        return Audit.BuildReport(
            context,
            reply,
            metadata: metadata,
            modelId: modelId,
            promptVersion: promptVersion);
    }

    /// <summary>Compact, human-readable receipt lines for the CLI and diagnostics.</summary>
    public static IReadOnlyList<string> Summary(AuditReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var scope = string.IsNullOrEmpty(report.HashScope)
            ? ""
            : report.HashScope.Split(':', 2)[0];
        var lines = new List<string>
        {
            $"context_sha256={report.ContextSha256}",
            $"hash={report.HashAlgorithm}/{report.HashCanonicalization} " +
            $"scope={(scope.Length > 0 ? scope : "-")} (full scope in JSON receipt)",
            $"code={(string.IsNullOrEmpty(report.CodeVersion) ? "-" : report.CodeVersion)} " +
            $"dirty={(report.CodeVersionDirty is { } dirty ? (dirty ? "true" : "false") : "-")} " +
            $"model={(string.IsNullOrEmpty(report.ModelId) ? "-" : report.ModelId)} " +
            $"prompt={(string.IsNullOrEmpty(report.PromptVersion) ? "-" : report.PromptVersion)}",
        };
        if (report.Metadata.Count > 0)
        {
            var rendered = string.Join(", ", report.Metadata
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}"));
            lines.Add($"metadata: {rendered}");
        }
        if (report.ExpectationManifests.Count > 0)
        {
            var manifests = string.Join(", ",
                report.ExpectationManifests.Select(manifest => manifest.ManifestSha256));
            lines.Add($"expectations: manifest={manifests} results={report.ExpectationResults.Count}");
        }
        if (report.Captures.Count > 0)
        {
            lines.Add($"captures={report.Captures.Count}");
        }
        if (report.Replays.Count > 0)
        {
            lines.Add($"replays={report.Replays.Count}");
        }
        return lines;
    }

    private static Artifact<Decision>? DecisionForReply(Context context, Artifact<Reply> reply)
    {
        var decisions = context.List<Decision>();
        if (decisions.Count == 0)
        {
            return null;
        }
        var matching = decisions
            .Where(item => string.Equals(item.Data.QueryId, reply.Data.QueryId, StringComparison.Ordinal))
            .ToArray();
        if (matching.Length == 0 && !string.IsNullOrEmpty(reply.Data.OrderId))
        {
            matching = decisions
                .Where(item => string.Equals(item.Data.OrderId, reply.Data.OrderId, StringComparison.Ordinal))
                .ToArray();
        }
        return matching.Length == 0
            ? null
            : matching.OrderByDescending(item => item.CreatedAt).First();
    }
}
