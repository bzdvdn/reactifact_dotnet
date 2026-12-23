using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.AspNetCore;

namespace Reactifact.Tests;

public class ToolAgentRecipeTests
{
    private sealed record Prompt(string Text);
    private sealed record Final(string Text);

    private static LLMTool RestartTool(List<string> calls) => new()
    {
        Name = "restart",
        Description = "Restart a deployment.",
        ParametersSchema = "{\"type\":\"object\",\"properties\":{\"deployment\":{\"type\":\"string\"}}}",
        Destructive = true,
        RequiresApproval = true,
        Handler = (arguments, _, _) =>
        {
            calls.Add(arguments);
            return ValueTask.FromResult<object?>("restarted");
        },
    };

    private static Flow BuildFlow(FakeLLMProvider provider, IReadOnlyList<LLMTool> tools, bool hitl = true)
    {
        var flow = new Flow("tool-agent");
        var prompt = flow.Input<Prompt>();
        var agent = flow.AddToolAgent(
            "ops",
            prompt,
            tools,
            goal: value => value.Text,
            options: new ToolAgentOptions
            {
                Provider = provider,
                SystemPrompt = "Use tools carefully.",
                Hitl = hitl,
            });
        var final = flow.Node<Final>(
            "finish",
            ctx => new Final(ctx.Value<ToolAgentReply>("reply").Text),
            Inputs.Of(("reply", agent)));
        flow.Output(final);
        return flow;
    }

    [Fact]
    public async Task ToolAgent_Flow_Pauses_With_PendingQuestion_And_Resumes_After_Approval()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "restart", "{\"deployment\":\"api\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("restarted api", "fake", new LLMUsage(7, 4)));
        var calls = new List<string>();
        var tool = RestartTool(calls);
        var app = BuildFlow(provider, [tool]).BuildApplication(new RunConfig { Traces = true });

        var first = await app.RunAsync(new Prompt("restart api"));

        Assert.Equal(RunOutcome.Completed, first.Outcome);
        Assert.Empty(calls);
        var pending = Assert.Single(first.Context.PendingQuestions());
        Assert.Equal(QuestionKind.Approval, pending.Data.Kind);
        Assert.Equal(ArtifactTypes.IdOf<ToolApprovalAnswer>(), pending.Data.AnswerTypeId);
        Assert.Contains("restart", pending.Data.Question);
        Assert.Equal("ops", pending.Data.Notes!["agent"]);
        Assert.Equal("restart", pending.Data.Notes!["tool"]);
        Assert.Equal("c1", pending.Data.Notes!["toolCallId"]);
        var firstCall = Assert.Single(first.Trace!.LlmCalls);
        Assert.Equal("fake", firstCall.Model);
        Assert.Single(provider.Requests);
        Assert.Null(first.Latest<Final>());

        // Pending state survives snapshot roundtrip before the human answers.
        var restored = ContextSerializer.FromJson(ContextSerializer.ToJson(first.Context));
        var restoredPending = Assert.Single(restored.PendingQuestions());
        restored.ResolveQuestion(restoredPending.Id, new ToolApprovalAnswer(true, "ship it"));

        var second = await app.RunAsync(restored);

        Assert.Equal(RunOutcome.Completed, second.Outcome);
        Assert.Equal(["{\"deployment\":\"api\"}"], calls.ToArray());
        Assert.Equal("restarted api", second.Require<Final>().Data.Text);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Equal([LLMRole.User, LLMRole.Assistant, LLMRole.Tool],
            provider.Requests[1].Messages.Select(message => message.Role).ToArray());
        Assert.Equal("restarted", provider.Requests[1].Messages[2].Content);
        var question = second.Context.Require<PendingQuestion>(pending.Id);
        Assert.Equal(QuestionStatus.Answered, question.Data.Status);
        var answer = second.Context.Require<ToolApprovalAnswer>(Assert.Single(second.Context.List<ToolApprovalAnswer>()).Id);
        Assert.True(answer.Data.Approved);
        Assert.Equal("ship it", answer.Data.Comment);
        Assert.Empty(second.Context.PendingQuestions());
        var secondCall = Assert.Single(second.Trace!.LlmCalls);
        Assert.Equal(7, secondCall.PromptTokens);
        Assert.Equal(4, secondCall.CompletionTokens);
    }

    [Fact]
    public async Task ToolAgent_Flow_Denied_Approval_Continues_Loop_Without_Executing_Tool()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "restart", "{\"deployment\":\"api\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("cancelled by human", "fake"));
        var calls = new List<string>();
        var app = BuildFlow(provider, [RestartTool(calls)]).BuildApplication();
        var first = await app.RunAsync(new Prompt("restart api"));
        var pending = Assert.Single(first.Context.PendingQuestions());
        first.Context.ResolveQuestion(pending.Id, new ToolApprovalAnswer(false, "no"));

        var second = await app.RunAsync(first.Context);

        Assert.Empty(calls);
        Assert.Equal("cancelled by human", second.Require<Final>().Data.Text);
        var toolMessage = second.Context.Latest<ToolAgentReply>()!.Data.Messages
            .Single(message => message.Role == LLMRole.Tool);
        Assert.Equal("approval denied", toolMessage.Content);
    }

    [Fact]
    public async Task ToolAgent_Without_Hitl_Denies_Approval_Tools_Without_Question()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "restart", "{\"deployment\":\"api\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("cannot restart without approval", "fake"));
        var calls = new List<string>();
        var app = BuildFlow(provider, [RestartTool(calls)], hitl: false).BuildApplication();

        var result = await app.RunAsync(new Prompt("restart api"));

        Assert.Empty(calls);
        Assert.Empty(result.Context.PendingQuestions());
        Assert.Equal("cannot restart without approval", result.Require<Final>().Data.Text);
        Assert.Equal(2, provider.Requests.Count);
    }

    [Fact]
    public async Task ToolAgent_Chat_Endpoint_Pauses_And_Resumes_With_Approval_Answer()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls(
            [new LLMToolCall("c1", "restart", "{\"deployment\":\"api\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("restarted api", "fake"));
        var calls = new List<string>();
        var app = BuildFlow(provider, [RestartTool(calls)]).BuildApplication();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactChat(app, new ReactifactChatOptions
        {
            Store = new InMemorySessionStore(),
            SeedFactory = message => new Prompt(message),
            ReplyFactory = result => result.Context.Latest<ToolAgentReply>()?.Data.Text ?? "",
            PendingAnswerFactory = (message, typeId) =>
                typeId == ArtifactTypes.IdOf(typeof(ToolApprovalAnswer))
                    ? new ToolApprovalAnswer(message.Contains("yes", StringComparison.OrdinalIgnoreCase), message)
                    : null,
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var first = await client.PostAsync("/chat", Json("{\"sessionId\":\"ops1\",\"message\":\"restart api\"}"));
        using (var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync()))
        {
            Assert.True(firstJson.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("restart", firstJson.RootElement.GetProperty("pendingQuestion").GetString());
            Assert.Equal("", firstJson.RootElement.GetProperty("reply").GetString());
        }
        Assert.Empty(calls);

        var second = await client.PostAsync("/chat", Json("{\"sessionId\":\"ops1\",\"message\":\"yes please\"}"));
        using (var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync()))
        {
            Assert.False(secondJson.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Equal("restarted api", secondJson.RootElement.GetProperty("reply").GetString());
        }
        Assert.Single(calls);
    }

    private static StringContent Json(string json) =>
        new(json, System.Text.Encoding.UTF8, "application/json");
}
