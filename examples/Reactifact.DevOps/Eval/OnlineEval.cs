using System.Collections;
using System.Text.Json;
using Reactifact;

namespace Reactifact.DevOps;

/// <summary>Online-evaluation helpers and demo for the DevOps assistant.</summary>
public static class DevOpsOnlineEval
{
    private static readonly string[] ProblemTypes = ["K8sProblem", "GitlabProblem", "AnsibleProblem", "ChatReply"];

    /// <summary>Score 1.0 when the run produced a specialist problem or a help reply.</summary>
    public static OnlineEvalMetric Routed()
    {
        return new OnlineEvalMetric("routed", input =>
            WrittenTypes(input).Overlaps(ProblemTypes) ? 1.0 : 0.0);
    }

    /// <summary>Score 1.0 only when one of the supplied artifact types was written.</summary>
    public static OnlineEvalMetric RoutedTo(params string[] dataTypes)
    {
        ArgumentNullException.ThrowIfNull(dataTypes);
        var expected = new HashSet<string>(dataTypes, StringComparer.Ordinal);
        return new OnlineEvalMetric("routed_to[" + string.Join(",", dataTypes) + "]", input =>
            WrittenTypes(input).Overlaps(expected) ? 1.0 : 0.0);
    }

    /// <summary>Default ops online-eval configuration: route + no-errors, tagging passes and failures.</summary>
    public static OnlineEvalConfig Config(
        IReadOnlyList<OnlineEvalMetric>? evaluators = null,
        double sampleRate = 1.0,
        string tag = "eval",
        string failureTag = "eval:failed") => new()
        {
            Evaluators = evaluators ?? [Routed(), OnlineMetrics.NoErrors()],
            SampleRate = sampleRate,
            Tag = tag,
            FailureTag = failureTag,
            Annotate = true,
        };

    /// <summary>Builds an online evaluator over a trace store (mounted by the web host).</summary>
    public static OnlineEvaluator BuildEvaluator(
        ITraceStore store,
        IReadOnlyList<OnlineEvalMetric>? evaluators = null,
        double sampleRate = 1.0) =>
        new(store, Config(evaluators, sampleRate));

    /// <summary>Runs the no-LLM online-eval demo.</summary>
    public static async Task RunAsync(TextWriter? output = null)
    {
        output ??= Console.Out;
        await output.WriteLineAsync("devops online-eval — sampling the runs that were actually served\n").ConfigureAwait(false);
        var store = new InMemoryTraceStore();
        var resources = DevOpsResources.Build(user: "admin1", memoryBackend: new InMemoryKeyValueStore());
        var app = DevOpsFlow.BuildApplication(resources, store, flow: DevOpsFlow.BuildRouteFlow());
        foreach (var text in new[] { "pods are crashlooping", "gitlab pipeline failed", "run the ansible playbook" })
        {
            await app.RunAsync(new UserMsg(text)).ConfigureAwait(false);
        }
        var evaluator = BuildEvaluator(store);
        var report = await evaluator.RunOnceAsync().ConfigureAwait(false);
        await output.WriteLineAsync(report.Render()).ConfigureAwait(false);
        await output.WriteLineAsync($"\nruns tagged 'eval': {store.ListTags().FirstOrDefault(tag => tag.Name == "eval")?.Count ?? 0}")
            .ConfigureAwait(false);
        await output.WriteLineAsync("\nA stricter route check flags the two non-k8s runs:\n").ConfigureAwait(false);
        var strict = new OnlineEvaluator(store, Config([RoutedTo("K8sProblem")]));
        var strictReport = await strict.RunOnceAsync().ConfigureAwait(false);
        await output.WriteLineAsync(strictReport.Render()).ConfigureAwait(false);
        await output.WriteLineAsync($"\nruns tagged 'eval:failed': {store.ListTags().FirstOrDefault(tag => tag.Name == "eval:failed")?.Count ?? 0}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
            "\nMount it on the app (the web host does this): POST /api/evals/run -> scores the latest traces")
            .ConfigureAwait(false);
    }

    private static HashSet<string> WrittenTypes(OnlineEvalInput input)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!input.Outputs.TryGetValue("artifacts", out var raw))
        {
            return result;
        }
        switch (raw)
        {
            case IReadOnlyDictionary<string, List<string>> typed:
                foreach (var key in typed.Keys)
                {
                    result.Add(key);
                }
                break;
            case IDictionary<string, object?> objects:
                foreach (var key in objects.Keys)
                {
                    result.Add(key);
                }
                break;
            case JsonElement { ValueKind: JsonValueKind.Object } element:
                foreach (var property in element.EnumerateObject())
                {
                    result.Add(property.Name);
                }
                break;
            case IEnumerable enumerable and not string:
                foreach (var item in enumerable)
                {
                    if (item is KeyValuePair<string, List<string>> pair)
                    {
                        result.Add(pair.Key);
                    }
                    else if (item is KeyValuePair<string, object?> objectPair)
                    {
                        result.Add(objectPair.Key);
                    }
                    else if (item is KeyValuePair<string, string[]> arrayPair)
                    {
                        result.Add(arrayPair.Key);
                    }
                }
                break;
            default:
                break;
        }
        return result;
    }
}
