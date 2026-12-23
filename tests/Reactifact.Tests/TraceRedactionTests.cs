using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class TraceRedactionTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    [Fact]
    public async Task Trace_Redactor_Scrubs_Artifacts_And_Llm_Spans_But_Not_Context()
    {
        var provider = new FakeLLMProvider("contact user@example.com");
        var resources = new RuntimeResources { Redactor = new RegexRedactor() };
        resources.Register<ILLMProvider>(provider.WithTracing());
        var flow = new Flow("redacted-trace");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            async ctx =>
            {
                var response = await ctx.Resources.Require<ILLMProvider>()
                    .CompleteAsync(new LLMRequest { Messages = [LLMMessage.User(ctx.Value<Seed>(seed).Text)] });
                return new Answer(response.Message.Content ?? "");
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });

        var result = await app.RunAsync(new Seed("mail user@example.com"));

        Assert.Equal("contact user@example.com", result.Require<Answer>().Data.Text);
        var trace = result.Trace!;
        Assert.Equal("contact [REDACTED:email]", trace.LlmCalls[0].Response);
        Assert.DoesNotContain("user@example.com", trace.LlmCalls[0].Messages[0].Content);
        var write = Assert.Single(trace.Spans[0].WriteRefs);
        Assert.Contains("[REDACTED:email]", write.Data);
        Assert.DoesNotContain("user@example.com", write.Data);
        Assert.Contains("user@example.com", result.Context.Require<Answer>(Assert.Single(result.Context.List<Answer>()).Id).Data.Text);
        Assert.True(new NoopRedactor().Redact("x") == "x");
    }
}
