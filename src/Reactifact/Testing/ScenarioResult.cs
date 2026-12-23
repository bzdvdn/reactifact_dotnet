using System.Text.Json;

namespace Reactifact;

/// <summary>Outcome of one scenario run: final context, stats, trace and deterministic golden JSON.</summary>
public sealed class ScenarioResult
{
    internal ScenarioResult(
        string name,
        Context context,
        RunResult? run,
        Exception? error)
    {
        Name = name;
        Context = context;
        Run = run;
        Error = error;
        GoldenJson = BuildGoldenJson();
    }

    /// <summary>Scenario name.</summary>
    public string Name { get; }

    /// <summary>The final context state.</summary>
    public Context Context { get; }

    /// <summary>The run result, or null when the run failed loud.</summary>
    public RunResult? Run { get; }

    /// <summary>The exception thrown by the run, or null on success.</summary>
    public Exception? Error { get; }

    /// <summary>Run outcome, or null when the run failed loud before producing stats.</summary>
    public RunOutcome? Outcome => Run?.Outcome;

    /// <summary>Number of node executions, or 0 when the run failed loud.</summary>
    public int Runs => Run?.Runs ?? 0;

    /// <summary>Number of generations, or 0 when the run failed loud.</summary>
    public int Iterations => Run?.Iterations ?? 0;

    /// <summary>Number of isolated errors, or 0 when the run failed loud.</summary>
    public int Errors => Run?.Errors ?? 0;

    /// <summary>Reproducible fingerprint of the final context state.</summary>
    public string Hash => ContextHashing.ContextHash(Context);

    /// <summary>Run trace when available.</summary>
    public RunTrace? Trace => Run?.Trace;

    /// <summary>
    /// Deterministic pretty-printed JSON snapshot of the scenario: outcome,
    /// hash, artifacts, relations, pending actions/questions and spans, without
    /// timestamps or durations. Suitable for golden files.
    /// </summary>
    public string GoldenJson { get; }

    private string BuildGoldenJson()
    {
        var payload = new Dictionary<string, object?>
        {
            ["name"] = Name,
            ["outcome"] = Outcome?.ToString(),
            ["hash"] = Hash,
            ["runs"] = Run?.Runs,
            ["iterations"] = Run?.Iterations,
            ["errors"] = Run?.Errors,
            ["error"] = Error is null ? null : Error.GetType().Name + ": " + Error.Message,
            ["artifacts"] = Context.ListAll()
                .OrderBy(artifact => artifact.Id, StringComparer.Ordinal)
                .Select(artifact => new Dictionary<string, object?>
                {
                    ["id"] = artifact.Id,
                    ["type"] = artifact.TypeId,
                    ["version"] = artifact.Version,
                    ["sha256"] = artifact.ContentHash,
                    ["data"] = artifact.Data,
                })
                .ToArray(),
            ["relations"] = Context.Relations()
                .OrderBy(relation => relation.SourceId, StringComparer.Ordinal)
                .ThenBy(relation => relation.RelationName, StringComparer.Ordinal)
                .ThenBy(relation => relation.TargetId, StringComparer.Ordinal)
                .Select(relation => new object?[] { relation.SourceId, relation.RelationName, relation.TargetId })
                .ToArray(),
            ["actions"] = Context.List<PendingAction>()
                .OrderBy(action => action.Id, StringComparer.Ordinal)
                .Select(action => new Dictionary<string, object?>
                {
                    ["id"] = action.Id,
                    ["key"] = action.Data.IdempotencyKey,
                    ["kind"] = action.Data.Kind,
                    ["status"] = action.Data.Status,
                    ["attempts"] = action.Data.Attempts,
                })
                .ToArray(),
            ["questions"] = Context.List<PendingQuestion>()
                .OrderBy(question => question.Id, StringComparer.Ordinal)
                .Select(question => new Dictionary<string, object?>
                {
                    ["id"] = question.Id,
                    ["kind"] = question.Data.Kind,
                    ["status"] = question.Data.Status,
                })
                .ToArray(),
            ["spans"] = (Trace?.Spans ?? [])
                .Select(span => new Dictionary<string, object?>
                {
                    ["generation"] = span.Generation,
                    ["index"] = span.Index,
                    ["node"] = span.Node,
                    ["stage"] = span.Stage,
                    ["priority"] = span.Priority,
                    ["trigger"] = span.Trigger is null
                        ? null
                        : new Dictionary<string, object?>
                        {
                            ["type"] = span.Trigger.Type.ToString(),
                            ["artifact"] = span.Trigger.ArtifactType,
                            ["id"] = span.Trigger.ArtifactId,
                        },
                    ["reads"] = span.Reads
                        .Select(read => new Dictionary<string, object?>
                        {
                            ["id"] = read.Id,
                            ["type"] = read.Type,
                        })
                        .ToArray(),
                    ["writes"] = span.Writes.ToArray(),
                    ["committed"] = span.Committed,
                    ["succeeded"] = span.Succeeded,
                    ["isolated"] = span.Isolated,
                    ["error"] = span.Error,
                    ["outputKind"] = span.OutputKind,
                })
                .ToArray(),
        };
        var options = new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true };
        return JsonSerializer.Serialize(payload, options).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }
}
