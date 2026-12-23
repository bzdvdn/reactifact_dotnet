using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class RecipeTests
{
    private sealed record Seed(string Text, int Count = 0);
    private sealed record Answer(string Text);

    [Fact]
    public void PromptTemplate_Renders_Dictionary_Object_Formats_And_Escapes()
    {
        var rendered = PromptTemplate.Parse("Hello {Text} ({Count}) {Text}").Render(new Seed("world", 2));
        Assert.Equal("Hello world (2) world", rendered);
        Assert.Equal("{literal}", PromptTemplate.Parse("{{literal}}").Render(new Dictionary<string, object?>()));
        Assert.Throws<KeyNotFoundException>(() =>
            PromptTemplate.Parse("Hi {missing}").Render(new Dictionary<string, object?>()));
        Assert.Throws<FormatException>(() => PromptTemplate.Parse("unclosed {x").Render(
            new Dictionary<string, object?> { ["x"] = 1 }));
        Assert.Throws<FormatException>(() => PromptTemplate.Parse("bad }").Render(
            new Dictionary<string, object?>()));
        // Object rendering tolerates case-insensitive property lookup.
        Assert.Equal("world/7", PromptTemplate.Parse("{text}/{count}").Render(new Seed("world", 7)));
        Assert.Equal("Hello world", PromptTemplate.Parse("Hello {name}").Render(
            new Dictionary<string, object?> { ["name"] = "world" }));
        Assert.Equal("Hello 02", PromptTemplate.Parse("Hello {Count:00}").Render(new Seed("x", 2)));
    }

    [Fact]
    public async Task StructuredLLM_Parses_Fenced_Json_And_Retries_Invalid_Output()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("not json"));
        provider.Enqueue(LLMResponse.Text("```json\n{\"Text\":\"ok\"}\n```", "fake"));

        var value = await StructuredLLM.CompleteAsync<Answer>(
            provider,
            new LLMRequest
            {
                SystemPrompt = "be precise",
                Messages = [LLMMessage.User("answer")],
            },
            instructions: "Return Answer JSON",
            maxAttempts: 2);

        Assert.Equal("ok", value.Text);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains("Return Answer JSON", provider.Requests[0].SystemPrompt);
        Assert.Contains("Expected JSON schema", provider.Requests[0].SystemPrompt);

        var bad = new FakeLLMProvider();
        bad.Enqueue(LLMResponse.Text("still not json"));
        var error = await Assert.ThrowsAsync<LLMStructuredOutputException>(() =>
            StructuredLLM.CompleteAsync<Answer>(bad, new LLMRequest(), maxAttempts: 1).AsTask());
        Assert.Equal("still not json", error.RawText);
    }

    [Fact]
    public async Task LLMStepRecipe_Runs_Provider_From_Resources_And_Records_Trace()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("{\"Text\":\"from-model\"}", "fake"));
        var flow = new Flow("llm-step");
        var seed = flow.Input<Seed>();
        var step = flow.AddLLMStep<Seed, Answer>(
            "answer",
            seed,
            prompt: value => $"Question: {value.Text}",
            options: new LLMStepOptions
            {
                Model = "fake-model",
                SystemPrompt = "You answer JSON.",
                Instructions = "Return Answer.",
                MaxAttempts = 2,
                Priority = 3,
            });
        flow.Output(step);
        var resources = new RuntimeResources();
        resources.Register<ILLMProvider>(provider);
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });
        var progress = new List<ProgressEvent>();
        var sink = new InlineProgress(progress.Add);

        var result = await app.RunAsync(new Seed("hi"), budget: null, progress: sink);

        Assert.Equal("from-model", result.Require<Answer>().Data.Text);
        var request = Assert.Single(provider.Requests);
        Assert.Equal("fake-model", request.Model);
        Assert.Equal("Question: hi", Assert.Single(request.Messages).Content);
        Assert.Contains("Expected JSON schema", request.SystemPrompt);
        Assert.Equal("fake", Assert.Single(result.Trace!.LlmCalls).Model);
        Assert.Contains(progress, item => item.Kind == ProgressKind.Agent &&
                                          item.Message == "Calling LLM for answer…");
    }

    [Fact]
    public void ApprovalInterpreter_Classifies_Yes_No_And_Clarification_With_Policy_Hash()
    {
        var approved = ApprovalInterpreter.Interpret("yes, approve it", "refund over $100");
        Assert.True(approved.Approved);
        Assert.False(approved.NeedsClarification);
        Assert.NotEmpty(approved.PolicyHash);
        Assert.Equal(approved.PolicyHash, ApprovalInterpreter.Interpret("да", "refund over $100").PolicyHash);
        Assert.NotEqual(approved.PolicyHash, ApprovalInterpreter.Interpret("yes", "other policy").PolicyHash);

        var denied = ApprovalInterpreter.Interpret("no, decline it", "refund over $100");
        Assert.False(denied.Approved);
        var clarification = ApprovalInterpreter.Interpret("maybe later, not sure yet", "refund over $100");
        Assert.Null(clarification.Approved);
        Assert.True(clarification.NeedsClarification);
        Assert.Contains("Clarify", clarification.Reason);
    }

    private sealed class InlineProgress(Action<ProgressEvent> report) : IProgress<ProgressEvent>
    {
        public void Report(ProgressEvent value) => report(value);
    }
}
