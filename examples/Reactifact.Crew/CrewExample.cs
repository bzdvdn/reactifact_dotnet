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
            ctx =>
            {
                var topic = ctx.Get<Ticket>("ticket").Data.Text.Contains("refund", StringComparison.OrdinalIgnoreCase)
                    ? "refund"
                    : "other";
                return new PolicyCheck(topic, topic == "refund");
            },
            Inputs.Of(("ticket", ticket)));
        var decision = flow.Node<Decision>(
            "decide",
            ctx =>
            {
                var result = ctx.Get<PolicyCheck>("check").Data;
                return result.Covered
                    ? new Decision("approve", "refund policy covers this request")
                    : new Decision("escalate", "needs a human review");
            },
            Inputs.Of(("check", check)));
        var reply = flow.Node<Reply>(
            "draft_reply",
            async ctx =>
            {
                var decisionData = ctx.Get<Decision>("decision").Data;
                var ticketData = ctx.Get<Ticket>("ticket").Data;
                var llm = ctx.Resources.TryGet<ILLMProvider>();
                string? text = null;
                if (llm is not null)
                {
                    try
                    {
                        var response = await llm.CompleteAsync(new LLMRequest
                        {
                            SystemPrompt = "You are a concise support agent. Explain the decision politely.",
                            Messages =
                            [
                                LLMMessage.User($"Ticket: {ticketData.Text}\nDecision: {decisionData.Verdict} — {decisionData.Reason}"),
                            ],
                        }, ctx.CancellationToken).ConfigureAwait(false);
                        text = response.Message.Content;
                    }
                    catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
                    {
                        // Deterministic fallback below is authoritative.
                    }
                }
                return new Reply(string.IsNullOrWhiteSpace(text)
                    ? $"Decision: {decisionData.Verdict}. Reason: {decisionData.Reason}."
                    : text);
            },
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
