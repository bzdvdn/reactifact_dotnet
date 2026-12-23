using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class ToolAgentClarifyTests
{
    public sealed record Prompt(string Text);

    public sealed record Answer(string Text);

    [Fact]
    public async Task ToolAgent_Pauses_On_Clarify_And_Resumes_With_Answer()
    {
        ArtifactTypes.Register<ToolClarifyAnswer>();
        var provider = new FakeLLMProvider();
        provider.Enqueue("{\"type\":\"ask\",\"text\":\"Which namespace should I inspect?\"}");
        provider.Enqueue("Pods in production are crashlooping.");
        var flow = new Flow("clarify");
        var input = flow.Input<Prompt>();
        var agent = flow.AddToolAgent(
            "k8s",
            input,
            [],
            goal: prompt => prompt.Text,
            options: new ToolAgentOptions
            {
                Provider = provider,
                Hitl = true,
                MaxAsks = 1,
                SystemPrompt = "Ask for missing parameters.",
            });
        flow.Output(agent);
        var app = flow.BuildApplication(new RunConfig { Resources = new RuntimeResources() });
        var first = await app.RunAsync(new Prompt("why is the pod down?"));
        var pending = Assert.IsType<PendingQuestion>(
            first.Context.LatestPendingQuestion()?.Data);
        Assert.Equal("Which namespace should I inspect?", pending.Question);
        Assert.Equal(QuestionKind.Clarify.Value, pending.Kind.Value);
        Assert.Contains("toolLoopState", pending.Notes!.Keys);
        Assert.Null(first.Context.Latest<ToolAgentReply>());

        first.Context.ResolveQuestion(
            first.Context.LatestPendingQuestion()!.Id,
            new ToolClarifyAnswer("production"));
        var second = await app.RunAsync(first.Context);
        Assert.Null(second.Context.LatestPendingQuestion());
        var reply = second.Context.Latest<ToolAgentReply>()!.Data;
        Assert.Equal(ToolLoopStatus.Completed, reply.Status);
        Assert.Equal("Pods in production are crashlooping.", reply.Text);
        Assert.Contains(provider.Requests, request =>
            request.Messages.Any(message => message.Role == LLMRole.User && message.Content == "production"));
    }

    [Fact]
    public async Task ToolLoop_Ask_Is_Disabled_Without_AllowClarify()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue("{\"type\":\"ask\",\"text\":\"Which namespace?\"}");
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("why is the pod down?")],
            [],
            new ToolLoopOptions());
        Assert.Equal(ToolLoopStatus.Completed, result.Status);
        Assert.Equal("{\"type\":\"ask\",\"text\":\"Which namespace?\"}", result.FinalText);
    }
}
