using Reactifact.AI;

namespace Reactifact.RepoAgentExample;

/// <summary>Typed reporting step for the repo coding agent.</summary>
internal sealed class RepoAgentSteps(RepoAgentExample.RepoTools tools)
{
    [Node]
    public NodeOutput<ChangeReport> Report(Artifact<ToolAgentReply> reply) =>
        new ChangeReport(reply.Data.Text, tools.Commits.ToArray());
}
