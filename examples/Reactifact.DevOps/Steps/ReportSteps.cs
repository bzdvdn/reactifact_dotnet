using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Report steps: turn a specialist tool-agent reply into a typed domain report.</summary>
internal static class DevOpsReportSteps
{
    [Node]
    public static K8sReport BuildK8s(Artifact<K8sProblem> problem, Artifact<ToolAgentReply> reply) =>
        DevOpsDomain.BuildK8sReport(problem.Data, reply.Data);

    [Node]
    public static GitlabReport BuildGitlab(Artifact<GitlabProblem> problem, Artifact<ToolAgentReply> reply) =>
        DevOpsDomain.BuildGitlabReport(problem.Data, reply.Data);

    [Node]
    public static AnsibleReport BuildAnsible(Artifact<AnsibleProblem> problem, Artifact<ToolAgentReply> reply) =>
        DevOpsDomain.BuildAnsibleReport(problem.Data, reply.Data);
}
