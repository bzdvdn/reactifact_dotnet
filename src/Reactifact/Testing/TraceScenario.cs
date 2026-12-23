using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>
/// Serializable regression scenario extracted from a <see cref="RunTrace"/>:
/// inferred seeds, outcome, tool calls and agents that can be verified later
/// through a <see cref="ScenarioLab"/>.
/// </summary>
public sealed record TraceScenario
{
    /// <summary>Scenario schema version.</summary>
    [JsonPropertyName("version")]
    public int Version { get; init; } = 1;

    /// <summary>Source trace id.</summary>
    [JsonPropertyName("trace_id")]
    public string TraceId { get; init; } = "";

    /// <summary>Expected run outcome (snake_case, for example <c>completed</c>).</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; init; } = "";

    /// <summary>Seed artifacts required to replay the trace.</summary>
    [JsonPropertyName("seeds")]
    public IReadOnlyList<TraceScenarioSeed> Seeds { get; init; } = [];

    /// <summary>Tool names observed during the run, in call order.</summary>
    [JsonPropertyName("tools")]
    public IReadOnlyList<string> Tools { get; init; } = [];

    /// <summary>Agent/node names observed during the run, sorted.</summary>
    [JsonPropertyName("agents")]
    public IReadOnlyList<string> Agents { get; init; } = [];

    /// <summary>Optional request metadata stored with the scenario.</summary>
    [JsonPropertyName("request")]
    public IReadOnlyDictionary<string, object?> Request { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Optional lab bound by <see cref="ScenarioLab.FromTrace"/>; excluded from JSON.</summary>
    [JsonIgnore]
    public ScenarioLab? Lab { get; init; }

    /// <summary>Builds a scenario from a trace, inferring external seed reads unless <paramref name="seed"/> is supplied.</summary>
    /// <param name="trace">Source trace.</param>
    /// <param name="seed">Optional explicit seed object, artifact, or sequence of seeds.</param>
    public static TraceScenario FromTrace(RunTrace trace, object? seed = null)
    {
        ArgumentNullException.ThrowIfNull(trace);
        var seeds = seed is not null ? SeedRecords(seed) : InferSeeds(trace);
        return new TraceScenario
        {
            TraceId = trace.Id,
            Outcome = OutcomeString(trace.Outcome),
            Seeds = seeds,
            Tools = trace.ToolCalls.Select(call => call.Name).ToArray(),
            Agents = trace.Spans.Select(span => span.Node).Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray(),
        };
    }

    /// <summary>Serializes the scenario to indented JSON.</summary>
    public string ToJson()
    {
        var options = new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true };
        return JsonSerializer.Serialize(this, options).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    /// <summary>Writes the scenario JSON to a file.</summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllText(path, ToJson());
    }

    /// <summary>Loads a scenario from a JSON file.</summary>
    public static TraceScenario Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FromJson(File.ReadAllText(path));
    }

    /// <summary>Deserializes a scenario from JSON.</summary>
    public static TraceScenario FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        try
        {
            return JsonSerializer.Deserialize<TraceScenario>(json, JsonDefaults.Options)
                   ?? throw new ScenarioException("TraceScenario JSON is null");
        }
        catch (JsonException ex)
        {
            throw new ScenarioException($"invalid TraceScenario JSON: {ex.Message}");
        }
    }

    /// <summary>Runs the scenario and asserts that outcome, agents and tools match the trace.</summary>
    public async Task<ScenarioResult> VerifyAsync(
        ScenarioLab? lab = null,
        int maxIterations = 100,
        CancellationToken cancellationToken = default)
    {
        var target = lab ?? Lab ?? throw new ScenarioException(
            "TraceScenario.VerifyAsync() needs a ScenarioLab (pass lab= or build it with ScenarioLab.FromTrace(...))");
        if (maxIterations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxIterations), "maxIterations must be positive");
        }
        var seeds = ResolveSeeds(target.Application);
        var scenario = target.Scenario($"trace:{TraceId}")
            .WithBudget(new Budget { MaxIterations = maxIterations });
        foreach (var (value, id) in seeds)
        {
            scenario.Seed(value, string.IsNullOrEmpty(id) ? null : id);
        }
        var result = await scenario.RunAsync(cancellationToken).ConfigureAwait(false);
        var trace = result.Trace;
        if (trace is null)
        {
            throw new ScenarioAssertionException($"trace:{TraceId}",
                ["TraceScenario.verify: the run produced no trace (is tracing enabled?)"], result);
        }
        var failures = new List<string>();
        var actualOutcome = OutcomeString(trace.Outcome);
        if (!string.IsNullOrEmpty(Outcome) && !string.Equals(Outcome, actualOutcome, StringComparison.Ordinal))
        {
            failures.Add($"TraceScenario outcome drifted: expected '{Outcome}', got '{actualOutcome}'");
        }
        var expectedTools = Tools.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var actualTools = trace.ToolCalls.Select(call => call.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        if (!expectedTools.SequenceEqual(actualTools, StringComparer.Ordinal))
        {
            failures.Add($"TraceScenario tools drifted: expected [{string.Join(", ", expectedTools)}], " +
                         $"got [{string.Join(", ", actualTools)}]");
        }
        var expectedAgents = Agents.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var actualAgents = trace.Spans.Select(span => span.Node).Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal).ToArray();
        if (!expectedAgents.SequenceEqual(actualAgents, StringComparer.Ordinal))
        {
            failures.Add($"TraceScenario agents drifted: expected [{string.Join(", ", expectedAgents)}], " +
                         $"got [{string.Join(", ", actualAgents)}]");
        }
        if (failures.Count > 0)
        {
            throw new ScenarioAssertionException($"trace:{TraceId}", failures, result);
        }
        return result;
    }

    private IReadOnlyList<(object Value, string Id)> ResolveSeeds(Application application)
    {
        if (Seeds.Count == 0)
        {
            throw new ScenarioException(
                "TraceScenario has no seeds; pass seed= explicitly when exporting the scenario");
        }
        var types = application.Pipeline.InputTypes;
        var resolved = new List<(object Value, string Id)>();
        for (var index = 0; index < Seeds.Count; index++)
        {
            var seed = Seeds[index];
            var type = types.FirstOrDefault(candidate =>
                string.Equals(ArtifactTypes.IdOf(candidate), seed.DataType, StringComparison.Ordinal) ||
                string.Equals(ShortType(ArtifactTypes.IdOf(candidate)), ShortType(seed.DataType), StringComparison.Ordinal));
            if (type is null)
            {
                throw new ScenarioException(
                    $"TraceScenario seed #{index} has type '{seed.DataType}', which is not in the application's input types; " +
                    "pass a seed explicitly to scenario_from_trace(...)");
            }
            object? value;
            try
            {
                value = seed.Data.Deserialize(type, JsonDefaults.Options);
            }
            catch (JsonException ex)
            {
                throw new ScenarioException($"TraceScenario seed #{index} ({seed.DataType}) is invalid: {ex.Message}");
            }
            if (value is null)
            {
                throw new ScenarioException($"TraceScenario seed #{index} ({seed.DataType}) has null data");
            }
            resolved.Add((value, seed.ArtifactId));
        }
        return resolved;
    }

    private static IReadOnlyList<TraceScenarioSeed> SeedRecords(object seed)
    {
        IEnumerable<object> values = seed is string or not IEnumerable
            ? [seed]
            : ((IEnumerable)seed).Cast<object>().ToArray();
        var records = new List<TraceScenarioSeed>();
        var index = 0;
        foreach (var item in values)
        {
            object data;
            var artifactId = "";
            if (item is IArtifact artifact)
            {
                data = artifact.Data;
                artifactId = artifact.Id;
            }
            else
            {
                data = item;
            }
            var type = data.GetType();
            var element = JsonSerializer.SerializeToElement(data, type, JsonDefaults.Options);
            records.Add(new TraceScenarioSeed(ArtifactTypes.IdOf(type), artifactId, element));
            index++;
        }
        if (records.Count == 0)
        {
            throw new ScenarioException("TraceScenario: seed sequence is empty");
        }
        return records;
    }

    private static IReadOnlyList<TraceScenarioSeed> InferSeeds(RunTrace trace)
    {
        var written = trace.Spans.SelectMany(span => span.WriteRefs.Select(write => write.Id)
                .Concat(span.Writes))
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var seeds = new List<TraceScenarioSeed>();
        foreach (var span in trace.Spans)
        {
            foreach (var reference in span.Reads)
            {
                if (string.IsNullOrEmpty(reference.Id) ||
                    written.Contains(reference.Id) ||
                    !seen.Add(reference.Id) ||
                    string.IsNullOrEmpty(reference.Data))
                {
                    continue;
                }
                if (reference.Data.EndsWith('…'))
                {
                    throw new ScenarioException(
                        $"TraceScenario: seed artifact '{reference.Id}' ({reference.Type}) was truncated in the trace; " +
                        "pass seed= explicitly to scenario_from_trace(...)");
                }
                try
                {
                    using var document = JsonDocument.Parse(reference.Data);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    seeds.Add(new TraceScenarioSeed(reference.Type, reference.Id, document.RootElement.Clone()));
                }
                catch (JsonException)
                {
                    continue;
                }
            }
        }
        if (seeds.Count == 0)
        {
            throw new ScenarioException(
                "TraceScenario: could not infer a seed artifact from the trace reads; " +
                "pass seed= explicitly to scenario_from_trace(...)");
        }
        return seeds;
    }

    private static string OutcomeString(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Completed => "completed",
        RunOutcome.IterationsExhausted => "iterations_exhausted",
        RunOutcome.BudgetRunsExceeded => "budget_runs_exceeded",
        RunOutcome.BudgetTimeExceeded => "budget_time_exceeded",
        _ => outcome.ToString().ToLowerInvariant(),
    };

    private static string ShortType(string typeId)
    {
        var dot = typeId.LastIndexOf('.');
        return dot >= 0 ? typeId[(dot + 1)..] : typeId;
    }
}
