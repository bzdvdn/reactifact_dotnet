using System.Text.Json;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class ToolLoopExtensionsTests
{
    private static LLMTool Echo(string name = "echo", bool destructive = false) => new()
    {
        Name = name,
        Description = "Echo arguments.",
        Destructive = destructive,
        RequiresApproval = destructive,
        ParametersSchema = "{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"string\"}}}",
        Handler = (arguments, _, _) => ValueTask.FromResult<object?>("echo:" + arguments),
    };

    [Fact]
    public async Task ToolLoop_Emits_Typed_Events_And_Live_Event_Stream()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "echo", "{\"value\":\"hi\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("done", "fake"));
        var events = new List<ToolLoopEvent>();
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            [Echo()],
            new ToolLoopOptions { OnEvent = events.Add });

        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Contains(events, item => item is RoundStartedEvent { Round: 1 });
        Assert.Contains(events, item => item is ToolCallsReadyEvent { Round: 1 });
        Assert.Contains(events, item => item is ToolCallStartedEvent { Tool: "echo" });
        Assert.Contains(events, item => item is ToolResultReadyEvent { Tool: "echo", Ok: true });
        Assert.Contains(events, item => item is RoundEndedEvent { Round: 1 });
        Assert.IsType<FinalAnswerEvent>(events[^1]);
        Assert.All(events, item => Assert.NotEmpty(item.Kind));
        Assert.All(events, item => Assert.Equal(item.Kind, item.ToDictionary()["kind"]));

        var streamedProvider = new FakeLLMProvider("streamed answer", "ignored");
        var streamed = new List<ToolLoopEvent>();
        await foreach (var item in ToolLoop.RunEventsAsync(
                           streamedProvider,
                           [LLMMessage.User("go")],
                           [],
                           new ToolLoopOptions { Stream = true }))
        {
            streamed.Add(item);
        }
        Assert.Contains(streamed, item => item is TextDeltaEvent { Text: "streamed answer" });
        Assert.IsType<FinalAnswerEvent>(streamed[^1]);
    }

    [Fact]
    public async Task ToolLoop_Event_Stream_Cancels_Producer_When_Consumer_Stops_Early()
    {
        var provider = new FloodingStreamProvider();
        await foreach (var item in ToolLoop.RunEventsAsync(
                           provider,
                           [LLMMessage.User("go")],
                           [],
                           new ToolLoopOptions { Stream = true }))
        {
            if (item is TextDeltaEvent)
            {
                break;
            }
        }

        Assert.True(await provider.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class FloodingStreamProvider : ILLMProvider
    {
        public TaskCompletionSource<bool> Cancelled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LLMResponse.Text("not streaming"));

        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            try
            {
                for (var i = 0; i < 4096; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return new LLMStreamEvent(Text: "chunk");
                    if (i % 32 == 0)
                    {
                        await Task.Delay(1, cancellationToken);
                    }
                }
            }
            finally
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    Cancelled.TrySetResult(true);
                }
            }
        }
    }

    [Fact]
    public async Task ToolLoop_Streams_Reasoning_And_Text_Deltas()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(new LLMResponse
        {
            Message = LLMMessage.Assistant("final"),
            Reasoning = "thinking",
            Model = "m",
        });
        var events = new List<ToolLoopEvent>();
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            [],
            new ToolLoopOptions { Stream = true },
            onEvent: events.Add);

        Assert.Equal("final", result.FinalText);
        Assert.Contains(events, item => item is ReasoningDeltaEvent { Reasoning: "thinking" });
        Assert.Contains(events, item => item is TextDeltaEvent { Text: "final" });
    }

    [Fact]
    public async Task ToolPolicy_Blocks_Destructive_Tool_Before_Execution()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "danger", "{}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("blocked safely", "fake"));
        var executions = 0;
        var tool = new LLMTool
        {
            Name = "danger",
            Destructive = true,
            Handler = (_, _, _) =>
            {
                executions++;
                return ValueTask.FromResult<object?>("done");
            },
        };

        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            [tool],
            new ToolLoopOptions { ToolPolicy = new DefaultToolPolicy() });

        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Equal("blocked safely", result.FinalText);
        Assert.Equal(0, executions);
        var observation = Assert.Single(result.Observations);
        Assert.False(observation.Ok);
        Assert.Contains("APPROVAL_REQUIRED", observation.Error);
        Assert.Contains("TOOL_BLOCKED", Assert.Single(result.State.Messages, message => message.Role == LLMRole.Tool).Content);
        Assert.Equal(0, result.State.ToolCallsExecuted);
    }

    [Fact]
    public async Task ToolLoop_Folds_Observations_And_Truncates_Model_Output()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "one", "{}"), new LLMToolCall("c2", "two", "{}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("done", "fake"));
        var full = new string('x', 100);
        var tools = new[]
        {
            new LLMTool { Name = "one", Handler = (_, _, _) => ValueTask.FromResult<object?>(full) },
            new LLMTool { Name = "two", Handler = (_, _, _) => ValueTask.FromResult<object?>("second") },
        };
        var events = new List<ToolLoopEvent>();
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            tools,
            new ToolLoopOptions
            {
                KeepRecentObservations = 1,
                MaxObservationChars = 10,
                OnEvent = events.Add,
            });

        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Equal(2, result.Observations.Count);
        Assert.Equal(full, result.Observations[0].Output);
        Assert.EndsWith("…", result.Observations[0].ModelOutput);
        var toolMessages = result.State.Messages.Where(message => message.Role == LLMRole.Tool).ToArray();
        Assert.StartsWith("[folded one]", toolMessages[0].Content);
        Assert.Equal("second", toolMessages[1].Content);
        Assert.Contains(events, item => item is ObservationsFoldedEvent { Folded: 1 });
    }

    [Fact]
    public async Task ObservationStore_Compacts_History_And_Read_Tool_Paginates()
    {
        var store = new InMemoryObservationStore();
        var compactor = new ObservationStoreCompactor(store, keepRecent: 0, saveAll: true);
        var observation = new ToolObservation
        {
            Call = new LLMToolCall("c1", "echo", "{}"),
            Output = "abcdef",
            ModelOutput = "abcdef",
        };
        var history = new[]
        {
            LLMMessage.User("go"),
            LLMMessage.ToolResult("c1", "echo", "abcdef"),
        };

        var compacted = await compactor.CompactAsync(history, [observation], 1);

        Assert.True(compactor.SaveAll);
        Assert.Equal(1, store.Count);
        var toolMessage = compacted[1];
        Assert.StartsWith("obs://", toolMessage.Content);
        Assert.Contains("echo", toolMessage.Content);
        var id = toolMessage.Content!["obs://".Length..].Split(' ')[0];
        var readTool = ObservationToolFactory.CreateReadTool(store, maxChars: 3);
        var page = await readTool.Handler(
            $"{{\"observation_id\":\"{id}\",\"offset\":1,\"limit\":3}}",
            new ToolInvocationContext(new RuntimeResources(), "c2"),
            default);
        using var pageDocument = JsonDocument.Parse(Assert.IsType<string>(page));
        Assert.Equal("bcd", pageDocument.RootElement.GetProperty("text").GetString());
        Assert.Equal(4, pageDocument.RootElement.GetProperty("next_offset").GetInt32());
        Assert.Equal(6, pageDocument.RootElement.GetProperty("total_chars").GetInt32());
    }

    [Fact]
    public async Task ToolLoop_Retries_Failed_Tools_And_Redacts_Output()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "flaky", "{}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("recovered", "fake"));
        var attempts = 0;
        var tool = new LLMTool
        {
            Name = "flaky",
            Handler = (_, _, _) =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new InvalidOperationException("transient");
                }
                return ValueTask.FromResult<object?>("secret-ok");
            },
        };
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            [tool],
            new ToolLoopOptions
            {
                RetryToolErrors = true,
                ToolRetryAttempts = 2,
                ToolRetryDelay = TimeSpan.Zero,
                RedactToolOutput = (_, _, text) => text.Replace("secret", "***", StringComparison.Ordinal),
            });

        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Equal("recovered", result.FinalText);
        Assert.Equal(2, attempts);
        Assert.Equal(2, result.State.ToolCallsExecuted);
        var observation = Assert.Single(result.Observations);
        Assert.Equal(2, observation.Attempts);
        Assert.Equal("***-ok", observation.Output);
        Assert.Equal("***-ok", Assert.Single(result.State.Messages, message => message.Role == LLMRole.Tool).Content);
    }

    [Fact]
    public async Task ToolLoop_Mandatory_Tools_Adds_Reminder_And_Fallback_Replaces_Markup()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("answered too early", "fake"));
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "echo", "{}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("<tool_call>{\"name\":\"echo\"}</tool_call>", "fake"));
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            [Echo()],
            new ToolLoopOptions
            {
                MandatoryTools = ["echo"],
                Fallback = (_, _, _) => ValueTask.FromResult<string?>("clean fallback"),
            });

        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Equal("clean fallback", result.FinalText);
        Assert.Equal("fallback", result.StopReason);
        Assert.Equal(3, provider.Requests.Count);
        Assert.Contains(provider.Requests[1].Messages,
            message => message.Role == LLMRole.User && message.Content == "You must call echo before answering.");
        Assert.Single(result.Observations);
    }

    [Fact]
    public async Task Catalog_Deferred_Group_Loads_Tools_Into_The_Next_Loop_Round()
    {
        var loaded = 0;
        var group = new DeferredToolGroup
        {
            GroupId = "files",
            DisplayName = "Files",
            Description = "File tools",
            ToolNames = ["read_file"],
            Loader = _ =>
            {
                loaded++;
                return ValueTask.FromResult<IReadOnlyList<LLMTool>>(
                [
                    new LLMTool
                    {
                        Name = "read_file",
                        Description = "Read a file",
                        Handler = (_, _, _) => ValueTask.FromResult<object?>("file-content"),
                    },
                ]);
            },
        };
        var catalog = new LLMToolCatalog([], [group], searchEnabled: true, invokeEnabled: true);
        Assert.Contains(catalog.VisibleTools(), tool => tool.Name == "load_tools");
        Assert.Contains(catalog.VisibleTools(), tool => tool.Name == "search_tools");
        Assert.Contains(catalog.VisibleTools(), tool => tool.Name == "invoke_tool");
        Assert.DoesNotContain(catalog.VisibleTools(), tool => tool.Name == "read_file");

        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "load_tools", "{\"group_id\":\"files\",\"tool_names\":[\"read_file\"]}")],
            model: "fake"));
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c2", "read_file", "{}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("done", "fake"));
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("read it")],
            [],
            new ToolLoopOptions { Catalog = catalog });

        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Equal("done", result.FinalText);
        Assert.Equal(1, loaded);
        Assert.Contains(catalog.DeferredGroups, item => item.GroupId == "files");
        Assert.Equal(2, result.Observations.Count);
        Assert.Equal("file-content", result.Observations[1].Output);
        Assert.Contains(provider.Requests[1].Tools, tool => tool.Name == "read_file");
        Assert.False(catalog.IsLoaded("files"));
    }

    [Fact]
    public async Task ToolSelector_Chooses_Tools_Per_Round_And_FinalAnswerMode_LastText()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "echo", "{}")], content: "working", model: "fake"));
        var tool = Echo();
        var rounds = new List<int>();
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("go")],
            [tool],
            new ToolLoopOptions
            {
                MaxToolCalls = 0,
                FinalAnswerOnBudget = ToolLoopFinalAnswerMode.LastText,
                ToolSelector = (context, _) =>
                {
                    rounds.Add(context.Round);
                    return ValueTask.FromResult<IReadOnlyList<LLMTool>?>(context.Round == 1 ? [tool] : []);
                },
            });

        Assert.Equal(ToolLoopStatus.MaxToolCallsExceeded, result.Status);
        Assert.Equal("working", result.LastAssistantText);
        Assert.Equal("budget", result.StopReason);
        Assert.Equal(ToolLoopBudgetSource.ToolCalls, result.BudgetSource);
        Assert.Equal([1], rounds);
        Assert.Contains(provider.Requests[0].Tools, item => item.Name == "echo");
    }
}
