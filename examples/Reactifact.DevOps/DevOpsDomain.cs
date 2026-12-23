namespace Reactifact.DevOps;

/// <summary>
/// Pure domain functions of the ops assistant. None of them knows about
/// Reactifact: they take domain values and clients and return domain values.
/// Flow nodes are thin adapters around these functions.
/// </summary>
public static class DevOpsDomain
{
    /// <summary>Routes a free-form request to a specialist domain and extracts the target scope.</summary>
    public static RoutedProblem Route(UserRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = request.Text.Trim();
        var lowered = text.ToLowerInvariant();
        var domain = lowered.Contains("gitlab", StringComparison.Ordinal)
            ? "gitlab"
            : lowered.Contains("ansible", StringComparison.Ordinal) || lowered.Contains("playbook", StringComparison.Ordinal)
                ? "ansible"
                : "k8s";
        return new RoutedProblem(domain, text, ExtractTarget(lowered));
    }

    /// <summary>Kubernetes investigation: reads pods through the injected client.</summary>
    public static async ValueTask<InvestigationReport> InvestigateK8sAsync(
        RoutedProblem problem,
        IK8sClient client,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(client);
        progress?.Report($"Connecting to Kubernetes cluster ({problem.Target})…");
        progress?.Report("Listing pods and reading their statuses…");
        var snapshot = await client.GetPodsAsync(problem.Target, cancellationToken).ConfigureAwait(false);
        progress?.Report($"Analyzing pods in {problem.Target}…");
        return new InvestigationReport(
            problem.Domain,
            problem.Question,
            snapshot.Summary,
            ["kubectl:get pods", "client=" + client.GetType().Name]);
    }

    /// <summary>GitLab investigation: reads the pipeline through the injected client.</summary>
    public static async ValueTask<InvestigationReport> InvestigateGitLabAsync(
        RoutedProblem problem,
        IGitLabClient client,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(client);
        progress?.Report($"Connecting to GitLab project {problem.Target}…");
        progress?.Report("Reading the latest pipeline…");
        var snapshot = await client.GetPipelineAsync(problem.Target, cancellationToken).ConfigureAwait(false);
        progress?.Report($"Summarizing failed jobs in {problem.Target}…");
        return new InvestigationReport(
            problem.Domain,
            problem.Question,
            snapshot.Summary,
            ["gitlab:pipeline", "client=" + client.GetType().Name]);
    }

    /// <summary>Ansible investigation: reads the last failure through the injected client.</summary>
    public static async ValueTask<InvestigationReport> InvestigateAnsibleAsync(
        RoutedProblem problem,
        IAnsibleClient client,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(client);
        progress?.Report($"Connecting to Ansible inventory {problem.Target}…");
        progress?.Report("Finding the last failed task…");
        var snapshot = await client.GetLastFailureAsync(problem.Target, cancellationToken).ConfigureAwait(false);
        progress?.Report($"Collecting failure evidence from {problem.Target}…");
        return new InvestigationReport(
            problem.Domain,
            problem.Question,
            snapshot.Summary,
            ["ansible:last-failure", "client=" + client.GetType().Name]);
    }

    /// <summary>Formats the final reply from an investigation report.</summary>
    public static FinalReply FormatReply(InvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new FinalReply(
            $"[{report.Domain}] {report.Summary} (question: {report.Question}; evidence: {string.Join(", ", report.Evidence)})");
    }

    private static string ExtractTarget(string loweredText)
    {
        foreach (var marker in new[] { " in ", " for " })
        {
            var index = loweredText.LastIndexOf(marker, StringComparison.Ordinal);
            if (index >= 0)
            {
                var target = loweredText[(index + marker.Length)..].Trim().TrimEnd('.', '!', '?');
                if (target.Length > 0)
                {
                    return target;
                }
            }
        }
        return "default";
    }
}
