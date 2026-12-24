using Reactifact.AI;
namespace Reactifact.ApprovalGateExample;

/// <summary>Approval gate in one chat session: ask, interpret a free-text reply, then deploy only on approval.</summary>
public static class ApprovalGateExample
{
    /// <summary>Builds the approval-gate flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("approval-gate");
        var request = flow.Input<Request>();
        var ask = flow.Node<Deployment>(
            "ask",
            ctx =>
            {
                var data = ctx.Get<Request>("request").Data;
                return ctx.Ask<Approval>(
                    $"Deploy '{data.Text}' to production?",
                    QuestionKind.Approval,
                    id: $"ask:{data.Text}");
            },
            Inputs.Of(("request", request)),
            provenance: null);
        var deploy = flow.Node<Deployment>(
            "decide",
            ctx =>
            {
                var approval = ctx.Get<Approval>("approval").Data;
                if (!approval.Allows)
                {
                    return NodeOutput<Deployment>.None;
                }
                var text = ctx.Get<Request>("request").Data.Text;
                return NodeOutput.Create(
                    new Deployment($"deployed '{text}'"),
                    id: $"deployment:{text}");
            },
            Inputs.Of(("approval", flow.Watch<Approval>()), ("request", request.Readonly())),
            provenance: null);
        flow.Output(deploy);
        return flow;
    }

    /// <summary>Parses a free-text approval reply with <see cref="ApprovalInterpreter"/>.</summary>
    public static Approval? ParseApproval(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }
        var interpreted = ApprovalInterpreter.Interpret(message);
        return interpreted.Approved is null
            ? null
            : new Approval(interpreted.Approved.Value, interpreted.Reason);
    }

    /// <summary>Builds a session-persisted <see cref="Chat"/>.</summary>
    public static Chat BuildChat(ISessionStore? store = null) => new(
        BuildFlow().BuildApplication(),
        new ChatConfig
        {
            Store = store ?? new InMemorySessionStore(),
            SeedFactory = (message, sessionId) => new Request(message, sessionId),
            PendingAnswerFactory = (message, typeId) =>
                typeId == ArtifactTypes.IdOf<Approval>() ? ParseApproval(message) : null,
            ReplyFactory = result =>
            {
                var pending = result.Context.LatestPendingQuestion();
                if (pending is not null)
                {
                    return pending.Data.Question;
                }
                return result.Context.Latest<Deployment>()?.Data.Text ?? "Deployment declined.";
            },
        });

    /// <summary>Runs the offline chat demo: request, clarification, approval.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("Reactifact.ApprovalGate — ask, interpret, deploy on approval\n\nUsage: dotnet run --project examples/Reactifact.ApprovalGate").ConfigureAwait(false);
            return 0;
        }
        var chat = BuildChat();
        var first = await chat.InvokeAsync("checkout", "demo").ConfigureAwait(false);
        await output.WriteLineAsync($"waiting: {first.Waiting} · {first.Reply}").ConfigureAwait(false);
        var maybe = await chat.InvokeAsync("maybe later", "demo").ConfigureAwait(false);
        var clarification = string.IsNullOrWhiteSpace(maybe.Reply)
            ? "please reply yes/approve or no/deny"
            : maybe.Reply;
        await output.WriteLineAsync($"still waiting: {maybe.Waiting} · {clarification}").ConfigureAwait(false);
        var second = await chat.InvokeAsync("yes, ship it", "demo").ConfigureAwait(false);
        await output.WriteLineAsync($"answer: {second.Reply}").ConfigureAwait(false);
        return 0;
    }
}
