using Reactifact.AI;

namespace Reactifact.CrewExample;

/// <summary>
/// CrewAI-style sequential support crew expressed as a typed Flow: policy
/// check, decision, then a deterministic fallback or LLM-phrased reply.
/// </summary>
public static class CrewExample
{
    /// <summary>Builds the support-crew flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("support-crew");
        var ticket = flow.Input<Ticket>();
        var check = flow.Node<PolicyCheck>(
            "check_policy",
            CrewSteps.Check,
            Inputs.Of(("ticket", ticket)));
        var decision = flow.Node<Decision>(
            "decide",
            CrewSteps.Decide,
            Inputs.Of(("check", check)));
        var reply = flow.Node<Reply>(
            "draft_reply",
            CrewSteps.DraftReply,
            Inputs.Of(("decision", decision), ("ticket", ticket.Readonly())));
        flow.Output(reply);
        return flow;
    }

    /// <summary>Builds the support-crew application with an optional provider.</summary>
    public static Application BuildApplication(ILLMProvider? provider = null)
    {
        var resources = new RuntimeResources();
        if (provider is not null)
        {
            resources.Register<ILLMProvider>(provider);
        }
        return BuildFlow().BuildApplication(new RunConfig { Resources = resources });
    }

    /// <summary>Runs the CLI demo.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.Crew — CrewAI-style sequential support crew

                Usage:
                  dotnet run --project examples/Reactifact.Crew -- [--ticket <text>] [--llm]
                """).ConfigureAwait(false);
            return 0;
        }
        var ticket = ValueOf(args, "--ticket") ?? "I need a refund for order 42";
        ILLMProvider? provider = null;
        if (args.Contains("--llm", StringComparer.OrdinalIgnoreCase))
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment();
            provider = spec?.Build(onError: failure => Console.Error.WriteLine($"LLM unavailable: {failure.Reason}"));
            if (provider is null)
            {
                await error.WriteLineAsync("No provider configured for --llm.").ConfigureAwait(false);
                return 2;
            }
        }
        var result = await BuildApplication(provider).RunAsync(new Ticket(ticket)).ConfigureAwait(false);
        var decision = result.Require<Decision>().Data;
        var reply = result.Require<Reply>().Data;
        await output.WriteLineAsync($"decision: {decision.Verdict} ({decision.Reason})").ConfigureAwait(false);
        await output.WriteLineAsync($"reply: {reply.Text}").ConfigureAwait(false);
        return 0;
    }

    private static string? ValueOf(string[] args, string option)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], option, StringComparison.Ordinal))
            {
                return index + 1 < args.Length ? args[index + 1] : null;
            }
            if (args[index].StartsWith(option + "=", StringComparison.Ordinal))
            {
                return args[index][(option.Length + 1)..];
            }
        }
        return null;
    }
}
