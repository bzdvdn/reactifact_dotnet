namespace Reactifact.DevOps;

/// <summary>Deterministic fallback investigation steps used when no LLM provider is configured.</summary>
internal static class DevOpsInvestigationSteps
{
    [Node]
    public static async Task<K8sReport> InvestigateK8s(
        K8sProblem problem,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken) =>
        await DevOpsDomain.InvestigateK8sAsync(
            problem,
            resources.Require<IK8sClient>(),
            cancellationToken,
            new AgentProgress(progress)).ConfigureAwait(false);

    [Node]
    public static async Task<GitlabReport> InvestigateGitLab(
        GitlabProblem problem,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken) =>
        await DevOpsDomain.InvestigateGitLabAsync(
            problem,
            resources.Require<IGitLabClient>(),
            cancellationToken,
            new AgentProgress(progress)).ConfigureAwait(false);

    [Node]
    public static async Task<AnsibleReport> InvestigateAnsible(
        AnsibleProblem problem,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken) =>
        await DevOpsDomain.InvestigateAnsibleAsync(
            problem,
            resources.Require<IAnsibleClient>(),
            cancellationToken,
            new AgentProgress(progress)).ConfigureAwait(false);
}
