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
