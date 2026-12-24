using System.Text.Json;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class PricingQuotaAndJudgeTests
{
    private sealed record Seed(string Text);
    private sealed record Trigger(string Text);
    private sealed record Answer(string Text);
    private sealed record Draft(string Text);

    [Fact]
    public void Pricing_QuotaTracker_Enforces_Limits_Windows_And_Shared_Stores()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var store = new InMemoryQuotaStore();
        var tracker = new QuotaTracker(new Quota
        {
            MaxTokens = 100,
            MaxCost = 1.0,
            MaxCalls = 2,
            Window = TimeSpan.FromMinutes(1),
        }, store, () => now);
        Assert.Null(tracker.Exceeded("acme"));
        tracker.Record("acme", tokens: 60, cost: 0.4, calls: 1);
        Assert.Equal(new QuotaUsage { Tokens = 60, Cost = 0.4, Calls = 1 }, tracker.Usage("acme"));
        Assert.Null(tracker.Exceeded("acme"));
        tracker.Record("acme", tokens: 40, cost: 0.1, calls: 1);
        var exceeded = tracker.Exceeded("acme");
        Assert.NotNull(exceeded);
        Assert.Equal("max_tokens", exceeded!.Key == "acme" ? exceeded.Limit : "");
        Assert.Equal("acme", exceeded.Key);
        Assert.Equal(100, exceeded.Usage.Tokens);
        Assert.Throws<QuotaExceededException>(() => tracker.EnsureWithinQuota("acme"));
        Assert.Null(tracker.Exceeded("other"));

        var costTracker = new QuotaTracker(new Quota { MaxCost = 0.5 }, store, () => now);
        costTracker.Record("acme", tokens: 1, cost: 0.6, calls: 1);
        Assert.Equal("max_cost", costTracker.Exceeded("acme")!.Limit);

        var callTracker = new QuotaTracker(new Quota { MaxCalls = 1 }, store, () => now);
        callTracker.Record("acme", calls: 1);
        Assert.Equal("max_calls", callTracker.Exceeded("acme")!.Limit);

        now = now.AddSeconds(61);
        Assert.Null(tracker.Exceeded("acme"));
        Assert.Equal(0, tracker.Usage("acme").Tokens);
        tracker.Record("acme", tokens: 10, calls: 1);
        tracker.Reset("acme");
        Assert.Equal(0, tracker.Usage("acme").Tokens);
        tracker.Reset();
        Assert.Empty(callTracker.Usage("acme").Tokens == 0 ? Array.Empty<int>() : [1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuotaTracker(new Quota { MaxTokens = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new QuotaTracker(new Quota { Window = TimeSpan.Zero }));
        Assert.Equal(0.003, Pricing.CostOf((_, prompt, completion) => (prompt + completion) * 0.001, "m", 1, 2), 10);
        Assert.Throws<InvalidOperationException>(() => Pricing.CostOf((_, _, _) => double.NaN, "m", 1, 1));
    }

    [Fact]
    public async Task ToolLoop_Accounts_Tokens_Cost_Quota_And_Stops_On_Budgets()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "echo", "{}")], model: "fake", usage: new LLMUsage(3, 3)));
        var tool = new LLMTool
        {
            Name = "echo",
            Handler = (_, _, _) => ValueTask.FromResult<object?>("ok"),
        };
        var quota = new QuotaTracker(new Quota { MaxCalls = 10, MaxTokens = 100 });
        var resources = new RuntimeResources();
        resources.Quota = quota;
        resources.Pricer = (_, prompt, completion) => (prompt + completion) * 0.01;
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            [tool],
            new ToolLoopOptions
            {
                Budget = new Budget { MaxTokens = 5 },
                FinalAnswerOnBudget = ToolLoopFinalAnswerMode.LastText,
            },
            resources: resources);
        Assert.Equal(ToolLoopStatus.BudgetExceeded, result.Status);
        Assert.Equal(ToolLoopBudgetSource.Tokens, result.BudgetSource);
        Assert.Equal("budget", result.StopReason);
        Assert.Equal(3, result.PromptTokens);
        Assert.Equal(3, result.CompletionTokens);
        Assert.Equal(6, result.TotalTokens);
        Assert.Equal(0.06, result.Cost, 10);
        Assert.Single(provider.Requests);
        Assert.Equal(1, result.State.ToolCallsExecuted);

        var costProvider = new FakeLLMProvider();
        costProvider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "echo", "{}")], model: "fake", usage: new LLMUsage(1, 1)));
        var costResult = await ToolLoop.RunAsync(
            costProvider,
            [LLMMessage.User("go")],
            [tool],
            new ToolLoopOptions
            {
                Budget = new Budget { MaxCost = 0.01 },
                Pricer = (_, prompt, completion) => (prompt + completion) * 0.01,
                FinalAnswerOnBudget = ToolLoopFinalAnswerMode.LastText,
            });
        Assert.Equal(ToolLoopStatus.BudgetExceeded, costResult.Status);
        Assert.Equal(ToolLoopBudgetSource.Cost, costResult.BudgetSource);
        Assert.Equal(0.02, costResult.Cost, 10);

        var quotaProvider = new FakeLLMProvider();
        quotaProvider.Enqueue(LLMResponse.Text("done", "m", new LLMUsage(4, 2)));
        var scopedTracker = new QuotaTracker(new Quota { MaxTokens = 100, MaxCalls = 5 });
        var scopedResources = new RuntimeResources { Principal = new Principal("tenant-a"), Quota = scopedTracker };
        var quotaResult = await ToolLoop.RunAsync(
            quotaProvider,
            [LLMMessage.User("hi")],
            [],
            new ToolLoopOptions { Pricer = (_, prompt, completion) => (prompt + completion) * 0.5 },
            resources: scopedResources);
        Assert.Equal(ToolLoopStatus.Completed, quotaResult.Status);
        Assert.Equal(6, quotaResult.TotalTokens);
        Assert.Equal(3.0, quotaResult.Cost, 10);
        Assert.Equal(new QuotaUsage { Tokens = 6, Cost = 3.0, Calls = 1 }, scopedTracker.Usage("tenant-a"));
        Assert.Equal(6, scopedResources.UsageTracker?.TotalTokens);
        Assert.Equal(1, scopedResources.UsageTracker?.Calls);
    }

    [Fact]
    public async Task AccountedLLMProvider_Records_Complete_And_Stream_Usage()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("one", "m", new LLMUsage(10, 5)));
        provider.Enqueue(LLMResponse.Text("two", "m", new LLMUsage(2, 3)));
        var tracker = new UsageTracker();
        var quota = new QuotaTracker(new Quota { MaxCalls = 10, MaxTokens = 1000 });
        var resources = new RuntimeResources
        {
            Principal = new Principal("acme"),
            Pricer = (model, prompt, completion) => model == "m" ? (prompt + completion) * 0.1 : 0,
            Quota = quota,
            UsageTracker = tracker,
        };
        var accounted = new AccountedLLMProvider(provider, resources);
        var first = await accounted.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("a")] });
        Assert.Equal("one", first.Message.Content);
        await foreach (var _ in accounted.StreamAsync(new LLMRequest { Model = "m", Messages = [LLMMessage.User("b")] }))
        {
        }
        Assert.Equal(12, accounted.Usage.PromptTokens);
        Assert.Equal(8, accounted.Usage.CompletionTokens);
        Assert.Equal(2, accounted.Usage.Calls);
        Assert.Equal(2.0, accounted.Usage.Cost, 10);
        Assert.Equal(12, tracker.PromptTokens);
        Assert.Equal(2, tracker.Calls);
        Assert.Equal(new QuotaUsage { Tokens = 20, Cost = 2.0, Calls = 2 }, quota.Usage("acme"));
    }

    [Fact]
    public async Task Runtime_Enforces_Quota_And_Token_Cost_Budgets()
    {
        var nodeRuns = 0;
        var flow = new Flow("quota");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx =>
            {
                nodeRuns++;
                return new Answer(ctx.Value<Seed>(seed).Text);
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var quota = new QuotaTracker(new Quota { MaxCalls = 0 });
        var resources = new RuntimeResources { Principal = new Principal("blocked"), Quota = quota };
        var result = await flow.BuildApplication(new RunConfig { Resources = resources }).RunAsync(new Seed("x"));
        Assert.Equal(RunOutcome.QuotaExceeded, result.Outcome);
        Assert.Equal(0, nodeRuns);
        Assert.Null(result.Latest<Answer>());

        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "echo", "{}")], model: "fake", usage: new LLMUsage(3, 3)));
        var tool = new LLMTool { Name = "echo", Handler = (_, _, _) => ValueTask.FromResult<object?>("ok") };
        var budgetFlow = new Flow("token-budget");
        var input = budgetFlow.Input<Seed>();
        var agent = budgetFlow.Node<Trigger>(
            "agent",
            async ctx =>
            {
                var loop = await ToolLoop.RunAsync(
                    provider,
                    [LLMMessage.User("go")],
                    [tool],
                    new ToolLoopOptions { FinalAnswerOnBudget = ToolLoopFinalAnswerMode.LastText },
                    resources: ctx.Resources,
                    cancellationToken: ctx.CancellationToken);
                return new Trigger($"{loop.Status}:{loop.TotalTokens}");
            },
            Inputs.Of(("seed", input)));
        var never = budgetFlow.Node<Answer>(
            "never",
            ctx => new Answer(ctx.Value<Trigger>("trigger").Text),
            Inputs.Of(("trigger", agent.Created)));
        budgetFlow.Output(never);
        var budgetResources = new RuntimeResources
        {
            Pricer = (_, prompt, completion) => (prompt + completion) * 0.01,
        };
        var budgetResult = await budgetFlow.BuildApplication(new RunConfig
        {
            Resources = budgetResources,
            Budget = new Budget { MaxTokens = 5 },
        }).RunAsync(new Seed("go"));
        Assert.Equal(RunOutcome.BudgetTokensExceeded, budgetResult.Outcome);
        Assert.Equal(6, budgetResult.TotalTokens);
        Assert.Equal(6, budgetResult.PromptTokens + budgetResult.CompletionTokens);
        Assert.Equal(0.06, budgetResult.Cost, 10);
        Assert.Null(budgetResult.Latest<Answer>());
        Assert.Equal("BudgetExceeded:6", budgetResult.Require<Trigger>().Data.Text);

        var costProvider = new FakeLLMProvider();
        costProvider.Enqueue(LLMResponse.Text("ok", "fake", new LLMUsage(5, 5)));
        var costFlow = new Flow("cost-budget");
        var costInput = costFlow.Input<Seed>();
        var costAgent = costFlow.Node<Trigger>(
            "agent",
            ctx =>
            {
                var response = new AccountedLLMProvider(costProvider, ctx.Resources)
                    .CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("go")], Model = "fake" })
                    .AsTask().GetAwaiter().GetResult();
                return new Trigger(response.Message.Content ?? "");
            },
            Inputs.Of(("seed", costInput)));
        flow = costFlow;
        var costNext = costFlow.Node<Answer>(
            "next",
            ctx => new Answer(ctx.Value<Trigger>("trigger").Text),
            Inputs.Of(("trigger", costAgent.Created)));
        costFlow.Output(costNext);
        var costResources = new RuntimeResources
        {
            Pricer = (_, prompt, completion) => (prompt + completion) * 0.01,
        };
        var costResult = await costFlow.BuildApplication(new RunConfig
        {
            Resources = costResources,
            Budget = new Budget { MaxCost = 0.05 },
        }).RunAsync(new Seed("go"));
        Assert.Equal(RunOutcome.BudgetCostExceeded, costResult.Outcome);
        Assert.Equal(10, costResult.TotalTokens);
        Assert.Equal(0.1, costResult.Cost, 10);
    }

    [Fact]
    public async Task LLMJudge_Parses_Tolerant_Replies_And_Scores_Online_Metrics()
    {
        Assert.Equal(new JudgeResult(1.0, "matches"), LLMJudge.Parse("""{"score": true, "comment": "matches"}"""));
        Assert.Equal(new JudgeResult(0.0, "bad"), LLMJudge.Parse("""prefix {"score": false, "reason": "bad"} trailing"""));
        Assert.Equal(0.75, LLMJudge.Parse("""{"score": 0.75, "comment": "ok"}""", continuous: true).Score);
        Assert.Equal(2.0, LLMJudge.Parse("""{"score": 1.6}""", continuous: true, choices: [0.0, 1.0, 2.0]).Score);
        Assert.Equal(1.0, LLMJudge.Parse("The answer is TRUE and correct.").Score);
        Assert.Equal(0.0, LLMJudge.Parse("no").Score);
        Assert.Equal(0.5, LLMJudge.Parse("score: 0.5", continuous: true).Score);
        Assert.Equal(0.75, LLMJudge.Parse("0.75", continuous: true).Score);

        var provider = new FakeLLMProvider();
        provider.Enqueue("""{"score": true, "comment": "equivalent"}""");
        var input = new OnlineEvalInput
        {
            TraceId = "run:1",
            Outputs = new Dictionary<string, object?> { ["answer"] = "3580 USD" },
            ReferenceOutputs = new Dictionary<string, object?> { ["answer"] = "3580" },
        };
        var score = await LLMJudge.ScoreAsync(provider, LLMJudge.CorrectnessInstructions, input,
            includeReference: true);
        Assert.Equal(1.0, score.Score);
        Assert.Equal("equivalent", score.Comment);
        var request = Assert.Single(provider.Requests);
        Assert.Contains("REFERENCE OUTPUTS", request.Messages[^1].Content);
        Assert.Contains("3580 USD", request.Messages[^1].Content);
        Assert.Contains("JSON", request.Messages[^1].Content);

        var metricProvider = new FakeLLMProvider();
        metricProvider.Enqueue("""{"score": 0.8, "comment": "relevant"}""");
        var metric = LLMJudge.Relevance(metricProvider, continuous: true);
        Assert.Equal(0.8, await metric.ScoreAsync(input));
        Assert.Throws<InvalidOperationException>(() => metric.Evaluate(input));
        var wrongCalls = new FakeLLMProvider();
        wrongCalls.Enqueue("""{"score": true}""");
        var callback = LLMJudge.Metric(wrongCalls, "rubric", key: "custom", parse: _ => new JudgeResult(0.25, "custom"));
        Assert.Equal(0.25, await callback.ScoreAsync(input));
        Assert.Equal(0.0, LLMJudge.Parse("-5", continuous: true).Score);
        Assert.Equal(1.0, LLMJudge.Parse("5", continuous: true).Score);

        var store = new InMemoryTraceStore();
        store.Save(new Reactifact.RunTrace
        {
            Id = "run:judge",
            Spans =
            [
                new NodeSpan
                {
                    Node = "answer",
                    WriteRefs = [new Reactifact.ArtifactRef("answer:1", "Answer") { OpType = "create", Data = "hello" }],
                },
            ],
        });
        var judgeProvider = new FakeLLMProvider();
        judgeProvider.Enqueue("""{"score": true, "comment": "fine"}""");
        var evaluator = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [LLMJudge.Correctness(judgeProvider)],
            SampleRate = 1.0,
            Annotate = false,
            ReferenceProvider = _ => new Dictionary<string, object?> { ["answer"] = "hello" },
        });
        var report = await evaluator.RunOnceAsync();
        Assert.Equal(1, report.Evaluated);
        Assert.Equal(1.0, report.Overall);
        Assert.Equal("correctness", report.Results[0].Metrics[0].Name);
    }

    [Fact]
    public async Task EvalRunner_Runs_Cases_In_Parallel_And_Loads_Json_And_Jsonl()
    {
        var active = 0;
        var max = 0;
        var flow = new Flow("parallel-eval");
        var input = flow.Input<string>();
        var draft = flow.Node<Draft>(
            "draft",
            async ctx =>
            {
                var current = Interlocked.Increment(ref active);
                int observed;
                do
                {
                    observed = Volatile.Read(ref max);
                    if (current <= observed)
                    {
                        break;
                    }
                }
                while (Interlocked.CompareExchange(ref max, current, observed) != observed);
                try
                {
                    await Task.Delay(60, ctx.CancellationToken);
                    return new Draft(ctx.Value<string>(input).ToUpperInvariant());
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            Inputs.Of(("input", input)));
        flow.Output(draft);
        var dataset = new EvalDataset<string, string>("parallel",
        [
            new EvalCase<string, string>("a", "one", "ONE"),
            new EvalCase<string, string>("b", "two", "TWO"),
            new EvalCase<string, string>("c", "three", "THREE"),
            new EvalCase<string, string>("d", "four", "FOUR"),
        ]);
        var runner = new EvalRunner(new ScenarioLab(flow.BuildApplication()));
        var completed = 0;
        var report = await runner.RunAsync(
            dataset,
            (scenario, text) => scenario.Seed(text),
            result => result.Context.Latest<Draft>()!.Data.Text,
            (actual, expected) => Metrics.Text(actual, expected),
            maxConcurrency: 2,
            onResult: _ => Interlocked.Increment(ref completed));
        Assert.Equal(4, report.Total);
        Assert.Equal(4, report.Passed);
        Assert.Equal(4, completed);
        Assert.Equal(2, max);
        Assert.Equal(["a", "b", "c", "d"], report.Cases.Select(caseResult => caseResult.CaseId).ToArray());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => runner.RunAsync(
            dataset,
            (scenario, text) => scenario.Seed(text),
            result => result.Context.Latest<Draft>()!.Data.Text,
            (actual, expected) => Metrics.Text(actual, expected),
            maxConcurrency: 0));

        var directory = Path.Combine(Path.GetTempPath(), "reactifact-dataset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var jsonPath = Path.Combine(directory, "uppercase.json");
            EvalDatasetJson.Save(dataset, jsonPath);
            var loaded = EvalDatasetJson.Load<string, string>(jsonPath);
            Assert.Equal("parallel", loaded.Name);
            Assert.Equal(4, loaded.Cases.Count);
            Assert.Equal("one", loaded.Cases[0].Input);
            Assert.Equal("ONE", loaded.Cases[0].Expected);

            var pythonShape = Path.Combine(directory, "python.json");
            await File.WriteAllTextAsync(pythonShape, """
                {"name":"py","examples":[
                  {"id":"x","inputs":"hi","reference_outputs":"HI"},
                  {"inputs":"yo","outputs":"YO"}
                ]}
                """);
            var fromPython = EvalDatasetJson.Load<string, string>(pythonShape);
            Assert.Equal("py", fromPython.Name);
            Assert.Equal(["x", "case-2"], fromPython.Cases.Select(item => item.Id).ToArray());

            var jsonl = Path.Combine(directory, "data.jsonl");
            EvalDatasetJson.Save(dataset, jsonl);
            var loadedJsonl = EvalDatasetJson.Load<string, string>(jsonl);
            Assert.Equal("data", loadedJsonl.Name);
            Assert.Equal(4, loadedJsonl.Cases.Count);

            var parsed = EvalDatasetJson.Parse<string, string>("""[{"id":"a","input":"x","expected":"X"}]""");
            Assert.Single(parsed.Cases);
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                Task.FromResult(EvalDatasetJson.Load<string, string>(Path.Combine(directory, "missing.json"))));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Task.FromResult(EvalDatasetJson.Parse<string, string>("""[{"id":"a","input":"x"}]""")));
            Assert.Throws<InvalidDataException>(() =>
                EvalDatasetJson.Parse<string, string>("""{"name":"x"}"""));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
