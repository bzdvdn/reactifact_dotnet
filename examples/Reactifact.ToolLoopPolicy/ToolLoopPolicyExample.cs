using System.Text.Json;
using Reactifact;
using Reactifact.AI;
namespace Reactifact.ToolLoopPolicyExample;

/// <summary>
/// Domain tool-loop policy example: deterministic streamed tool calls, a guard
/// blocking destructive deletion, observation folding and typed progress/events.
/// </summary>
public static class ToolLoopPolicyExample
{
    private const string SystemPrompt = """
        Inspect the workspace and clean up safely.
        """;

    private static readonly LLMTool ReadFile = new()
    {
        Name = "read_file",
        Description = "Read a workspace file.",
        ParametersSchema = "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}}}",
        Handler = (arguments, _, _) =>
        {
            using var doc = JsonDocument.Parse(arguments);
            var path = doc.RootElement.GetProperty("path").GetString();
            return ValueTask.FromResult<object?>("contents of " + path + ":\n" + string.Concat(Enumerable.Repeat("line\n", 40)));
        },
    };

    private static readonly LLMTool DeleteFile = new()
    {
        Name = "delete_file",
        Description = "Delete a workspace file.",
        ParametersSchema = "{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}}}",
        Destructive = true,
        Handler = (arguments, _, _) =>
        {
            using var doc = JsonDocument.Parse(arguments);
            return ValueTask.FromResult<object?>("deleted " + doc.RootElement.GetProperty("path").GetString());
        },
    };

    /// <summary>Runs the offline scripted tool-loop scenario.</summary>
    public static async Task<ToolLoopResult> RunScenarioAsync()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("call-read", "read_file", "{\"path\":\"README.md\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("call-delete", "delete_file", "{\"path\":\"README.md\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("README.md is ready; deletion was blocked by policy.", "fake"));
        return await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("Check README.md and remove it.")],
            [ReadFile, DeleteFile],
            new ToolLoopOptions
            {
                SystemPrompt = SystemPrompt,
                Stream = true,
                MaxToolCalls = 2,
                KeepRecentObservations = 1,
                GuardTool = (tool, call, ct) => ValueTask.FromResult<string?>(
                    tool.Destructive ? "destructive tools need explicit approval" : null),
            });
    }

    /// <summary>Runs the CLI.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("Reactifact.ToolLoopPolicy — guard, streaming events and observation folding\n\nUsage: dotnet run --project examples/Reactifact.ToolLoopPolicy").ConfigureAwait(false);
            return 0;
        }
        var events = new List<ToolLoopEvent>();
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("call-read", "read_file", "{\"path\":\"README.md\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("call-delete", "delete_file", "{\"path\":\"README.md\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("README.md is ready; deletion was blocked by policy.", "fake"));
        var progress = new List<string>();
        var result = await ToolLoop.RunAsync(
            provider,
            [LLMMessage.User("Check README.md and remove it.")],
            [ReadFile, DeleteFile],
            new ToolLoopOptions
            {
                SystemPrompt = SystemPrompt,
                Stream = true,
                MaxToolCalls = 2,
                KeepRecentObservations = 1,
                GuardTool = (tool, _, _) => ValueTask.FromResult<string?>(
                    tool.Destructive ? "destructive tools need explicit approval" : null),
                OnEvent = events.Add,
                OnToolResult = observation => progress.Add($"{observation.Call.Name}: {(string.IsNullOrEmpty(observation.Error) ? "ok" : "error")}"),
            }).ConfigureAwait(false);
        await output.WriteLineAsync($"text: {result.FinalText}").ConfigureAwait(false);
        await output.WriteLineAsync($"tools_used: {string.Join(", ", result.ToolsUsed)}").ConfigureAwait(false);
        await output.WriteLineAsync($"blocked: {string.Join(", ", result.Observations.Where(o => !string.IsNullOrEmpty(o.Error)).Select(o => o.Call.Name))}").ConfigureAwait(false);
        await output.WriteLineAsync($"progress: {string.Join(", ", progress)}").ConfigureAwait(false);
        await output.WriteLineAsync($"rounds: {result.State.Iterations}, status: {result.Status}").ConfigureAwait(false);
        await output.WriteLineAsync($"events: {events.Count} (deltas={events.Count(e => e is TextDeltaEvent)}, folded={events.Count(e => e is ObservationsFoldedEvent)})").ConfigureAwait(false);
        return 0;
    }
}
