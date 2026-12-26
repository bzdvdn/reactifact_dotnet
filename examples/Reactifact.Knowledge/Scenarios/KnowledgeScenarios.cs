namespace Reactifact.KnowledgeExample;

/// <summary>
/// ScenarioLab regression scenarios for the knowledge assistant (the .NET
/// counterpart of Python's <c>examples/knowledge/scenarios</c>).
/// </summary>
public static class KnowledgeScenarios
{
    /// <summary>Flagship deterministic GPU-cost question.</summary>
    public const string GpuCostQuestion = "how much does gpu cost in total?";

    /// <summary>Follow-up question used by the multi-turn memory scenario.</summary>
    public const string FollowUpQuestion = "how do I set up billing alerts for that?";

    /// <summary>Runs the flagship scenario: the GPU total is computed, not guessed.</summary>
    public static ScenarioResult GpuCost(KnowledgeBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var lab = new ScenarioLab(KnowledgeAssistant.BuildApplication(null, backend));
        return lab.Run(
            "knowledge: gpu cost answer is computed, not guessed",
            scenario => scenario
                .Seed(new UserQuery(GpuCostQuestion, "scenario"))
                .Expect<Calculation>(
                    artifact => artifact.Data.Value == 3580 && artifact.Data.Column == "gpu cost usd",
                    "sum of the gpu cost usd column in gpu_usage.csv")
                .Expect<Answer>(
                    artifact => artifact.Data.Text.Contains("3580", StringComparison.Ordinal) &&
                                artifact.Data.Sources.Contains("costs:gpu_usage.csv"),
                    "answer cites the calculated total and its source")
                .ExpectOutcome(RunOutcome.Completed)
                .ExpectErrors(0));
    }

    /// <summary>Runs the greeting fast-path scenario (no research, no model call).</summary>
    public static ScenarioResult Greeting(KnowledgeBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var lab = new ScenarioLab(KnowledgeAssistant.BuildApplication(null, backend));
        return lab.Run(
            "knowledge: greeting fast-path skips the model",
            scenario => scenario
                .Seed(new UserQuery("hello", "scenario"))
                .Expect<ChatReply>(reply => reply.Data.Kind == "greeting")
                .ExpectAbsent<ResearchTurn>()
                .ExpectOutcome(RunOutcome.Completed)
                .ExpectErrors(0));
    }

    /// <summary>
    /// Multi-turn scenario: verifies the conversation memory passed to a
    /// follow-up turn still carries the first question and its computed answer.
    /// </summary>
    public static async Task<string> MemoryAsync(
        KnowledgeBackend backend,
        ISessionStore? store = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        store ??= new InMemorySessionStore();
        const string sessionId = "scenario-memory";
        var chat = KnowledgeAssistant.BuildChat(store, null, backend);
        var first = await chat.InvokeAsync(GpuCostQuestion, sessionId, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (!first.Reply.Contains("3580", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("memory scenario: first turn did not compute 3580");
        }
        await chat.InvokeAsync(FollowUpQuestion, sessionId, cancellationToken: cancellationToken).ConfigureAwait(false);
        Context? context = store is IAsyncSessionStore asyncStore
            ? await asyncStore.LoadAsync(sessionId, cancellationToken).ConfigureAwait(false)
            : store.Load(sessionId);
        if (context is null)
        {
            throw new InvalidOperationException("memory scenario: session was not persisted");
        }
        var secondQuery = context.List<UserQuery>().LastOrDefault();
        if (secondQuery is null)
        {
            throw new InvalidOperationException("memory scenario: follow-up query artifact is missing");
        }
        var memory = KnowledgeCommon.ConversationText(context, secondQuery.Id);
        if (!memory.Contains(GpuCostQuestion, StringComparison.Ordinal) ||
            !memory.Contains("3580", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("memory scenario: prior question/answer missing from conversation text");
        }
        return memory;
    }
}
