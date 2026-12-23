using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Reactifact.Sqlite;

namespace Reactifact.Cli;

/// <summary>Command-line adapter for Reactifact applications and stores.</summary>
public static class CliApp
{
    private const string Usage = """
        reactifact — CLI adapter for Reactifact

        Usage:
          reactifact run      --assembly <dll> --type <FullTypeName> [--member <name>]
                              (--seed <json> | --seed-file <path> | --context <json-file>)
                              [--seed-type <FullTypeName>] [--max-runs <n>] [--max-iterations <n>]
                              [--trace] [--json]
          reactifact contracts --assembly <dll> --type <FullTypeName> [--member <name>]
                              [--mermaid | --describe]
          reactifact traces   --db <sqlite-path> [--latest | --id <trace-id>]
          reactifact scenario --db <sqlite-path> [--run-id <trace-id>] [--output <path>]
          reactifact knowledge sync --assembly <dll> --registry <FullTypeName> [--member <name>]
                              [--source <id> ...] [--incremental | --full] [--state <path>]
                              [--jobs-db <path> | --dsn <postgres-dsn> | --no-ledger]
                              [--worker <name>] [--batch-size <n>] [--json] [--cron <expr>] [--tz <zone>]
          reactifact knowledge jobs [--source <id>] [--status <status>] [--limit <n>]
                              [--jobs-db <path> | --dsn <postgres-dsn>] [--json]
          reactifact version
          reactifact help

        Exit codes: 0 completed, 3 non-completed run outcome, 2 usage/input error, 1 runtime error.
        """;

    private static readonly HashSet<string> RunFlags = new(StringComparer.Ordinal) { "--json", "--trace", "--help" };

    private static readonly HashSet<string> RunValues = new(StringComparer.Ordinal)
    {
        "--assembly", "--type", "--member", "--seed", "--seed-file", "--seed-type",
        "--context", "--max-runs", "--max-iterations",
    };

    private static readonly HashSet<string> ContractFlags = new(StringComparer.Ordinal) { "--mermaid", "--describe", "--help" };

    private static readonly HashSet<string> ContractValues = new(StringComparer.Ordinal) { "--assembly", "--type", "--member" };

    private static readonly HashSet<string> TraceFlags = new(StringComparer.Ordinal) { "--latest", "--help" };

    private static readonly HashSet<string> TraceValues = new(StringComparer.Ordinal) { "--db", "--id" };

    private static readonly HashSet<string> ScenarioFlags = new(StringComparer.Ordinal) { "--help" };

    private static readonly HashSet<string> ScenarioValues = new(StringComparer.Ordinal)
    {
        "--db", "--run-id", "--output",
    };

    private static readonly JsonSerializerOptions PrettyJson = new(JsonDefaults.Options) { WriteIndented = true };

    /// <summary>Runs one CLI command and returns the process exit code.</summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="output">Standard output writer.</param>
    /// <param name="error">Standard error writer.</param>
    /// <param name="input">Standard input reader (used when <c>--seed -</c> is passed).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        TextReader? input = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        input ??= TextReader.Null;
        if (args.Length == 0)
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }
        switch (args[0])
        {
            case "help" or "--help" or "-h":
                await output.WriteLineAsync(Usage).ConfigureAwait(false);
                return 0;
            case "version" or "--version":
                await output.WriteLineAsync(VersionText()).ConfigureAwait(false);
                return 0;
            case "run":
                return await RunCommandAsync(args[1..], output, error, input, cancellationToken).ConfigureAwait(false);
            case "contracts":
                return await ContractsCommandAsync(args[1..], output, error).ConfigureAwait(false);
            case "traces":
                return await TracesCommandAsync(args[1..], output, error).ConfigureAwait(false);
            case "scenario":
                return await ScenarioCommandAsync(args[1..], output, error).ConfigureAwait(false);
            case "knowledge":
                return await KnowledgeCliCommands.RunAsync(args[1..], output, error, cancellationToken).ConfigureAwait(false);
            default:
                await error.WriteLineAsync($"unknown command '{args[0]}'").ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
        }
    }

    private static async Task<int> RunCommandAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        TextReader input,
        CancellationToken cancellationToken)
    {
        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(args, RunFlags, RunValues);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--help"))
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }
        if (options.Positionals.Count > 0)
        {
            await error.WriteLineAsync($"unexpected argument '{options.Positionals[0]}'").ConfigureAwait(false);
            return 2;
        }
        var assemblyPath = options.Value("--assembly");
        var typeName = options.Value("--type");
        if (string.IsNullOrWhiteSpace(assemblyPath) || string.IsNullOrWhiteSpace(typeName))
        {
            await error.WriteLineAsync("--assembly and --type are required").ConfigureAwait(false);
            return 2;
        }
        LoadedFlow loaded;
        try
        {
            loaded = FlowLoader.Load(assemblyPath, typeName, options.Value("--member"));
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }
        Context context;
        try
        {
            context = await BuildContextAsync(options, loaded, input, cancellationToken).ConfigureAwait(false);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        catch (JsonException ex)
        {
            await error.WriteLineAsync("invalid seed JSON: " + ex.Message).ConfigureAwait(false);
            return 2;
        }
        catch (Exception ex) when (ex is IOException or ContextSerializationException or FileNotFoundException)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        Budget? budget;
        try
        {
            budget = BuildBudget(options);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        var includeTrace = options.Flag("--trace");
        var app = includeTrace && !loaded.Application.Config.Traces
            ? loaded.Application.WithTraces(true)
            : loaded.Application;
        RunResult result;
        try
        {
            result = await app.RunAsync(context, budget, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }
        if (options.Flag("--json"))
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(BuildJson(loaded, result, includeTrace), PrettyJson))
                .ConfigureAwait(false);
        }
        else
        {
            await WriteHumanAsync(loaded, result, includeTrace, output).ConfigureAwait(false);
        }
        return result.Outcome == RunOutcome.Completed ? 0 : 3;
    }

    private static async Task<Context> BuildContextAsync(
        CommandOptions options,
        LoadedFlow loaded,
        TextReader input,
        CancellationToken cancellationToken)
    {
        if (options.Value("--context") is { } contextPath)
        {
            return ContextSerializer.LoadFile(contextPath);
        }
        var seedJson = options.Value("--seed");
        if (options.Value("--seed-file") is { } seedFile)
        {
            seedJson = await File.ReadAllTextAsync(seedFile, cancellationToken).ConfigureAwait(false);
        }
        if (seedJson == "-")
        {
            seedJson = await input.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        if (string.IsNullOrWhiteSpace(seedJson))
        {
            throw new CliUsageException("provide --seed, --seed-file, --seed - or --context");
        }
        var seedType = ResolveSeedType(options.Value("--seed-type"), loaded);
        var seed = JsonSerializer.Deserialize(seedJson, seedType, JsonDefaults.Options)
                   ?? throw new CliUsageException("seed JSON is null");
        var context = new Context();
        context.Create(seed);
        return context;
    }

    private static Type ResolveSeedType(string? name, LoadedFlow loaded)
    {
        if (name is not null)
        {
            return loaded.Assembly.GetType(name, throwOnError: false)
                   ?? Type.GetType(name, throwOnError: false)
                   ?? throw new CliUsageException($"seed type '{name}' not found");
        }
        return loaded.Compiled.InputTypes.Count == 1
            ? loaded.Compiled.InputTypes[0]
            : throw new CliUsageException(
                $"flow has {loaded.Compiled.InputTypes.Count} input types; pass --seed-type");
    }

    private static Budget? BuildBudget(CommandOptions options)
    {
        var maxRuns = ParsePositiveInt(options.Value("--max-runs"), "--max-runs");
        var maxIterations = ParsePositiveInt(options.Value("--max-iterations"), "--max-iterations");
        if (maxRuns is null && maxIterations is null)
        {
            return null;
        }
        return new Budget { MaxRuns = maxRuns, MaxIterations = maxIterations };
    }

    private static int? ParsePositiveInt(string? value, string option)
    {
        if (value is null)
        {
            return null;
        }
        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ||
            parsed < 1)
        {
            throw new CliUsageException($"{option} must be a positive integer");
        }
        return parsed;
    }

    private static Dictionary<string, object?> BuildJson(LoadedFlow loaded, RunResult result, bool includeTrace)
    {
        var payload = new Dictionary<string, object?>
        {
            ["flow"] = loaded.Application.Name,
            ["outcome"] = result.Outcome,
            ["hash"] = result.Hash,
            ["runs"] = result.Runs,
            ["iterations"] = result.Iterations,
            ["errors"] = result.Errors,
            ["durationMs"] = result.Duration.TotalMilliseconds,
            ["artifacts"] = result.Context.ListAll()
                .Select(artifact => new Dictionary<string, object?>
                {
                    ["id"] = artifact.Id,
                    ["type"] = artifact.TypeId,
                    ["version"] = artifact.Version,
                    ["sha256"] = artifact.ContentHash,
                    ["data"] = JsonSerializer.SerializeToElement(artifact.Data, artifact.DataType, JsonDefaults.Options),
                })
                .ToArray(),
            ["relations"] = result.Context.Relations(),
        };
        if (includeTrace)
        {
            payload["trace"] = result.Trace;
        }
        return payload;
    }

    private static async Task WriteHumanAsync(LoadedFlow loaded, RunResult result, bool includeTrace, TextWriter output)
    {
        await output.WriteLineAsync($"flow: {loaded.Application.Name}").ConfigureAwait(false);
        await output.WriteLineAsync($"outcome: {result.Outcome}").ConfigureAwait(false);
        await output.WriteLineAsync($"hash: {result.Hash}").ConfigureAwait(false);
        await output.WriteLineAsync(
            FormattableString.Invariant(
                $"runs: {result.Runs}  iterations: {result.Iterations}  errors: {result.Errors}  durationMs: {result.Duration.TotalMilliseconds:F1}"))
            .ConfigureAwait(false);
        await output.WriteLineAsync("artifacts:").ConfigureAwait(false);
        foreach (var artifact in result.Context.ListAll())
        {
            var data = JsonSerializer.Serialize(artifact.Data, artifact.DataType, JsonDefaults.Options);
            await output.WriteLineAsync(
                $"  {artifact.TypeId} {artifact.Id} v{artifact.Version} {artifact.ContentHash[..12]} data={data}")
                .ConfigureAwait(false);
        }
        var relations = result.Context.Relations();
        if (relations.Count > 0)
        {
            await output.WriteLineAsync("relations:").ConfigureAwait(false);
            foreach (var relation in relations)
            {
                await output.WriteLineAsync($"  {relation.SourceId} -{relation.RelationName}-> {relation.TargetId}")
                    .ConfigureAwait(false);
            }
        }
        if (includeTrace && result.Trace is { } trace)
        {
            await output.WriteLineAsync($"trace: {trace.Spans.Count} spans").ConfigureAwait(false);
            foreach (var span in trace.Spans)
            {
                await output.WriteLineAsync(
                    FormattableString.Invariant(
                        $"  {span.Generation}.{span.Index} {span.Node} committed={span.Committed} succeeded={span.Succeeded} {span.DurationMs:F1}ms"))
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task<int> ContractsCommandAsync(string[] args, TextWriter output, TextWriter error)
    {
        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(args, ContractFlags, ContractValues);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--help"))
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }
        var assemblyPath = options.Value("--assembly");
        var typeName = options.Value("--type");
        if (string.IsNullOrWhiteSpace(assemblyPath) || string.IsNullOrWhiteSpace(typeName))
        {
            await error.WriteLineAsync("--assembly and --type are required").ConfigureAwait(false);
            return 2;
        }
        LoadedFlow loaded;
        try
        {
            loaded = FlowLoader.Load(assemblyPath, typeName, options.Value("--member"));
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }
        if (options.Flag("--mermaid"))
        {
            await output.WriteLineAsync(loaded.Compiled.Mermaid()).ConfigureAwait(false);
        }
        else if (options.Flag("--describe"))
        {
            await output.WriteLineAsync(loaded.Compiled.Describe()).ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(loaded.Compiled.Wiring(), PrettyJson)).ConfigureAwait(false);
        }
        return 0;
    }

    private static async Task<int> TracesCommandAsync(string[] args, TextWriter output, TextWriter error)
    {
        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(args, TraceFlags, TraceValues);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--help"))
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }
        var database = options.Value("--db");
        if (string.IsNullOrWhiteSpace(database))
        {
            await error.WriteLineAsync("--db is required").ConfigureAwait(false);
            return 2;
        }
        ITraceStore store;
        try
        {
            store = new SqliteTraceStore(database);
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--latest"))
        {
            var latest = store.Latest();
            if (latest is null)
            {
                await error.WriteLineAsync("no traces stored").ConfigureAwait(false);
                return 1;
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(latest, PrettyJson)).ConfigureAwait(false);
            return 0;
        }
        if (options.Value("--id") is { } id)
        {
            var trace = store.Get(id);
            if (trace is null)
            {
                await error.WriteLineAsync($"trace not found: {id}").ConfigureAwait(false);
                return 1;
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(trace, PrettyJson)).ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync(JsonSerializer.Serialize(store.List(), PrettyJson)).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ScenarioCommandAsync(string[] args, TextWriter output, TextWriter error)
    {
        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(args, ScenarioFlags, ScenarioValues);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--help"))
        {
            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }
        var database = options.Value("--db");
        if (string.IsNullOrWhiteSpace(database))
        {
            await error.WriteLineAsync("--db is required").ConfigureAwait(false);
            return 2;
        }
        ITraceStore store;
        try
        {
            store = new SqliteTraceStore(database);
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        var runId = options.Value("--run-id");
        var trace = string.IsNullOrWhiteSpace(runId) ? store.Latest() : store.Get(runId);
        if (trace is null)
        {
            await error.WriteLineAsync(string.IsNullOrWhiteSpace(runId)
                ? "no traces stored"
                : $"trace not found: {runId}").ConfigureAwait(false);
            return 1;
        }
        TraceScenario scenario;
        try
        {
            scenario = TraceScenario.FromTrace(trace);
        }
        catch (ScenarioException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }
        if (options.Value("--output") is { } outputPath)
        {
            scenario.Save(outputPath);
            await output.WriteLineAsync(outputPath).ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(scenario.ToJson()).ConfigureAwait(false);
        }
        return 0;
    }

    private static string VersionText()
    {
        var assembly = typeof(CliApp).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
               ?? assembly.GetName().Version?.ToString()
               ?? "0.0.0";
    }
}

internal sealed class CliUsageException(string message) : Exception(message);

internal sealed class CommandOptions
{
    private readonly Dictionary<string, List<string?>> _values = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Positionals { get; private set; } = [];

    public static CommandOptions Parse(string[] args, IReadOnlySet<string> flags, IReadOnlySet<string> values)
    {
        var result = new CommandOptions();
        var positionals = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument == "--")
            {
                for (var rest = index + 1; rest < args.Length; rest++)
                {
                    positionals.Add(args[rest]);
                }
                break;
            }
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                positionals.Add(argument);
                continue;
            }
            var name = argument;
            string? inlineValue = null;
            var separator = argument.IndexOf('=');
            if (separator > 0)
            {
                name = argument[..separator];
                inlineValue = argument[(separator + 1)..];
            }
            if (flags.Contains(name))
            {
                if (inlineValue is not null)
                {
                    throw new CliUsageException($"option {name} does not take a value");
                }
                List(result._values, name).Add(null);
            }
            else if (values.Contains(name))
            {
                if (inlineValue is null)
                {
                    if (index + 1 >= args.Length)
                    {
                        throw new CliUsageException($"option {name} requires a value");
                    }
                    inlineValue = args[++index];
                }
                List(result._values, name).Add(inlineValue);
            }
            else
            {
                throw new CliUsageException($"unknown option {name}");
            }
        }
        result.Positionals = positionals;
        return result;
    }

    public bool Flag(string name) => _values.ContainsKey(name);

    public string? Value(string name)
    {
        if (!_values.TryGetValue(name, out var list) || list.Count == 0)
        {
            return null;
        }
        return list[^1];
    }

    public IReadOnlyList<string> Values(string name) =>
        _values.TryGetValue(name, out var list)
            ? list.Where(value => value is not null).Select(value => value!).ToArray()
            : [];

    private static List<string?> List(Dictionary<string, List<string?>> values, string name)
    {
        if (!values.TryGetValue(name, out var list))
        {
            list = [];
            values[name] = list;
        }
        return list;
    }
}

internal sealed record LoadedFlow(Application Application, CompiledFlow Compiled, Assembly Assembly);

internal static class FlowLoader
{
    public static LoadedFlow Load(string assemblyPath, string typeName, string? memberName)
    {
        var fullPath = Path.GetFullPath(assemblyPath);
        if (!File.Exists(fullPath))
        {
            throw new CliUsageException($"assembly not found: {assemblyPath}");
        }
        Assembly assembly;
        try
        {
            assembly = AppDomain.CurrentDomain.GetAssemblies()
                           .FirstOrDefault(candidate =>
                               !candidate.IsDynamic &&
                               string.Equals(candidate.Location, fullPath, StringComparison.OrdinalIgnoreCase))
                       ?? AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException)
        {
            throw new CliUsageException($"cannot load assembly '{assemblyPath}': {ex.Message}");
        }
        var type = ResolveType(assembly, typeName);
        object? raw;
        if (memberName is not null)
        {
            if (!TryReadMember(type, memberName, out var value))
            {
                throw new CliUsageException($"public static member '{memberName}' not found on {type.FullName}");
            }
            raw = Unwrap(value);
        }
        else
        {
            var candidates = FindCandidates(type);
            if (candidates.Count == 0)
            {
                throw new CliUsageException(
                    $"no public static property/field/method returning Application, CompiledFlow or Flow found on {type.FullName}; pass --member");
            }
            if (candidates.Count > 1)
            {
                var applications = candidates.Where(candidate => Unwrap(candidate.Value) is Application).ToList();
                if (applications.Count == 1)
                {
                    candidates = applications;
                }
                else
                {
                    throw new CliUsageException(
                        $"ambiguous members on {type.FullName}: {string.Join(", ", candidates.Select(candidate => candidate.Name))}; pass --member");
                }
            }
            raw = Unwrap(candidates[0].Value);
        }
        return raw switch
        {
            Application application => new LoadedFlow(application, application.Pipeline, assembly),
            CompiledFlow compiled => new LoadedFlow(compiled.CreateApplication(), compiled, assembly),
            Flow flow => Compile(flow, assembly),
            _ => throw new CliUsageException(
                "member did not return Application, CompiledFlow or Flow"),
        };
    }

    private static LoadedFlow Compile(Flow flow, Assembly assembly)
    {
        var compiled = flow.Compile();
        return new LoadedFlow(compiled.CreateApplication(), compiled, assembly);
    }

    private static Type ResolveType(Assembly assembly, string typeName)
    {
        var type = assembly.GetType(typeName, throwOnError: false);
        if (type is not null)
        {
            return type;
        }
        var matches = assembly.GetTypes()
            .Where(candidate => string.Equals(candidate.Name, typeName, StringComparison.Ordinal) ||
                                string.Equals(candidate.FullName, typeName, StringComparison.Ordinal))
            .ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            > 1 => throw new CliUsageException($"type name '{typeName}' is ambiguous; use the full name"),
            _ => throw new CliUsageException($"type '{typeName}' not found"),
        };
    }

    private static List<(string Name, object? Value)> FindCandidates(Type type)
    {
        var candidates = new List<(string Name, object? Value)>();
        foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Static))
        {
            switch (member)
            {
                case PropertyInfo { GetMethod: not null } property
                    when property.GetIndexParameters().Length == 0 && IsFlowType(property.PropertyType):
                    candidates.Add((property.Name, ReadMember(type, property.Name)));
                    break;
                case FieldInfo field when IsFlowType(field.FieldType):
                    candidates.Add((field.Name, field.GetValue(null)));
                    break;
                case MethodInfo { IsGenericMethod: false } method
                    when method.GetParameters().Length == 0 && IsFlowType(method.ReturnType):
                    candidates.Add((method.Name, ReadMember(type, method.Name)));
                    break;
            }
        }
        return candidates
            .GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
    }

    private static bool IsFlowType(Type type) =>
        type == typeof(Application) || type == typeof(CompiledFlow) || type == typeof(Flow);

    private static bool TryReadMember(Type type, string name, out object? value)
    {
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
        if (property is not null && property.GetIndexParameters().Length == 0 && property.GetMethod is not null)
        {
            value = property.GetValue(null);
            return true;
        }
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
        if (field is not null)
        {
            value = field.GetValue(null);
            return true;
        }
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
        if (method is not null && method.ReturnType != typeof(void))
        {
            value = method.Invoke(null, null);
            return true;
        }
        value = null;
        return false;
    }

    private static object? ReadMember(Type type, string name) =>
        TryReadMember(type, name, out var value) ? value : null;

    private static object? Unwrap(object? value)
    {
        if (value is TargetInvocationException { InnerException: not null } wrapper)
        {
            throw new InvalidOperationException(wrapper.InnerException.Message, wrapper.InnerException);
        }
        return value;
    }
}
