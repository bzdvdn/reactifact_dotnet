using System.Globalization;
using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.ForkLabExample;

/// <summary>
/// Fork-lab: one question, two deterministic investigation strategies on branches
/// (depth vs breadth), a three-way merge (with optional explicit conflict
/// resolution), then evaluation over the merged evidence.
/// </summary>
public static class ForkLabExample
{
    private static readonly (string Source, string Snippet, double Quality)[] Catalog =
    [
        ("doc:overview", "The system reaches ~38% thermal efficiency at steady load.", 0.90),
        ("doc:design", "Heat recovery is coupled to the exhaust loop by design.", 0.80),
        ("doc:field-trial", "Field trials saw a 12% efficiency drop in cold climates.", 0.70),
        ("doc:spec", "The unit is rated 3.2 kW with a 5-minute ramp to full power.", 0.60),
    ];

    /// <summary>Runs the fork → investigate → merge → evaluate demo.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.ForkLab — two strategies on branches, then a merge

                Usage:
                  dotnet run --project examples/Reactifact.ForkLab -- [--question <text>] [--topic <text>]
                      [--conflict] [--json] [--llm]

                --conflict shows a real MergeConflictException and resolves it with an explicit policy.
                """).ConfigureAwait(false);
            return 0;
        }
        var question = ValueOf(args, "--question") ?? "Which design recovers the most thermal energy?";
        var topic = ValueOf(args, "--topic") ?? "thermal energy recovery in HVAC design";
        var conflict = args.Contains("--conflict", StringComparer.OrdinalIgnoreCase);
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        ILLMProvider? llm = null;
        if (args.Contains("--llm", StringComparer.OrdinalIgnoreCase))
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment();
            llm = spec?.Build(onError: failure => Console.Error.WriteLine($"LLM unavailable: {failure.Reason}"));
            if (llm is null)
            {
                await error.WriteLineAsync("No provider configured for --llm.").ConfigureAwait(false);
                return 2;
            }
        }
        var merged = await RunAsync(question, topic, conflict, llm, json ? error : output).ConfigureAwait(false);
        var data = ResultData(merged);
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                .ConfigureAwait(false);
            return 0;
        }
        var budget = merged.Latest<SharedBudget>()?.Data.Tokens;
        await output.WriteLineAsync("fork-lab · merge outcome").ConfigureAwait(false);
        await output.WriteLineAsync($"  llm mode:          {(llm is null ? "deterministic (offline)" : "model")}").ConfigureAwait(false);
        await output.WriteLineAsync($"  merged version:    v{merged.Version}").ConfigureAwait(false);
        var splitText = data.Splits.Count == 0
            ? "none"
            : string.Join(", ", data.Splits.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
        await output.WriteLineAsync($"  evidences:         {data.Evidences} (branch split: {splitText})").ConfigureAwait(false);
        await output.WriteLineAsync($"  budget artifact:   {budget ?? 0} tokens").ConfigureAwait(false);
        await output.WriteLineAsync("  answer text:").ConfigureAwait(false);
        foreach (var line in data.Answer.Split('\n'))
        {
            await output.WriteLineAsync($"    {line}").ConfigureAwait(false);
        }
        await output.WriteLineAsync($"  sources: {(data.Sources.Count == 0 ? "—" : string.Join(", ", data.Sources))}").ConfigureAwait(false);
        await output.WriteLineAsync($"  provenance links: {merged.Relations().Count}").ConfigureAwait(false);
        return 0;
    }

    /// <summary>Runs the full fork/merge/evaluate scenario and returns the merged context.</summary>
    public static async Task<Context> RunAsync(
        string question = "Which design recovers the most thermal energy?",
        string topic = "thermal energy recovery in HVAC design",
        bool conflict = false,
        ILLMProvider? llm = null,
        TextWriter? output = null,
        ITraceStore? traceStore = null)
    {
        var depth = await MakeForkAsync(question, topic, "depth", "depth", llm, traceStore).ConfigureAwait(false);
        var breadth = await MakeForkAsync(question, topic, "breadth", "breadth", llm, traceStore).ConfigureAwait(false);
        if (conflict)
        {
            depth.Update("budget:1", new SharedBudget(120));
            breadth.Update("budget:1", new SharedBudget(60));
            try
            {
                depth = depth.Merge(breadth);
                throw new InvalidOperationException("expected a merge conflict");
            }
            catch (MergeConflictException ex)
            {
                var item = ex.Conflicts[0];
                output?.WriteLine($"[conflict] {item.ArtifactId} current={item.CurrentHash[..8]} other={item.OtherHash[..8]}");
                output?.WriteLine("[policy] keeping the depth fork's budget; reverting breadth's edit and re-merging");
                breadth.Update("budget:1", new SharedBudget(100));
                depth = depth.Merge(breadth, new Dictionary<Type, Func<object, object, object>>
                {
                    [typeof(SharedBudget)] = (mine, _) => mine,
                });
            }
        }
        else
        {
            depth = depth.Merge(breadth);
        }
        depth.Create(new Review(), "review:merged");
        var evaluateResources = new RuntimeResources();
        if (llm is not null)
        {
            evaluateResources.Register<ILLMProvider>(llm);
        }
        var evaluated = await RunFlowAsync(depth, EvaluateFlow(), "evaluate", traceStore, evaluateResources).ConfigureAwait(false);
        return evaluated.Context;
    }

    /// <summary>Presentation-ready summary of a merged context.</summary>
    public static ForkLabResultData ResultData(Context merged)
    {
        ArgumentNullException.ThrowIfNull(merged);
        var answer = merged.Latest<Answer>()?.Data;
        var splits = merged.List<Evidence>()
            .GroupBy(evidence => evidence.Data.Branch, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return new ForkLabResultData(
            answer?.Text ?? "",
            answer?.Sources ?? [],
            splits,
            merged.Version,
            merged.List<Evidence>().Count,
            merged.Relations().Count);
    }

    private static async Task<Context> MakeForkAsync(
        string question,
        string topic,
        string name,
        string kind,
        ILLMProvider? llm,
        ITraceStore? traceStore)
    {
        var baseContext = new Context();
        baseContext.Create(new Question(question, topic), "question:1");
        baseContext.Create(new SharedBudget(100), "budget:1");
        var fork = baseContext.Branch();
        fork.Create(new Strategy(name, kind), $"strategy:{name}");
        var resources = new RuntimeResources();
        if (llm is not null)
        {
            resources.Register<ILLMProvider>(llm);
        }
        var result = await RunFlowAsync(fork, InvestigateFlow(), name, traceStore, resources).ConfigureAwait(false);
        return result.Context;
    }

    private static async Task<RunResult> RunFlowAsync(
        Context context,
        Flow flow,
        string branch,
        ITraceStore? traceStore,
        RuntimeResources? resources = null)
    {
        var app = flow.BuildApplication(new RunConfig
        {
            Resources = resources,
            Traces = true,
            TraceStore = traceStore,
            Budget = new Budget { MaxRuns = 10 },
        }).WithResourceContext(new ResourceContext
        {
            Request = new Dictionary<string, object?> { ["branch"] = branch, ["scope"] = "forklab" },
        });
        return await app.RunAsync(context).ConfigureAwait(false);
    }

    private static Flow InvestigateFlow()
    {
        var flow = new Flow("forklab:investigate");
        var question = flow.Input<Question>().Readonly();
        var strategy = flow.Input<Strategy>();
        var evidence = flow.Node<Evidence>(
            "investigate",
            async ctx =>
            {
                var strategyData = ctx.Value<Strategy>("strategy");
                var questionData = ctx.Get<Question>("question").Data;
                var llm = ctx.Resources.TryGet<ILLMProvider>();
                var items = strategyData.Kind == "depth"
                    ? new[] { (Index: 0, Index1: 1) }
                    : Enumerable.Range(1, Math.Min(3, Catalog.Length - 1)).Select(index => (Index: index, Index1: index + 1));
                var position = 0;
                foreach (var (index, total) in items)
                {
                    ctx.Progress(strategyData.Kind == "depth"
                        ? "depth: wording 1 finding…"
                        : $"breadth: wording finding {++position}/{total}…", ProgressKind.Agent);
                    var (source, snippet, quality) = Catalog[index];
                    var text = await WordingAsync(llm, questionData, snippet, ctx.CancellationToken).ConfigureAwait(false);
                    ctx.Changes.Create(
                        new Evidence(strategyData.Branch, source, text, quality),
                        $"evidence:{strategyData.Branch}:{source}");
                }
                return NodeOutput<Evidence>.None;
            },
            Inputs.Of(("strategy", strategy), ("question", question)),
            provenance: null);
        flow.Output(evidence);
        return flow;
    }

    private static Flow EvaluateFlow()
    {
        var flow = new Flow("forklab:evaluate");
        var question = flow.Input<Question>().Readonly();
        var review = flow.Input<Review>();
        var evidences = flow.Input<Evidence>().Many().Readonly();
        var answer = flow.Node<Answer>(
            "evaluate",
            async ctx =>
            {
                var items = ctx.GetAll<Evidence>("evidences")
                    .OrderByDescending(item => item.Data.Score)
                    .ThenBy(item => item.Data.Source, StringComparer.Ordinal)
                    .ToArray();
                if (items.Length == 0)
                {
                    return NodeOutput<Answer>.None;
                }
                var top = items.Take(3).ToArray();
                var questionData = ctx.Get<Question>("question").Data;
                var llm = ctx.Resources.TryGet<ILLMProvider>();
                ctx.Progress("synthesizing the answer over the merged evidence…", ProgressKind.Agent);
                string text;
                if (llm is null)
                {
                    text = string.Join("\n", top.Select(item => $"[{item.Data.Branch}] {item.Data.Text}"));
                }
                else
                {
                    var facts = string.Join("\n", items.Select(item =>
                        $"- [{item.Data.Branch} / score {item.Data.Score.ToString("0.##", CultureInfo.InvariantCulture)}] {item.Data.Text}"));
                    try
                    {
                        var body = await StructuredLLM.CompleteAsync<AnswerBody>(
                            llm,
                            new LLMRequest
                            {
                                SystemPrompt = "You are a careful research assistant. Synthesize only from the supplied facts; keep branch and source attribution accurate.",
                                Messages =
                                [
                                    LLMMessage.User(
                                        $"Topic: {questionData.Topic}\nQuestion: {questionData.Text}\nFacts:\n{facts}\n\nReturn JSON with a concise answer."),
                                ],
                            },
                            cancellationToken: ctx.CancellationToken).ConfigureAwait(false);
                        text = string.IsNullOrWhiteSpace(body.Text)
                            ? facts
                            : body.Text;
                    }
                    catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
                    {
                        text = facts;
                    }
                }
                var links = items.Select(item => new ProvenanceLink(Relations.SupportedBy, item.Id)).ToArray();
                var answer = new Answer(text, top.Select(item => item.Data.Source).ToArray());
                return NodeOutput.Create(answer, "answer:merged", links);
            },
            Inputs.Of(("review", review), ("question", question), ("evidences", evidences)),
            provenance: null);
        flow.Output(answer);
        return flow;
    }

    private static async Task<string> WordingAsync(
        ILLMProvider? llm,
        Question question,
        string snippet,
        CancellationToken cancellationToken)
    {
        if (llm is null)
        {
            return snippet;
        }
        try
        {
            var body = await StructuredLLM.CompleteAsync<EvidenceBody>(
                llm,
                new LLMRequest
                {
                    SystemPrompt = "You are a careful research assistant. Reword one finding without changing its meaning or inventing facts.",
                    Messages =
                    [
                        LLMMessage.User(
                            $"Topic: {question.Topic}\nQuestion: {question.Text}\nFinding: {snippet}\n\nReturn JSON with the reworded finding."),
                    ],
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(body.Text) ? snippet : body.Text;
        }
        catch (Exception ex) when (ex is LLMStructuredOutputException or LLMProviderException or HttpRequestException or InvalidOperationException)
        {
            return snippet;
        }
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

/// <summary>Presentation payload for the fork-lab summary.</summary>
/// <param name="Answer">Synthesized answer text.</param>
/// <param name="Sources">Top source ids.</param>
/// <param name="Splits">Evidence count per branch.</param>
/// <param name="Version">Merged context version.</param>
/// <param name="Evidences">Total merged evidence artifacts.</param>
/// <param name="Relations">Total provenance edges.</param>
public sealed record ForkLabResultData(
    string Answer,
    IReadOnlyList<string> Sources,
    IReadOnlyDictionary<string, int> Splits,
    int Version,
    int Evidences,
    int Relations);
