using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Shared goals and options for the DevOps tool-agent specialists.</summary>
internal static class DevOpsToolAgentOptions
{
    public static string K8sGoal(K8sProblem problem) => problem.Text;

    public static string GitlabGoal(GitlabProblem problem) => problem.Text;

    public static string AnsibleGoal(AnsibleProblem problem) => problem.Text;

    public static string FormatResumeAnnounce(string answer) => $"Accepted: «{answer}». Checking…";

    public static ToolAgentOptions Create(ILLMProvider provider, string systemPrompt) => new()
    {
        Provider = provider,
        SystemPrompt = systemPrompt,
        MaxIterations = 4,
        MaxToolCalls = 12,
        Hitl = true,
        MaxAsks = 1,
        ResumeAnnounce = FormatResumeAnnounce,
    };
}
