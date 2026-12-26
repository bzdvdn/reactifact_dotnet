using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Keyword routing helpers and LLM structured routing with deterministic fallback.</summary>
public static class DevOpsRouter
{
    private static readonly string[] K8sHints =
    [
        "k8s", "kubernetes", "кластер", "под", "поды", "pod", "pods", "деплоймент", "deployment",
        "crash", "replica", "cluster", "node", "container",
    ];

    private static readonly string[] GitLabHints =
    [
        "gitlab", "mr", "merge request", "ci", "pipeline", "пайплайн", "коммит", "commit",
    ];

    private static readonly string[] AnsibleHints = ["ansible", "playbook", "плейбук", "inventory"];

    /// <summary>Deterministic keyword target used when the LLM is unavailable or undecided.</summary>
    public static string KeywordTarget(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var low = text.ToLowerInvariant();
        if (K8sHints.Any(hint => low.Contains(hint, StringComparison.Ordinal)))
        {
            return "k8s";
        }
        if (GitLabHints.Any(hint => low.Contains(hint, StringComparison.Ordinal)))
        {
            return "gitlab";
        }
        if (AnsibleHints.Any(hint => low.Contains(hint, StringComparison.Ordinal)))
        {
            return "ansible";
        }
        return "none";
    }

    /// <summary>Routes via structured LLM output, falling back to <see cref="KeywordTarget"/>.</summary>
    public static async Task<string> RouteTargetAsync(
        ILLMProvider? provider,
        string text,
        string memory = "",
        CancellationToken cancellationToken = default)
    {
        if (provider is not null)
        {
            var user = string.IsNullOrWhiteSpace(memory)
                ? text
                : $"{text}\n\nKnown context:\n{memory}";
            try
            {
                var request = new LLMRequest
                {
                    Messages = [LLMMessage.User(user)],
                    SystemPrompt = DevOpsPrompts.RouteSystem,
                    MaxOutputTokens = 256,
                };
                var decision = await StructuredLLM.CompleteAsync<RouteDecision>(
                    provider, request, instructions: null, maxAttempts: 2, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                if (decision.Target is "k8s" or "gitlab" or "ansible")
                {
                    return decision.Target;
                }
            }
            catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
            {
                // Routing is best-effort: fall back to deterministic keywords.
            }
        }
        return KeywordTarget(text);
    }

    /// <summary>Extracts a target namespace/project/inventory from a deterministic request.</summary>
    public static string ExtractTarget(string text)
    {
        var lowered = (text ?? "").Trim().ToLowerInvariant();
        foreach (var marker in new[] { " in ", " for " })
        {
            var index = lowered.LastIndexOf(marker, StringComparison.Ordinal);
            if (index >= 0)
            {
                var target = lowered[(index + marker.Length)..].Trim().TrimEnd('.', '!', '?');
                if (target.Length > 0)
                {
                    return target;
                }
            }
        }
        return "default";
    }
}
