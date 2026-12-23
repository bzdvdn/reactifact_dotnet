using System.Text.Json;
using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class ToolTracingTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    private sealed class Tools
    {
        [Tool(Name = "kubectl_get", Description = "Get pods in a namespace.", Group = "k8s")]
        public string Get([System.ComponentModel.Description("Namespace.")] string ns) => "pods:" + ns;

        [Tool(
            Name = "kubectl_restart",
            Description = "Restart a deployment.",
            Group = "k8s-mutating",
            Destructive = true,
            RequiresApproval = true)]
        public string Restart([System.ComponentModel.Description("Deployment.")] string deployment) =>
            throw new InvalidOperationException("k8s down");
    }

    [Fact]
    public async Task Tool_Calls_Are_Recorded_In_RunTrace_With_Metadata_And_Errors()
    {
        var flow = new Flow("tool-trace");
        var seed = flow.Input<Seed>();
        var node = flow.Node<Answer>(
            "call",
            async ctx =>
            {
                var catalog = ctx.Resources.Require<ToolCatalog>();
                var ok = await catalog.InvokeAsync(
                    "kubectl_get",
                    new Dictionary<string, object?> { ["ns"] = "prod" });
                try
                {
                    await catalog.InvokeAsync(
                        "kubectl_restart",
                        new Dictionary<string, object?> { ["deployment"] = "api" });
                }
                catch (InvalidOperationException ex)
                {
                    return new Answer($"{ok}|handled:{ex.Message}");
                }
                return new Answer("unexpected");
            },
            Inputs.Of(("seed", seed)));
        flow.Output(node);
        var resources = new RuntimeResources();
        resources.Register(ToolCatalog.FromObject(new Tools()));
        var app = flow.BuildApplication(new RunConfig { Resources = resources, Traces = true });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal("pods:prod|handled:k8s down", result.Require<Answer>().Data.Text);
        var trace = result.Trace!;
        Assert.Equal(2, trace.ToolCalls.Count);
        var first = trace.ToolCalls[0];
        Assert.Equal(1, first.Sequence);
        Assert.Equal("kubectl_get", first.Name);
        Assert.Equal("k8s", first.Group);
        Assert.False(first.Destructive);
        Assert.False(first.RequiresApproval);
        Assert.True(first.Succeeded);
        Assert.Null(first.Error);
        Assert.True(first.DurationMs >= 0);
        var second = trace.ToolCalls[1];
        Assert.Equal(2, second.Sequence);
        Assert.Equal("kubectl_restart", second.Name);
        Assert.Equal("k8s-mutating", second.Group);
        Assert.True(second.Destructive);
        Assert.True(second.RequiresApproval);
        Assert.False(second.Succeeded);
        Assert.Equal("k8s down", second.Error);

        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        var roundtrip = JsonSerializer.Deserialize<RunTrace>(json, JsonDefaults.Options)!;
        Assert.Equal(2, roundtrip.ToolCalls.Count);
        Assert.Equal("kubectl_restart", roundtrip.ToolCalls[1].Name);
        Assert.Equal("k8s down", roundtrip.ToolCalls[1].Error);
    }

    [Fact]
    public async Task Tool_Calls_Outside_A_Traced_Run_Do_Not_Fail()
    {
        var catalog = ToolCatalog.FromObject(new Tools());

        var result = await catalog.InvokeAsync(
            "kubectl_get",
            new Dictionary<string, object?> { ["ns"] = "x" });

        Assert.Equal("pods:x", result?.ToString());
    }
}
