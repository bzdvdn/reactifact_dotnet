using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Pure domain helpers and deterministic fallbacks for the DevOps assistant.</summary>
public static class DevOpsDomain
{
    /// <summary>Builds a Kubernetes report from an agent reply.</summary>
    public static K8sReport BuildK8sReport(K8sProblem problem, ToolAgentReply reply)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(reply);
        return new K8sReport(problem.QueryId, UsableText(reply.Text));
    }

    /// <summary>Builds a GitLab report from an agent reply.</summary>
    public static GitlabReport BuildGitlabReport(GitlabProblem problem, ToolAgentReply reply)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(reply);
        return new GitlabReport(problem.QueryId, UsableText(reply.Text));
    }

    /// <summary>Builds an Ansible report from an agent reply.</summary>
    public static AnsibleReport BuildAnsibleReport(AnsibleProblem problem, ToolAgentReply reply)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(reply);
        return new AnsibleReport(problem.QueryId, UsableText(reply.Text));
    }

    /// <summary>Deterministic k8s fallback used when no LLM provider is configured.</summary>
    public static async ValueTask<K8sReport> InvestigateK8sAsync(
        K8sProblem problem,
        IK8sClient client,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(client);
        var target = DevOpsRouter.ExtractTarget(problem.Text);
        progress?.Report($"Connecting to Kubernetes cluster ({target})…");
        progress?.Report("Listing pods and reading their statuses…");
        var snapshot = await client.GetAsync("pods", target, cancellationToken).ConfigureAwait(false);
        progress?.Report($"Analyzing pods in {target}…");
        var text = snapshot.Pods.Count == 0
            ? snapshot.Summary
            : $"{snapshot.Summary} in {snapshot.Namespace} ({string.Join(", ", snapshot.Pods.Select(pod => $"{pod.Name}={pod.Status}"))})";
        return new K8sReport(problem.QueryId, text);
    }

    /// <summary>Deterministic GitLab fallback used when no LLM provider is configured.</summary>
    public static async ValueTask<GitlabReport> InvestigateGitLabAsync(
        GitlabProblem problem,
        IGitLabClient client,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(client);
        var target = DevOpsRouter.ExtractTarget(problem.Text);
        progress?.Report($"Connecting to GitLab project {target}…");
        progress?.Report("Reading the latest pipeline…");
        var pipeline = await client.PipelineAsync(target, cancellationToken).ConfigureAwait(false);
        progress?.Report($"Summarizing failed jobs in {target}…");
        return new GitlabReport(problem.QueryId,
            $"pipeline {pipeline.PipelineId} {pipeline.Status} at {pipeline.Stage} ({pipeline.Job}) in {pipeline.Project}");
    }

    /// <summary>Deterministic Ansible fallback used when no LLM provider is configured.</summary>
    public static async ValueTask<AnsibleReport> InvestigateAnsibleAsync(
        AnsibleProblem problem,
        IAnsibleClient client,
        CancellationToken cancellationToken,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(client);
        var target = DevOpsRouter.ExtractTarget(problem.Text);
        progress?.Report($"Connecting to Ansible inventory {target}…");
        progress?.Report("Finding the last failed task…");
        var recap = await client.DryRunAsync("deploy.yml", target, "deploy", cancellationToken).ConfigureAwait(false);
        progress?.Report($"Collecting failure evidence from {target}…");
        return new AnsibleReport(problem.QueryId,
            $"playbook {recap.Playbook} role {recap.Role} on {recap.Hosts}: " +
            $"{recap.Ok} ok, {recap.Changed} changed, {recap.Failed} failed");
    }

    private static string UsableText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text.Trim(), "{}", StringComparison.Ordinal))
        {
            return DevOpsPrompts.CouldNotDecide;
        }
        return text.Trim();
    }
}
