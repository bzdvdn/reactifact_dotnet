using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class OwnToolLoopTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    [Fact]
    public async Task Own_ToolLoop_Executes_Tools_And_Records_Llm_And_Tool_Trace()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("call-1", "get_pods", "{\"ns\":\"prod\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("all good", "fake", new LLMUsage(5, 3)));
        var seenArguments = new List<string>();
        var tool = new LLMTool
        {
            Name = "get_pods",
            Description = "Get pods in a namespace.",
            ParametersSchema = "{\"type\":\"object\",\"properties\":{\"ns\":{\"type\":\"string\"}}}",
            Group = "k8s",
            Handler = (arguments, _, _) =>
            {
                seenArguments.Add(arguments);
                return ValueTask.FromResult<object?>("pods:" + arguments);
            },
        };
        var flow = new Flow("own-tool-loop");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "agent",
            async ctx =>
            {
                var result = await ToolLoop.RunAsync(
                    provider,
                    [LLMMessage.User("check pods")],
                    [tool],
                    new ToolLoopOptions { Model = "fake" },
                    resources: ctx.Resources,
                    cancellationToken: ctx.CancellationToken);
                return new Answer(result.FinalText ?? "");
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Traces = true });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal("all good", result.Require<Answer>().Data.Text);
        Assert.Equal(2, provider.Requests.Count);
        var firstRequest = provider.Requests[0];
        Assert.Equal("fake", firstRequest.Model);
        Assert.Same(tool, Assert.Single(firstRequest.Tools));
        Assert.Equal("check pods", Assert.Single(firstRequest.Messages).Content);
        var secondRequest = provider.Requests[1];
        Assert.Equal([LLMRole.User, LLMRole.Assistant, LLMRole.Tool], secondRequest.Messages.Select(m => m.Role).ToArray());
        var toolMessage = secondRequest.Messages[2];
        Assert.Equal("call-1", toolMessage.ToolCallId);
        Assert.Equal("get_pods", toolMessage.Name);
        Assert.Equal("pods:{\"ns\":\"prod\"}", toolMessage.Content);
        Assert.Equal(["{\"ns\":\"prod\"}"], seenArguments.ToArray());

        var trace = result.Trace!;
        Assert.Equal(2, trace.LlmCalls.Count);
        Assert.Equal("fake", trace.LlmCalls[0].Model);
        Assert.Null(trace.LlmCalls[0].PromptTokens);
        Assert.Equal(5, trace.LlmCalls[1].PromptTokens);
        Assert.Equal(3, trace.LlmCalls[1].CompletionTokens);
        var toolSpan = Assert.Single(trace.ToolCalls);
        Assert.Equal("get_pods", toolSpan.Name);
        Assert.Equal("k8s", toolSpan.Group);
        Assert.True(toolSpan.Succeeded);
    }

    [Fact]
    public async Task Own_ToolLoop_Pauses_For_Approval_And_Resumes_With_Approved_Call()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "restart", "{\"deployment\":\"api\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("restarted ok", "fake"));
        var executions = 0;
        var tool = new LLMTool
        {
            Name = "restart",
            Description = "Restart a deployment.",
            Destructive = true,
            RequiresApproval = true,
            Handler = (_, _, _) =>
            {
                executions++;
                return ValueTask.FromResult<object?>("restarted");
            },
        };
        var gate = new DelegateToolApprovalGate((_, _) => ToolApprovalOutcome.Pending);

        var paused = await ToolLoop.RunAsync(
            provider, [LLMMessage.User("restart api")], [tool], approvalGate: gate);

        Assert.Equal(ToolLoopStatus.WaitingForApproval, paused.Status);
        Assert.Equal("c1", paused.PendingCall!.Id);
        Assert.Equal(0, executions);
        Assert.Single(provider.Requests);

        var resumed = await ToolLoop.ResumeAsync(
            provider, [tool], paused.State, ToolApprovalOutcome.Approved);

        Assert.Equal(ToolLoopStatus.Completed, resumed.Status);
        Assert.Equal("restarted ok", resumed.FinalText);
        Assert.Equal(1, executions);
        Assert.Equal(2, provider.Requests.Count);
        var toolResult = Assert.Single(resumed.State.Messages, message => message.Role == LLMRole.Tool);
        Assert.Equal("c1", toolResult.ToolCallId);
        Assert.Equal("restarted", toolResult.Content);
        Assert.Equal(1, resumed.State.ToolCallsExecuted);
    }

    [Fact]
    public async Task Own_ToolLoop_Emits_Agent_Tool_And_Approval_Progress()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "restart", "{\"deployment\":\"api\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("done", "fake"));
        var tool = new LLMTool
        {
            Name = "restart",
            Destructive = true,
            RequiresApproval = true,
            Handler = (_, _, _) => ValueTask.FromResult<object?>("restarted"),
        };
        var gate = new DelegateToolApprovalGate((_, _) => ToolApprovalOutcome.Pending);
        var pausedProgress = new List<(string Message, ProgressKind Kind)>();
        var paused = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("restart")],
            [tool],
            approvalGate: gate,
            progress: (message, kind, _) => pausedProgress.Add((message, kind)));

        Assert.Equal(ToolLoopStatus.WaitingForApproval, paused.Status);
        Assert.Contains(("Thinking…", ProgressKind.Agent), pausedProgress);
        Assert.Contains(("Waiting for approval: restart", ProgressKind.Status), pausedProgress);

        var resumedProgress = new List<(string Message, ProgressKind Kind)>();
        var resumed = await ToolLoop.ResumeAsync(
            provider,
            [tool],
            paused.State,
            ToolApprovalOutcome.Approved,
            progress: (message, kind, _) => resumedProgress.Add((message, kind)));

        Assert.Equal(ToolLoopStatus.Completed, resumed.Status);
        Assert.Contains(("Resuming tool 'restart'…", ProgressKind.Tool), resumedProgress);
        Assert.Contains(("Running tool 'restart'…", ProgressKind.Tool), resumedProgress);
        Assert.Contains(("Thinking…", ProgressKind.Agent), resumedProgress);
    }

    [Fact]
    public async Task Own_ToolLoop_Denied_Approval_Feeds_Error_To_Model_Without_Execution()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "restart", "{}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("cancelled", "fake"));
        var executions = 0;
        var tool = new LLMTool
        {
            Name = "restart",
            RequiresApproval = true,
            Handler = (_, _, _) =>
            {
                executions++;
                return ValueTask.FromResult<object?>("restarted");
            },
        };
        var gate = new DelegateToolApprovalGate((_, _) => ToolApprovalOutcome.Denied);

        var result = await ToolLoop.RunAsync(
            provider, [LLMMessage.User("restart")], [tool], approvalGate: gate);

        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Equal("cancelled", result.FinalText);
        Assert.Equal(0, executions);
        var toolResult = Assert.Single(result.State.Messages, message => message.Role == LLMRole.Tool);
        Assert.Equal("approval denied", toolResult.Content);
        Assert.Equal(0, result.State.ToolCallsExecuted);
        Assert.Equal(2, provider.Requests.Count);
    }

    [Fact]
    public async Task Own_ToolLoop_Stops_At_Max_Iterations()
    {
        var provider = new FakeLLMProvider();
        for (var index = 0; index < 2; index++)
        {
            provider.Enqueue(LLMResponse.WithToolCalls(
                [new LLMToolCall("c" + index, "echo", "{}")], model: "fake"));
        }
        provider.Enqueue(LLMResponse.Text("final from budget", "fake"));
        var tool = new LLMTool
        {
            Name = "echo",
            Handler = (_, _, _) => ValueTask.FromResult<object?>("ok"),
        };

        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("loop")],
            [tool],
            new ToolLoopOptions { MaxIterations = 2 });

        Assert.Equal(ToolLoopStatus.MaxIterationsExceeded, result.Status);
        Assert.Equal("final from budget", result.FinalText);
        Assert.Equal(2, result.State.Iterations);
        Assert.Equal(2, result.State.ToolCallsExecuted);
        Assert.Equal(3, provider.Requests.Count);
        Assert.Empty(provider.Requests[2].Tools);
    }
}
