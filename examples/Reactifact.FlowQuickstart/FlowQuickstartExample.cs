namespace Reactifact.FlowQuickstartExample;

/// <summary>Clean node-first Flow quickstart: typed callables, linked provenance and one application run.</summary>
public static class FlowQuickstartExample
{
    /// <summary>Builds the support flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("support");
        var ticket = flow.Input<Ticket>();
        var check = flow.Node<PolicyCheck>("check_policy", FlowQuickstartSteps.Check, Inputs.Of(("ticket", ticket)));
        var decision = flow.Node<Decision>("decide", FlowQuickstartSteps.Decide, Inputs.Of(("check", check)));
        var reply = flow.Node<Reply>("draft_reply", FlowQuickstartSteps.DraftReply,
            Inputs.Of(("decision", decision), ("ticket", ticket.Readonly())));
        flow.Output(reply);
        return flow;
    }

    /// <summary>Runs the demo CLI.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("Reactifact.FlowQuickstart — typed Flow quickstart\n\nUsage: dotnet run --project examples/Reactifact.FlowQuickstart").ConfigureAwait(false);
            return 0;
        }
        var result = await BuildFlow().BuildApplication().RunAsync(new Ticket("I need a refund for order 42")).ConfigureAwait(false);
        var reply = result.Require<Reply>();
        await output.WriteLineAsync(reply.Data.Text).ConfigureAwait(false);
        await output.WriteLineAsync("supported_by: " + string.Join(", ", result.Context.Related(reply.Id, Relations.SupportedBy).Select(a => a.Id))).ConfigureAwait(false);
        return 0;
    }
}
