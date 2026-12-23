using System.Text.Json;
using Microsoft.Extensions.AI;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class LlmTracingTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    [Fact]
    public async Task Llm_Calls_Are_Recorded_In_RunTrace_With_Model_And_Usage()
    {
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi"))
        {
            ModelId = "fake-1",
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5 },
        };
        var fake = new FakeChatClient();
        fake.Enqueue(response);
        var resources = new RuntimeResources();
        resources.Register<IChatClient>(fake.WithTracing());
        var flow = new Flow("llm-trace");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "draft",
            async ctx =>
            {
                var reply = await ctx.Resources.Require<IChatClient>().GetResponseAsync(
                    [new ChatMessage(ChatRole.User, ctx.Value<Prompt>(prompt).Text)],
                    cancellationToken: ctx.CancellationToken);
                return new Answer(reply.Text ?? "");
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });

        var result = await app.RunAsync(new Prompt("hello"));

        Assert.Equal("hi", result.Require<Answer>().Data.Text);
        var trace = result.Trace!;
        var call = Assert.Single(trace.LlmCalls);
        Assert.Equal(1, call.Sequence);
        Assert.Equal("fake-1", call.Model);
        Assert.Equal(10, call.PromptTokens);
        Assert.Equal(5, call.CompletionTokens);
        Assert.True(call.Succeeded);
        Assert.Null(call.Error);
        Assert.True(call.DurationMs >= 0);

        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        var roundtrip = JsonSerializer.Deserialize<RunTrace>(json, JsonDefaults.Options)!;
        Assert.Equal("fake-1", Assert.Single(roundtrip.LlmCalls).Model);
        Assert.Equal(10, roundtrip.LlmCalls[0].PromptTokens);
    }

    [Fact]
    public async Task Failed_Llm_Call_Is_Recorded_With_Error()
    {
        var fake = new FakeChatClient();
        var resources = new RuntimeResources();
        resources.Register<IChatClient>(fake.WithTracing());
        var flow = new Flow("llm-fail");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "draft",
            async ctx =>
            {
                try
                {
                    await ctx.Resources.Require<IChatClient>().GetResponseAsync(
                        [new ChatMessage(ChatRole.User, ctx.Value<Prompt>(prompt).Text)],
                        cancellationToken: ctx.CancellationToken);
                    return new Answer("unexpected");
                }
                catch (InvalidOperationException ex)
                {
                    return new Answer("handled:" + ex.Message);
                }
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });

        var result = await app.RunAsync(new Prompt("hello"));

        Assert.Equal("handled:FakeChatClient has no scripted response left", result.Require<Answer>().Data.Text);
        var call = Assert.Single(result.Trace!.LlmCalls);
        Assert.False(call.Succeeded);
        Assert.Contains("no scripted response left", call.Error);
        Assert.Null(call.PromptTokens);
        Assert.Null(call.CompletionTokens);
    }

    [Fact]
    public async Task Streaming_Llm_Call_Is_Recorded_After_Enumeration()
    {
        var fake = new FakeChatClient("streamed");
        var resources = new RuntimeResources();
        resources.Register<IChatClient>(fake.WithTracing());
        var flow = new Flow("llm-stream");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "draft",
            async ctx =>
            {
                var text = "";
                await foreach (var update in ctx.Resources.Require<IChatClient>().GetStreamingResponseAsync(
                                   [new ChatMessage(ChatRole.User, ctx.Value<Prompt>(prompt).Text)],
                                   cancellationToken: ctx.CancellationToken))
                {
                    text += update.Text;
                }
                return new Answer(text);
            },
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });

        var result = await app.RunAsync(new Prompt("hello"));

        Assert.Equal("streamed", result.Require<Answer>().Data.Text);
        var call = Assert.Single(result.Trace!.LlmCalls);
        Assert.True(call.Succeeded);
        Assert.Null(call.Error);
        Assert.True(call.DurationMs >= 0);
    }

    [Fact]
    public async Task Tracing_ChatClient_Works_Outside_A_Traced_Run()
    {
        var client = new FakeChatClient("ok").WithTracing();

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.Equal("ok", response.Text);
        Assert.Same(client, client.WithTracing());
    }
}
