using System.Reflection;
using System.Text;

namespace Reactifact;

/// <summary>
/// Fluent scenario builder: seeds artifacts, stubs or faults services, runs the
/// application and checks expectations (including golden snapshots).
/// </summary>
public sealed class Scenario
{
    private readonly ScenarioLab _lab;
    private readonly List<Action<Context>> _seeds = [];
    private readonly List<Func<Application, Application>> _overrides = [];
    private readonly List<Action<ScenarioResult, List<string>>> _expectations = [];
    private Budget? _budget;
    private IOutboxDispatcher? _dispatcher;

    internal Scenario(ScenarioLab lab, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _lab = lab;
        Name = name;
    }

    /// <summary>Scenario name.</summary>
    public string Name { get; }

    /// <summary>Seeds a typed artifact into the initial context.</summary>
    public Scenario Seed<T>(T data, string? id = null) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(data);
        _seeds.Add(context => context.Create(data, id));
        return this;
    }

    /// <summary>Seeds an artifact using a runtime-known payload type.</summary>
    public Scenario Seed(object data, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        _seeds.Add(context => context.Create(data, id));
        return this;
    }

    /// <summary>Registers a stub service instance, overriding the application services for this scenario.</summary>
    public Scenario Stub<T>(T instance) where T : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        _overrides.Add(app => app.Override(instance));
        return this;
    }

    /// <summary>
    /// Replaces the interface service <typeparamref name="T"/> with a proxy
    /// that throws <paramref name="exception"/> on every call.
    /// </summary>
    public Scenario Fault<T>(Exception exception) where T : class
    {
        ArgumentNullException.ThrowIfNull(exception);
        _overrides.Add(app =>
        {
            var proxy = DispatchProxy.Create<T, FaultingDispatchProxy>();
            ((FaultingDispatchProxy)(object)proxy).Fault = exception;
            return app.Override(proxy);
        });
        return this;
    }

    /// <summary>Uses the supplied outbox dispatcher for the scenario run.</summary>
    public Scenario WithDispatcher(IOutboxDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
        return this;
    }

    /// <summary>Overrides the run budget for the scenario.</summary>
    public Scenario WithBudget(Budget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        _budget = budget;
        return this;
    }

    /// <summary>Expects the latest artifact of <typeparamref name="T"/> to exist and satisfy the predicate.</summary>
    public Scenario Expect<T>(Func<Artifact<T>, bool>? predicate = null, string? because = null)
    {
        _expectations.Add((result, failures) =>
        {
            var latest = result.Context.Latest<T>();
            if (latest is null)
            {
                failures.Add($"expected artifact {typeof(T).Name}{Because(because)}");
                return;
            }
            if (predicate is not null && !predicate(latest))
            {
                failures.Add($"expected artifact {typeof(T).Name} to satisfy the predicate{Because(because)}");
            }
        });
        return this;
    }

    /// <summary>Expects no active artifact of <typeparamref name="T"/>.</summary>
    public Scenario ExpectAbsent<T>(string? because = null)
    {
        _expectations.Add((result, failures) =>
        {
            if (result.Context.Latest<T>() is not null)
            {
                failures.Add($"expected no artifact {typeof(T).Name}{Because(because)}");
            }
        });
        return this;
    }

    /// <summary>Expects the exact run outcome.</summary>
    public Scenario ExpectOutcome(RunOutcome outcome, string? because = null)
    {
        _expectations.Add((result, failures) =>
        {
            if (result.Outcome != outcome)
            {
                var actual = result.Outcome?.ToString() ??
                             (result.Error is null ? "none" : "failed with " + result.Error.GetType().Name);
                failures.Add($"expected outcome {outcome}, got {actual}{Because(because)}");
            }
        });
        return this;
    }

    /// <summary>Expects the exact number of node executions.</summary>
    public Scenario ExpectRuns(int runs, string? because = null)
    {
        _expectations.Add((result, failures) =>
        {
            if (result.Runs != runs)
            {
                failures.Add($"expected {runs} run(s), got {result.Runs}{Because(because)}");
            }
        });
        return this;
    }

    /// <summary>Expects the exact number of isolated node errors.</summary>
    public Scenario ExpectErrors(int errors, string? because = null)
    {
        _expectations.Add((result, failures) =>
        {
            if (result.Errors != errors)
            {
                failures.Add($"expected {errors} error(s), got {result.Errors}{Because(because)}");
            }
        });
        return this;
    }

    /// <summary>Expects a provenance relation between some <typeparamref name="TSource"/> and <typeparamref name="TTarget"/>.</summary>
    public Scenario ExpectRelation<TSource, TTarget>(string relation, string? because = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relation);
        _expectations.Add((result, failures) =>
        {
            var sources = result.Context.List<TSource>().Select(artifact => artifact.Id)
                .ToHashSet(StringComparer.Ordinal);
            var targets = result.Context.List<TTarget>().Select(artifact => artifact.Id)
                .ToHashSet(StringComparer.Ordinal);
            var found = result.Context.Relations(relation: relation)
                .Any(edge => sources.Contains(edge.SourceId) && targets.Contains(edge.TargetId));
            if (!found)
            {
                failures.Add(
                    $"expected relation '{relation}' from {typeof(TSource).Name} to {typeof(TTarget).Name}{Because(because)}");
            }
        });
        return this;
    }

    /// <summary>Expects the scenario run to throw <typeparamref name="TException"/> (directly or as an inner exception).</summary>
    public Scenario ExpectException<TException>(Func<TException, bool>? predicate = null, string? because = null)
        where TException : Exception
    {
        _expectations.Add((result, failures) =>
        {
            var found = FindException<TException>(result.Error);
            if (found is null)
            {
                var actual = result.Error is null ? "no exception" : result.Error.GetType().Name;
                failures.Add($"expected exception {typeof(TException).Name}, got {actual}{Because(because)}");
                return;
            }
            if (predicate is not null && !predicate(found))
            {
                failures.Add($"expected exception {typeof(TException).Name} to satisfy the predicate{Because(because)}");
            }
        });
        return this;
    }

    /// <summary>
    /// Compares the deterministic <see cref="ScenarioResult.GoldenJson"/> with a
    /// golden file. Set <c>REACTIFACT_UPDATE_GOLDENS=1</c> to rewrite it.
    /// </summary>
    /// <param name="path">Path to the golden JSON file.</param>
    /// <param name="createIfMissing">Create the file when it does not exist instead of failing.</param>
    public Scenario ExpectGolden(string path, bool createIfMissing = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _expectations.Add((result, failures) =>
        {
            var fullPath = Path.GetFullPath(path);
            var update = Environment.GetEnvironmentVariable("REACTIFACT_UPDATE_GOLDENS") == "1";
            if (!File.Exists(fullPath))
            {
                if (createIfMissing || update)
                {
                    WriteGolden(fullPath, result.GoldenJson);
                    return;
                }
                failures.Add($"golden file not found: {path}");
                return;
            }
            if (update)
            {
                WriteGolden(fullPath, result.GoldenJson);
                return;
            }
            var expected = File.ReadAllText(fullPath, Encoding.UTF8)
                .Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!string.Equals(expected, result.GoldenJson, StringComparison.Ordinal))
            {
                failures.Add(
                    $"golden mismatch for '{Name}': {path} " +
                    "(run with REACTIFACT_UPDATE_GOLDENS=1 to update)");
            }
        });
        return this;
    }

    /// <summary>Runs the scenario and throws <see cref="ScenarioAssertionException"/> when expectations fail.</summary>
    public async Task<ScenarioResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var context = new Context();
        foreach (var seed in _seeds)
        {
            seed(context);
        }
        var app = _lab.Application.WithTraces(true);
        if (_dispatcher is not null)
        {
            app = app.WithDispatcher(_dispatcher);
        }
        foreach (var apply in _overrides)
        {
            app = apply(app);
        }
        RunResult? run = null;
        Exception? error = null;
        try
        {
            run = await app.RunAsync(context, _budget, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            error = ex;
        }
        var result = new ScenarioResult(Name, context, run, error);
        var failures = new List<string>();
        foreach (var expectation in _expectations)
        {
            expectation(result, failures);
        }
        if (failures.Count > 0)
        {
            throw new ScenarioAssertionException(Name, failures, result);
        }
        return result;
    }

    /// <summary>Synchronously runs the scenario.</summary>
    public ScenarioResult Run(CancellationToken cancellationToken = default) =>
        RunAsync(cancellationToken).GetAwaiter().GetResult();

    private static void WriteGolden(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string Because(string? because) =>
        string.IsNullOrWhiteSpace(because) ? "" : $" ({because})";

    private static TException? FindException<TException>(Exception? error) where TException : Exception
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is TException typed)
            {
                return typed;
            }
        }
        return null;
    }
}
