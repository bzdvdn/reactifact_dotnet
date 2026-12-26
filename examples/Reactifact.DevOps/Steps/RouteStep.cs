using Reactifact.AI;

namespace Reactifact.DevOps;

/// <summary>Route step: memory recall, LLM/keyword routing and authorization gate.</summary>
internal static class DevOpsRouteStep
{
    [Node]
    public static async Task<IRouteResult> Run(
        Artifact<UserMsg> msg,
        Access access,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        progress.Report("Parsing the question…", ProgressKind.Agent);
        var memoryText = "";
        if (resources.TryGet<MemoryStore>() is { } memory)
        {
            try
            {
                var hits = await memory.SearchAsync(
                    msg.Data.Text,
                    k: 3,
                    tags: new Dictionary<string, string> { ["kind"] = "report" }).ConfigureAwait(false);
                memoryText = string.Join("\n", hits.Where(hit => hit.Score > 0).Select(hit => hit.Record.Text));
            }
            catch (Exception)
            {
                // Recall is an enhancement; a broken backend must not take routing down.
            }
        }
        var provider = resources.TryGet<ILLMProvider>();
        var target = await DevOpsRouter.RouteTargetAsync(provider, msg.Data.Text, memoryText, cancellationToken)
            .ConfigureAwait(false);
        if (target != "none" && !access.Can("run", target))
        {
            return new ChatReply(msg.Id,
                $"Access denied: this user may not run the '{target}' agent. Ask an admin for the required capability.",
                "denied");
        }
        return target switch
        {
            "k8s" => new K8sProblem(msg.Data.Text, msg.Id),
            "gitlab" => new GitlabProblem(msg.Data.Text, msg.Id),
            "ansible" => new AnsibleProblem(msg.Data.Text, msg.Id),
            _ => new ChatReply(msg.Id, DevOpsPrompts.HelpText),
        };
    }
}
