using Reactifact.AI;

namespace Reactifact.TourExample;

/// <summary>Typed steps for deterministic tour scenes.</summary>
internal static class TourSteps
{
    [Node]
    public static NodeOutput<Draft> StateStart(Artifact<Seed> seed, Changes changes)
    {
        changes.Create(new Draft(seed.Data.Text, 0), "draft:1");
        return NodeOutput<Draft>.None;
    }

    [Node]
    public static NodeOutput<Draft> StatePolish(Artifact<Draft> draft) =>
        NodeOutput.Updated("draft:1", new Draft(draft.Data.Text + "!", draft.Data.Revision + 1));

    [Node]
    public static NodeOutput<Fact> ReactiveFanOut(Artifact<Topic> topic, Changes changes)
    {
        foreach (var (id, text) in new[]
                 {
                     ("fact:1", "typed inputs"), ("fact:2", "debounced fan-out"), ("fact:3", "scoped history"),
                 })
        {
            changes.Create(new Fact(topic.Data.Name, text), id);
        }
        return NodeOutput<Fact>.None;
    }

    [Node]
    public static Digest ReactiveCollect(
        IReadOnlyList<Artifact<Fact>> facts,
        Artifact<Topic> topic,
        Artifact<Policy> policy) =>
        new(topic.Data.Name, facts.Select(fact => fact.Data.Text).ToArray(), policy.Data.MaxFacts);

    [Node]
    public static Done DurableDone(Artifact<Job> job) => new(job.Data.Text.ToUpperInvariant());

    [Node]
    public static async Task<Brief> ModelBrief(
        Artifact<Facts> facts,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var lines = facts.Data.Lines;
        var llm = resources.TryGet<ILLMProvider>();
        if (llm is not null)
        {
            try
            {
                var bulletLines = string.Join("\n", lines.Select(line => $"- {line}"));
                var response = await llm.CompleteAsync(new LLMRequest
                {
                    SystemPrompt = "You are a precise technical writer. Reply with one sentence.",
                    Messages = [LLMMessage.User($"""
                        Summarize:
                        {bulletLines}
                        """)],
                }, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(response.Message.Content))
                {
                    return new Brief(response.Message.Content.Trim());
                }
            }
            catch (Exception ex) when (ex is LLMProviderException or HttpRequestException or InvalidOperationException)
            {
            }
        }
        return new Brief("Offline tour: " + string.Join("; ", lines));
    }

    [Node]
    public static async Task<Done> SlowDone(Artifact<Job> job, CancellationToken cancellationToken)
    {
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        return new Done(job.Data.Text);
    }

    [Node]
    public static NodeOutput<Approval> HitlAsk(Artifact<RefundRequest> request, Human<Approval> human) =>
        human.Ask<Approval>(
            $"Approve refund of {request.Data.Amount} for {request.Data.OrderId}?",
            QuestionKind.Approval,
            notes: new Dictionary<string, object?> { ["order_id"] = request.Data.OrderId },
            id: "approval:refund");

    [Node]
    public static Decision HitlPublish(Artifact<Approval> approval) =>
        new($"{(approval.Data.Approved ? "approved" : "rejected")}: {approval.Data.Note}".Trim());

    [Node]
    public static SeedFinal Keyed(Artifact<Seed> seed, RuntimeResources resources)
    {
        var p = resources.Get(new ResourceKey<string>("primary"));
        var a = resources.Get(new ResourceKey<string>("archive"));
        var runbook = resources.Get("runbook") as string;
        return new SeedFinal($"{seed.Data.Text} {p} => {runbook} [{a}]");
    }

    [Node]
    public static Done TimeTravelDone(Artifact<Job> job) => new(job.Data.Text.ToUpperInvariant());

    [Node]
    public static ChildAnswer EventsAnswer(Artifact<ChildQuestion> question, Progress progress)
    {
        progress.Report("calling the model…", ProgressKind.Status, new Dictionary<string, object?> { ["source"] = "tour" });
        return new ChildAnswer(question.Data.Text.ToUpperInvariant());
    }

    [Node]
    public static ChildAnswer SubflowChild(Artifact<ChildQuestion> question) =>
        new(question.Data.Text.ToUpperInvariant());

    public static Flow BuildChildFlow()
    {
        var flow = new Flow("child");
        var childQuestion = flow.Input<ChildQuestion>();
        var childAnswer = flow.Node<ChildAnswer>(
            "child",
            SubflowChild,
            Inputs.Of(("question", childQuestion)),
            provenance: null);
        flow.Output(childAnswer);
        return flow;
    }

    [Node]
    public static async Task<SubflowFinal> SubflowParent(
        Artifact<ChildQuestion> question,
        RuntimeResources resources)
    {
        var child = await BuildChildFlow()
            .BuildApplication(new RunConfig { Resources = resources, Traces = true })
            .RunAsync(new ChildQuestion(question.Data.Text)).ConfigureAwait(false);
        var answer = child.Require<ChildAnswer>().Data;
        return new SubflowFinal(
            answer.Text,
            child.Trace?.Id ?? "",
            child.Context.List<ChildAnswer>().Count,
            1);
    }

    [Node]
    public static Answer ReplayAnswer(Artifact<Question> question) => new(question.Data.Text);

    [Node]
    public static Answer ValidateAnswer(Artifact<Question> input) => new(input.Data.Text);
}

/// <summary>Escape-hatch instance step for the parameterized experiment variant.</summary>
internal sealed class VariantSteps(string variant)
{
    [Node]
    public Answer Run(Artifact<Question> input)
    {
        var text = input.Data.Text;
        return new Answer(variant == "upper" ? text.ToUpperInvariant() : text.ToLowerInvariant());
    }
}
