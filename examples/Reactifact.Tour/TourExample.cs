using System.Text.Json;
using Reactifact.AI;
using Reactifact.Knowledge;
using Reactifact.Sqlite;

namespace Reactifact.TourExample;

/// <summary>
/// Compact feature tour: independent deterministic scenes demonstrating core
/// primitives, HITL, resources, knowledge, time travel, conflicts, subflows,
/// map-reduce, swarm, replay, experiments, validation, memory and tool catalog.
/// </summary>
public static class TourExample
{
    private static readonly string[] SceneNames =
    [
        "state", "reactive", "durable", "model", "resilience", "hitl",
        "keyed_resources", "knowledge", "time_travel", "events", "conflicts",
        "subflow", "map_reduce", "swarm", "replay", "experiment", "validate",
        "memory", "catalog",
    ];

    /// <summary>Runs the CLI: all scenes or one with <c>--scene</c>.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync($"""
                Reactifact.Tour — compact feature tour

                Usage:
                  dotnet run --project examples/Reactifact.Tour -- [--scene <name> | all] [--json] [--llm]
                      [--db <path>]

                Scenes: {string.Join(", ", SceneNames)}
                """).ConfigureAwait(false);
            return 0;
        }
        var scene = ValueOf(args, "--scene") ?? "all";
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var useLlm = args.Contains("--llm", StringComparer.OrdinalIgnoreCase);
        ILLMProvider? provider = null;
        if (useLlm)
        {
            DotEnv.Load();
            var spec = LLMSpec.DetectEnvironment();
            provider = spec?.Build(onError: _ => { });
            if (provider is null)
            {
                await error.WriteLineAsync("No provider configured for --llm.").ConfigureAwait(false);
                return 2;
            }
        }
        var selected = scene == "all" ? SceneNames : [scene];
        if (selected.Any(name => !SceneNames.Contains(name, StringComparer.Ordinal)))
        {
            await error.WriteLineAsync($"unknown scene '{scene}'").ConfigureAwait(false);
            return 2;
        }
        var reports = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            foreach (var name in selected)
            {
                reports[name] = await RunSceneAsync(name, provider, ValueOf(args, "--db")).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await error.WriteLineAsync($"{ex.GetType().Name}: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(reports, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                .ConfigureAwait(false);
            return 0;
        }
        foreach (var pair in reports)
        {
            await output.WriteLineAsync($"{pair.Key} —").ConfigureAwait(false);
            if (pair.Value is IReadOnlyDictionary<string, object?> report)
            {
                foreach (var item in report)
                {
                    await output.WriteLineAsync($"  {item.Key}: {FormatValue(item.Value)}").ConfigureAwait(false);
                }
            }
        }
        return 0;
    }

    private sealed record Seed(string Text);
    private sealed record Draft(string Text, int Revision = 0);
    private sealed record Topic(string Name);
    private sealed record Policy(int MaxFacts);
    private sealed record Fact(string Topic, string Text);
    private sealed record Digest(string Topic, IReadOnlyList<string> Facts, int MaxFacts);
    private sealed record Job(string Text);
    private sealed record Done(string Text);
    private sealed record Question(string Text);
    private sealed record Answer(string Text);
    private sealed record Facts(IReadOnlyList<string> Lines);
    private sealed record Brief(string Text);
    private sealed record Note(string Text);
    private sealed record Trigger(string Text);
    private sealed record RefundRequest(string OrderId, int Amount);
    private sealed record Approval(bool Approved, string Note = "");
    private sealed record Decision(string Text);
    private sealed record ChildQuestion(string Text);
    private sealed record ChildAnswer(string Text);
    private sealed record SubflowFinal(string Text, string ChildRunId, int ChildOutputs, int Relations);
    private sealed record MemoryValue(string Value);
    private sealed record FailureModel(bool TimedOut, string Answer, int ArtifactsAfterTimeout);
    private sealed record CatalogArgs(string Command);

    private static async Task<Dictionary<string, object?>> RunSceneAsync(string name, ILLMProvider? provider, string? dbPath)
    {
        return name switch
        {
            "state" => await RunStateAsync().ConfigureAwait(false),
            "reactive" => await RunReactiveAsync().ConfigureAwait(false),
            "durable" => await RunDurableAsync(dbPath).ConfigureAwait(false),
            "model" => await RunModelAsync(provider).ConfigureAwait(false),
            "resilience" => await RunResilienceAsync().ConfigureAwait(false),
            "hitl" => await RunHitlAsync().ConfigureAwait(false),
            "keyed_resources" => await RunKeyedResourcesAsync().ConfigureAwait(false),
            "knowledge" => await RunKnowledgeAsync().ConfigureAwait(false),
            "time_travel" => await RunTimeTravelAsync().ConfigureAwait(false),
            "events" => await RunEventsAsync().ConfigureAwait(false),
            "conflicts" => await RunConflictsAsync().ConfigureAwait(false),
            "subflow" => await RunSubflowAsync().ConfigureAwait(false),
            "map_reduce" => await RunMapReduceAsync().ConfigureAwait(false),
            "swarm" => await RunSwarmAsync().ConfigureAwait(false),
            "replay" => await RunReplayAsync().ConfigureAwait(false),
            "experiment" => await RunExperimentAsync().ConfigureAwait(false),
            "validate" => RunValidate(),
            "memory" => await RunMemoryAsync().ConfigureAwait(false),
            "catalog" => await RunCatalogAsync().ConfigureAwait(false),
            _ => throw new InvalidOperationException($"unknown scene '{name}'"),
        };
    }

    private static async Task<Dictionary<string, object?>> RunStateAsync()
    {
        var flow = new Flow("state");
        var seed = flow.Input<Seed>();
        var start = flow.Node<Draft>(
            "state-start",
            ctx =>
            {
                var value = ctx.Get<Seed>("seed").Data.Text;
                ctx.Changes.Create(new Draft(value, 0), "draft:1");
                return NodeOutput<Draft>.None;
            },
            Inputs.Of(("seed", seed)),
            provenance: null);
        var watch = flow.Watch<Draft>().Where(draft => draft.Revision < 2);
        var polish = flow.Node<Draft>(
            "state-polish",
            ctx =>
            {
                var draft = ctx.Get<Draft>("draft").Data;
                return NodeOutput.Updated("draft:1", new Draft(draft.Text + "!", draft.Revision + 1));
            },
            Inputs.Of(("draft", watch)),
            provenance: null);
        flow.Output(polish);
        var result = await flow.BuildApplication().RunAsync(new Seed("versioned artifacts"), budget: new Budget { MaxRuns = 20 })
            .ConfigureAwait(false);
        var current = result.Context.Require<Draft>("draft:1").Data;
        var versions = result.Context.VersionHistory("draft:1");
        var historical = result.Context.At(1).Get<Draft>("draft:1");
        _ = start;
        return new Dictionary<string, object?>
        {
            ["current"] = current.Text,
            ["revision"] = current.Revision,
            ["versions"] = versions.Select(version => ((Draft)version.Data).Revision).ToArray(),
            ["historical_revision"] = historical?.Data.Revision,
            ["history_len"] = result.Context.History().Count,
            ["version"] = result.Context.Version,
        };
    }

    private static async Task<Dictionary<string, object?>> RunReactiveAsync()
    {
        var flow = new Flow("reactive");
        var topic = flow.Input<Topic>();
        var policy = flow.Input<Policy>();
        var fanOut = flow.Node<Fact>(
            "reactive-fanout",
            ctx =>
            {
                var topicName = ctx.Get<Topic>("topic").Data.Name;
                foreach (var (id, text) in new[]
                {
                    ("fact:1", "typed inputs"), ("fact:2", "debounced fan-out"), ("fact:3", "scoped history"),
                })
                {
                    ctx.Changes.Create(new Fact(topicName, text), id);
                }
                return NodeOutput<Fact>.None;
            },
            Inputs.Of(("topic", topic)),
            provenance: null);
        var collect = flow.Node<Digest>(
            "reactive-collect",
            ctx =>
            {
                var facts = ctx.GetAll<Fact>("facts").Select(fact => fact.Data.Text).ToArray();
                var topicData = ctx.Get<Topic>("topic").Data;
                var policyData = ctx.Get<Policy>("policy").Data;
                return new Digest(topicData.Name, facts, policyData.MaxFacts);
            },
            Inputs.Of(("facts", fanOut.Created.Debounce().Many()), ("policy", policy.Readonly()), ("topic", topic.Readonly())),
            provenance: null);
        flow.Output(collect);
        var context = new Context();
        context.Create(new Topic("durability"), "topic:1");
        context.Create(new Policy(3), "policy:1");
        var result = await flow.BuildApplication().RunAsync(context, budget: new Budget { MaxRuns = 20 }).ConfigureAwait(false);
        var digest = AssertSingle(result.Context.List<Digest>());
        return new Dictionary<string, object?>
        {
            ["topic"] = digest.Data.Topic,
            ["digest_count"] = result.Context.List<Digest>().Count,
            ["facts"] = digest.Data.Facts.ToArray(),
            ["max_facts"] = digest.Data.MaxFacts,
        };
    }

    private static async Task<Dictionary<string, object?>> RunDurableAsync(string? dbPath)
    {
        var temporary = dbPath is null;
        var path = dbPath is null
            ? Path.Combine(Path.GetTempPath(), $"tour-{Guid.NewGuid():N}.db")
            : Path.GetFullPath(dbPath);
        var flow = new Flow("durable");
        var job = flow.Input<Job>();
        var done = flow.Node<Done>(
            "durable-done",
            ctx => new Done(ctx.Get<Job>("job").Data.Text.ToUpperInvariant()),
            Inputs.Of(("job", job)),
            provenance: null);
        flow.Output(done);
        try
        {
            var firstStore = new SqliteSessionStore(path);
            var seed = new Context();
            seed.Create(new Job("survive a restart"), "job:1");
            firstStore.Save("tour", seed);
            var loadedContext = new SqliteSessionStore(path).Load("tour");
            var result = await flow.BuildApplication().RunAsync(loadedContext!)
                .ConfigureAwait(false);
            result.Context.Resources?.Dispose();
            new SqliteSessionStore(path).Save("tour", result.Context);
            var replayed = await Replay.VerifyAsync(flow.BuildApplication(), seed).ConfigureAwait(false);
            return new Dictionary<string, object?>
            {
                ["loaded"] = loadedContext is not null,
                ["done"] = result.Require<Done>().Data.Text,
                ["replayed"] = replayed.Verified,
                ["version"] = result.Context.Version,
            };
        }
        finally
        {
            if (temporary)
            {
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    try { File.Delete(path + suffix); } catch (IOException) { }
                }
            }
        }
    }

    private static async Task<Dictionary<string, object?>> RunModelAsync(ILLMProvider? provider)
    {
        var flow = new Flow("model");
        var facts = flow.Input<Facts>();
        var brief = flow.Node<Brief>(
            "model-brief",
            async ctx =>
            {
                var lines = ctx.Get<Facts>("facts").Data.Lines;
                var llm = ctx.Resources.TryGet<ILLMProvider>();
                if (llm is not null)
                {
                    try
                    {
                        var response = await llm.CompleteAsync(new LLMRequest
                        {
                            SystemPrompt = "You are a precise technical writer. Reply with one sentence.",
                            Messages = [LLMMessage.User("Summarize:\n" + string.Join("\n", lines.Select(line => "- " + line)))],
                        }, ctx.CancellationToken).ConfigureAwait(false);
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
            },
            Inputs.Of(("facts", facts)),
            provenance: null);
        flow.Output(brief);
        var resources = new RuntimeResources();
        if (provider is not null)
        {
            resources.Register<ILLMProvider>(provider);
        }
        var result = await flow.BuildApplication(new RunConfig { Resources = resources }).RunAsync(new Facts(
            ["steps react to typed artifacts", "effects compile into atomic patches", "sessions resume from last generation"]))
            .ConfigureAwait(false);
        return new Dictionary<string, object?>
        {
            ["mode"] = provider is null ? "offline" : "model",
            ["brief"] = result.Require<Brief>().Data.Text,
        };
    }

    private sealed class FlakyProvider : ILLMProvider
    {
        private int _calls;
        public int Calls => _calls;

        public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                throw new HttpRequestException("transient upstream failure");
            }
            return ValueTask.FromResult(LLMResponse.Text("RETRY ME", "fake"));
        }

        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            yield return new LLMStreamEvent(Text: response.Message.Content, Completed: true);
        }
    }

    private static async Task<Dictionary<string, object?>> RunResilienceAsync()
    {
        var flaky = new FlakyProvider();
        var resilient = new ResilientLLMProvider(flaky, TimeSpan.FromSeconds(2), retryAttempts: 2, retryBackoff: TimeSpan.Zero);
        var response = await resilient.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("retry")] }).ConfigureAwait(false);
        var slowFlow = new Flow("slow");
        var slowJob = slowFlow.Input<Job>();
        var slow = slowFlow.Node<Done>(
            "slow",
            async ctx =>
            {
                await Task.Delay(200, ctx.CancellationToken).ConfigureAwait(false);
                return new Done(ctx.Get<Job>("job").Data.Text);
            },
            Inputs.Of(("job", slowJob)),
            provenance: null);
        slowFlow.Output(slow);
        var slowResult = await slowFlow.BuildApplication().RunAsync(
            new Job("too slow"), budget: new Budget { MaxDuration = TimeSpan.FromMilliseconds(20) }).ConfigureAwait(false);
        return new Dictionary<string, object?>
        {
            ["attempts"] = flaky.Calls,
            ["answer"] = response.Message.Content ?? "",
            ["timed_out"] = slowResult.Outcome == RunOutcome.BudgetTimeExceeded,
            ["artifacts_after_timeout"] = slowResult.Context.List<Done>().Count,
        };
    }

    private static async Task<Dictionary<string, object?>> RunHitlAsync()
    {
        var flow = new Flow("refunds");
        var request = flow.Input<RefundRequest>();
        var asked = flow.Node<Approval>(
            "ask",
            ctx =>
            {
                var data = ctx.Get<RefundRequest>("request").Data;
                return ctx.Ask<Approval>(
                    $"Approve refund of {data.Amount} for {data.OrderId}?",
                    QuestionKind.Approval,
                    notes: new Dictionary<string, object?> { ["order_id"] = data.OrderId },
                    id: "approval:refund");
            },
            Inputs.Of(("request", request)),
            provenance: null);
        var answerWatch = flow.Watch<Approval>();
        var publish = flow.Node<Decision>(
            "publish",
            ctx =>
            {
                var approval = ctx.Get<Approval>("approval").Data;
                return new Decision($"{(approval.Approved ? "approved" : "rejected")}: {approval.Note}".Trim());
            },
            Inputs.Of(("approval", answerWatch)),
            provenance: null);
        flow.Output(publish);
        _ = asked;
        var app = flow.BuildApplication();
        var first = await app.RunAsync(new RefundRequest("A-17", 4200)).ConfigureAwait(false);
        var pending = AssertSingle(first.Context.PendingQuestions());
        first.Context.ResolveQuestion(pending.Id, new Approval(true, "within policy"));
        var second = await app.RunAsync(first.Context).ConfigureAwait(false);
        var updated = second.Context.Require<PendingQuestion>(pending.Id);
        return new Dictionary<string, object?>
        {
            ["answered"] = updated.Data.Status == QuestionStatus.Answered,
            ["schema_present"] = !string.IsNullOrWhiteSpace(updated.Data.AnswerTypeId),
            ["note"] = ((Approval)updated.Data.Resolution!).Note,
            ["final"] = second.Require<Decision>().Data.Text,
        };
    }

    private sealed record SeedFinal(string Text);

    private static async Task<Dictionary<string, object?>> RunKeyedResourcesAsync()
    {
        var primary = new ResourceKey<string>("primary");
        var archive = new ResourceKey<string>("archive");
        var resources = new RuntimeResources();
        resources.Register(primary, "primary:103/1000");
        resources.Register(archive, "archive:2/50");
        var flow = new Flow("keyed-resources");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<SeedFinal>(
            "keyed",
            ctx =>
            {
                var p = ctx.Resources.Get(primary);
                var a = ctx.Resources.Get(archive);
                var runbook = ctx.Resources.Get("runbook") as string;
                return new SeedFinal($"{ctx.Get<Seed>("seed").Data.Text} {p} => {runbook} [{a}]");
            },
            Inputs.Of(("seed", seed)),
            provenance: null);
        flow.Output(answer);
        resources.Set("runbook", "runbook:restart the worker");
        var result = await flow.BuildApplication(new RunConfig { Resources = resources }).RunAsync(new Seed("09:41"))
            .ConfigureAwait(false);
        return new Dictionary<string, object?> { ["text"] = result.Require<SeedFinal>().Data.Text };
    }

    private static async Task<Dictionary<string, object?>> RunKnowledgeAsync()
    {
        var connector = InMemoryConnector.FromText(new Dictionary<string, string>
        {
            ["refund.md"] = "# Refunds\n\nRefunds within 30 days.\n\n# Billing\n\nInvoices are monthly.",
            ["install.md"] = "# Install\n\nRun pip install reactifact.",
            ["monitoring.md"] = "# Monitoring\n\nAlerts and metrics retention.",
        });
        var index = new MemoryIndex();
        var pipeline = new KnowledgePipeline(connector, new HashEmbedder(64), index: index, documentConcurrency: 1);
        var report = await pipeline.RunAsync().ConfigureAwait(false);
        var hits = await pipeline.QueryAsync("refund policy", topK: 3, hybrid: true).ConfigureAwait(false);
        var metrics = await RetrievalEvaluator.EvaluateAsync(
            [new RetrievalCase("refund policy", new[] { "refund.md" })],
            async (query, k, ct) => (await pipeline.QueryAsync(query, topK: k, hybrid: true).ConfigureAwait(false))
                .Select(hit => hit.SourceUri).ToArray(),
            k: 3).ConfigureAwait(false);
        var aggregate = metrics.Aggregate();
        return new Dictionary<string, object?>
        {
            ["documents"] = report.DocumentsIngested,
            ["chunks"] = report.ChunksIndexed,
            ["hits"] = hits.Select(hit => hit.SourceUri).ToArray(),
            ["score_kind"] = hits.Count > 0 ? hits[0].ScoreKind : "",
            ["recall"] = aggregate["recall"],
            ["mrr"] = aggregate["mrr"],
        };
    }

    private static async Task<Dictionary<string, object?>> RunTimeTravelAsync()
    {
        var flow = new Flow("time-travel");
        var job = flow.Input<Job>();
        var done = flow.Node<Done>(
            "finish",
            ctx => new Done(ctx.Get<Job>("job").Data.Text.ToUpperInvariant()),
            Inputs.Of(("job", job)),
            provenance: null);
        flow.Output(done);
        var app = flow.BuildApplication();
        var store = new InMemorySessionStore();
        var first = await app.RunAsync(new Job("first")).ConfigureAwait(false);
        store.Save("time-travel", first.Context);
        var session = store.Load("time-travel")!;
        session.Create(new Job("second"), "job:2");
        var second = await app.RunAsync(session).ConfigureAwait(false);
        store.Save("time-travel", second.Context);
        var checkpoints = store.Checkpoints("time-travel");
        var snapshot = store.LoadAt("time-travel", checkpoints[0]);
        var fork = store.Fork("time-travel", "time-travel-fork", atCheckpoint: checkpoints[0]);
        return new Dictionary<string, object?>
        {
            ["versions"] = checkpoints.Select(checkpoint => checkpoint.Version).ToArray(),
            ["live"] = store.Load("time-travel")!.Latest<Done>()!.Data.Text,
            ["snapshot"] = snapshot?.Latest<Done>()?.Data.Text ?? "",
            ["fork_version"] = fork.Version,
            ["fork"] = fork.Latest<Done>()?.Data.Text ?? "",
        };
    }

    private sealed class InlineProgress(Action<ProgressEvent> report) : IProgress<ProgressEvent>
    {
        public void Report(ProgressEvent value) => report(value);
    }

    private static async Task<Dictionary<string, object?>> RunEventsAsync()
    {
        var flow = new Flow("events");
        var question = flow.Input<ChildQuestion>();
        var answer = flow.Node<ChildAnswer>(
            "events",
            ctx =>
            {
                ctx.Progress("calling the model…", ProgressKind.Status, new Dictionary<string, object?> { ["source"] = "tour" });
                return new ChildAnswer(ctx.Get<ChildQuestion>("question").Data.Text.ToUpperInvariant());
            },
            Inputs.Of(("question", question)),
            provenance: null);
        flow.Output(answer);
        var events = new List<ProgressEvent>();
        var result = await flow.BuildApplication().RunAsync(
            new ChildQuestion("hi"), budget: null, progress: new InlineProgress(events.Add)).ConfigureAwait(false);
        var custom = events.FirstOrDefault(item => item.Message == "calling the model…");
        return new Dictionary<string, object?>
        {
            ["first"] = events.FirstOrDefault()?.Kind.ToString() ?? "",
            ["last"] = events.LastOrDefault()?.Kind.ToString() ?? "",
            ["custom"] = custom?.Message ?? "",
            ["writes"] = result.Context.List<ChildAnswer>().Count,
            ["outcome"] = result.Outcome.ToString(),
        };
    }

    private static Task<Dictionary<string, object?>> RunConflictsAsync()
    {
        var context = new Context();
        var note = context.Create(new Note("base"), "note:1");
        context.Update(note, new Note("left"), expectedVersion: 1);
        var conflictRaised = false;
        int? actual = null;
        try
        {
            context.Update("note:1", new Note("stale"), expectedVersion: 1);
        }
        catch (ArtifactConflict ex)
        {
            conflictRaised = true;
            actual = ex.Actual;
        }
        var baseContext = new Context();
        baseContext.Create(new Note("base"), "note:1");
        var left = baseContext.Branch();
        var right = baseContext.Branch();
        left.Update("note:1", new Note("left"));
        right.Update("note:1", new Note("right"));
        var mergeConflict = false;
        try
        {
            _ = left.Merge(right);
        }
        catch (MergeConflictException)
        {
            mergeConflict = true;
        }
        var merged = left.Merge(right, new Dictionary<Type, Func<object, object, object>>
        {
            [typeof(Note)] = (mine, theirs) => new Note(((Note)mine).Text + "+" + ((Note)theirs).Text),
        });
        return Task.FromResult(new Dictionary<string, object?>
        {
            ["conflict_raised"] = conflictRaised,
            ["conflict_actual"] = actual,
            ["artifact_after"] = context.Require<Note>("note:1").Data.Text,
            ["merge_conflict"] = mergeConflict,
            ["merged"] = merged.Require<Note>("note:1").Data.Text,
        });
    }

    private static async Task<Dictionary<string, object?>> RunSubflowAsync()
    {
        var childFlow = new Flow("child");
        var childQuestion = childFlow.Input<ChildQuestion>();
        var childAnswer = childFlow.Node<ChildAnswer>(
            "child",
            ctx => new ChildAnswer(ctx.Get<ChildQuestion>("question").Data.Text.ToUpperInvariant()),
            Inputs.Of(("question", childQuestion)),
            provenance: null);
        childFlow.Output(childAnswer);
        var parentFlow = new Flow("parent");
        var question = parentFlow.Input<ChildQuestion>();
        var final = parentFlow.Node<SubflowFinal>(
            "parent",
            async ctx =>
            {
                var input = ctx.Get<ChildQuestion>("question");
                var child = await childFlow.BuildApplication(new RunConfig { Resources = ctx.Resources, Traces = true })
                    .RunAsync(new ChildQuestion(input.Data.Text)).ConfigureAwait(false);
                var answer = child.Require<ChildAnswer>().Data;
                return new SubflowFinal(
                    answer.Text,
                    child.Trace?.Id ?? "",
                    child.Context.List<ChildAnswer>().Count,
                    1);
            },
            Inputs.Of(("question", question)),
            provenance: null);
        parentFlow.Output(final);
        var result = await parentFlow.BuildApplication().RunAsync(new ChildQuestion("hello from subflow")).ConfigureAwait(false);
        var data = result.Require<SubflowFinal>().Data;
        result.Context.Link(result.Require<SubflowFinal>().Id, Relations.SupportedBy, result.Context.List<ChildQuestion>()[0].Id);
        return new Dictionary<string, object?>
        {
            ["final"] = data.Text,
            ["child_run_id"] = data.ChildRunId,
            ["child_outputs"] = data.ChildOutputs,
            ["relations"] = result.Context.Relations().Count,
        };
    }

    private static async Task<Dictionary<string, object?>> RunMapReduceAsync()
    {
        var result = await Reactifact.MapReduce.RunAsync(
            new Context(),
            ["alpha", "beta", "gamma"],
            (task, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?>
            {
                ["text"] = ((string)task.Payload["value"]!).ToUpperInvariant(),
            }),
            (rows, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?>
            {
                ["joined"] = string.Join(" | ", rows.Select(row => row["text"])),
            }),
            key: "tour",
            concurrency: 3).ConfigureAwait(false);
        return new Dictionary<string, object?>
        {
            ["tasks"] = result.Plan.Data.TaskIds.Count,
            ["results"] = result.Results.Count,
            ["failures"] = result.Failures.Count,
            ["reduced"] = result.Reduced?.Data.Payload["joined"],
            ["version"] = result.Context.Version,
        };
    }

    private static Flow AgentFlow<TInput, TOutput>(string name, Func<TInput, TOutput> handler)
    {
        var flow = new Flow(name);
        var source = flow.Input<TInput>(name);
        var output = flow.Node<TOutput>(
            name,
            ctx => handler(ctx.Get<TInput>(name).Data),
            Inputs.Of((name, source)),
            provenance: null);
        flow.Output(output);
        return flow;
    }

    private static async Task<Dictionary<string, object?>> RunSwarmAsync()
    {
        var triage = AgentFlow<Question, Handoff>("triage", question => new Handoff
        {
            To = "billing",
            Reason = "refund request",
            Payload = new Dictionary<string, object?> { ["text"] = question.Text },
        });
        var billing = AgentFlow<Handoff, Answer>("billing", handoff =>
            new Answer($"billing handled: {handoff.Payload["text"]}"));
        var result = await Reactifact.Swarm.RunAsync(
            new Context(),
            new Dictionary<string, Flow> { ["triage"] = triage, ["billing"] = billing },
            start: "triage",
            input: new Question("refund please"),
            finalType: typeof(Answer),
            maxHops: 4).ConfigureAwait(false);
        var handoff = result.Handoffs[0].Data;
        return new Dictionary<string, object?>
        {
            ["final"] = ((Answer)result.Final!.Data).Text,
            ["hops"] = result.Handoffs.Count,
            ["from"] = handoff.FromAgent,
            ["to"] = handoff.To,
            ["run_ids"] = result.RunIds.Count,
            ["relations"] = result.Context.Relations().Count,
        };
    }

    private static async Task<Dictionary<string, object?>> RunReplayAsync()
    {
        var flow = new Flow("replay");
        var question = flow.Input<Question>();
        var answer = flow.Node<Answer>(
            "agent",
            ctx => new Answer(ctx.Get<Question>("question").Data.Text),
            Inputs.Of(("question", question)),
            provenance: null);
        flow.Output(answer);
        var seed = new Context();
        seed.Create(new Question("replay me"), "question:1");
        var app = flow.BuildApplication();
        var first = await app.RunAsync(seed).ConfigureAwait(false);
        var replay = await Replay.VerifyAsync(app, seed).ConfigureAwait(false);
        return new Dictionary<string, object?>
        {
            ["recorded"] = first.Require<Answer>().Data.Text,
            ["replayed"] = replay.Verified ? first.Require<Answer>().Data.Text : "",
            ["same"] = replay.Verified && replay.ActualHash == replay.ReplayedHash,
            ["hash"] = replay.ActualHash,
        };
    }

    private static async Task<Dictionary<string, object?>> RunExperimentAsync()
    {
        Flow Variant(string variant)
        {
            var flow = new Flow("experiment-" + variant);
            var input = flow.Input<Question>();
            var answer = flow.Node<Answer>(
                "answer",
                ctx =>
                {
                    var text = ctx.Get<Question>("input").Data.Text;
                    return new Answer(variant == "upper" ? text.ToUpperInvariant() : text.ToLowerInvariant());
                },
                Inputs.Of(("input", input)),
                provenance: null);
            flow.Output(answer);
            return flow;
        }
        var dataset = new EvalDataset<string, string>(
            "variants",
            [new EvalCase<string, string>("a", "Alpha", "ALPHA"), new EvalCase<string, string>("b", "Beta", "BETA")]);
        var rows = new List<Dictionary<string, object?>>();
        foreach (var variant in new[] { "upper", "lower" })
        {
            var runner = new EvalRunner(new ScenarioLab(Variant(variant).BuildApplication()));
            var report = await runner.RunAsync(
                dataset,
                (scenario, text) => scenario.Seed(new Question(text)),
                result => result.Context.Latest<Answer>()!.Data.Text,
                (actual, expected) => Metrics.Text(actual, expected)).ConfigureAwait(false);
            rows.Add(new Dictionary<string, object?> { ["variant"] = variant, ["quality"] = report.Total == 0 ? 0.0 : (double)report.Passed / report.Total });
        }
        var winner = rows.OrderByDescending(row => (double)row["quality"]!).First()["variant"];
        return new Dictionary<string, object?> { ["winner"] = winner, ["rows"] = rows.ToArray() };
    }

    private static Dictionary<string, object?> RunValidate()
    {
        var good = new Flow("good");
        var input = good.Input<Question>();
        good.Output(good.Node<Answer>("answer", ctx => new Answer(ctx.Get<Question>("input").Data.Text), Inputs.Of(("input", input))));
        var goodErrors = good.Validate();
        var bad = new Flow("bad");
        _ = bad.Input<Question>();
        var badErrors = bad.Validate();
        return new Dictionary<string, object?>
        {
            ["ok"] = goodErrors.Count == 0,
            ["warnings"] = goodErrors.Count,
            ["bad_codes"] = badErrors.ToArray(),
            ["bad_render"] = "error: " + string.Join("; ", badErrors),
        };
    }

    private static async Task<Dictionary<string, object?>> RunMemoryAsync()
    {
        var store = new MemoryStore(new InMemoryKeyValueStore());
        await store.PutAsync("tone", new Dictionary<string, object?> { ["value"] = "concise" }, "user:alice",
            text: "concise").ConfigureAwait(false);
        await store.PutAsync("escalation", new Dictionary<string, object?> { ["value"] = "page on-call" }, "team:ops",
            text: "escalation on-call").ConfigureAwait(false);
        var userHits = await store.RecallAsync("concise", "user:alice").ConfigureAwait(false);
        var teamHits = await store.RecallAsync("escalation", "team:ops").ConfigureAwait(false);
        var cross = await store.RecallAsync("concise", "team:ops").ConfigureAwait(false);
        var forgotten = store.Forget("user:alice") + store.Forget("team:ops");
        return new Dictionary<string, object?>
        {
            ["user_top"] = userHits[0].Record.Key,
            ["user_hits"] = userHits.Select(hit => hit.Record.Key).ToArray(),
            ["team_hits"] = teamHits.Select(hit => hit.Record.Key).ToArray(),
            ["cross_namespace"] = cross.Select(hit => hit.Record.Key).ToArray(),
            ["forgotten"] = forgotten,
        };
    }

    private static async Task<Dictionary<string, object?>> RunCatalogAsync()
    {
        var addNote = new LLMTool
        {
            Name = "add_note",
            Title = "Add note",
            Description = "Add a note",
            Group = "notes",
            Tags = ["notes", "write"],
            Keywords = ["saving", "new"],
            WhenToUse = "when saving a new note",
            Mutating = true,
            Handler = (arguments, _, _) => ValueTask.FromResult<object?>("note added:" + arguments),
        };
        var deleteNote = new LLMTool
        {
            Name = "delete_note",
            Description = "Delete a note",
            Group = "notes",
            Tags = ["notes", "write"],
            Handler = (_, _, _) => ValueTask.FromResult<object?>("note deleted"),
        };
        var findNote = new LLMTool
        {
            Name = "find_note",
            Description = "Find a note",
            Group = "notes",
            Tags = ["notes", "read"],
            Handler = (_, _, _) => ValueTask.FromResult<object?>("note found"),
        };
        var catalog = new LLMToolCatalog(
            [],
            [
                new DeferredToolGroup
                {
                    GroupId = "notes",
                    ToolNames = ["add_note", "delete_note", "find_note"],
                    Loader = _ => ValueTask.FromResult<IReadOnlyList<LLMTool>>([addNote, deleteNote, findNote]),
                },
            ],
            searchEnabled: true,
            invokeEnabled: true);
        var initial = catalog.VisibleTools().Select(tool => tool.Name).ToArray();
        var hits = catalog.Search("note").Select(tool => tool.Name).ToArray();
        await catalog.LoadGroupAsync("notes", ["add_note"]).ConfigureAwait(false);
        var added = await catalog.InvokeAsync("add_note", "{\"text\":\"hello\"}").ConfigureAwait(false);
        return new Dictionary<string, object?>
        {
            ["visible_initial"] = initial,
            ["search_hits"] = hits,
            ["loaded_groups"] = catalog.LoadedGroupIds.ToArray(),
            ["activated"] = catalog.VisibleTools().Where(tool => tool.Name == "add_note").Select(tool => tool.Name).ToArray(),
            ["invoked"] = added,
            ["metadata"] = new Dictionary<string, object?>
            {
                ["title"] = addNote.Title,
                ["group"] = addNote.Group,
                ["tags"] = addNote.Tags.ToArray(),
                ["when_to_use"] = addNote.WhenToUse,
                ["mutating"] = addNote.Mutating,
            },
        };
    }

    private static T AssertSingle<T>(IReadOnlyList<T> values)
    {
        if (values.Count != 1)
        {
            throw new InvalidOperationException($"expected one item, got {values.Count}");
        }
        return values[0];
    }

    private static string FormatValue(object? value) => value switch
    {
        null => "—",
        string text => text,
        System.Collections.IEnumerable items and not string => string.Join(", ", items.Cast<object?>().Select(FormatValue)),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
    };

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
