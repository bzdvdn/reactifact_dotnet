using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Reactifact.Cli;
using Reactifact.Knowledge;
using Reactifact.Knowledge.Postgres;

namespace Reactifact.Knowledge.Cli;

/// <summary>Command-line adapter for Reactifact knowledge ingest jobs and ledgers.</summary>
public static class KnowledgeCliApp
{
    private const string DefaultState = ".reactifact/knowledge/state.sqlite3";
    private const string DefaultJobsDb = ".reactifact/knowledge/jobs.sqlite3";
    private const string Prefix = "REACTIFACT_KNOWLEDGE_";

    private static readonly HashSet<string> SyncFlags = new(StringComparer.Ordinal)
    {
        "--help", "--incremental", "--no-incremental", "--full", "--no-ledger", "--json",
    };

    private static readonly HashSet<string> SyncValues = new(StringComparer.Ordinal)
    {
        "--assembly", "--registry", "--member", "--source", "--state", "--jobs-db", "--dsn",
        "--worker", "--batch-size", "--cron", "--tz",
    };

    private static readonly HashSet<string> JobsFlags = new(StringComparer.Ordinal) { "--help", "--json" };

    private static readonly HashSet<string> JobsValues = new(StringComparer.Ordinal)
    {
        "--source", "--status", "--limit", "--jobs-db", "--dsn",
    };

    private static readonly JsonSerializerOptions PrettyJson = new(JsonDefaults.Options) { WriteIndented = true };

    /// <summary>Runs one knowledge CLI command (<c>sync</c> or <c>jobs</c>) and returns the process exit code.</summary>
    /// <param name="args">Command-line arguments after the tool name.</param>
    /// <param name="output">Standard output writer.</param>
    /// <param name="error">Standard error writer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            await output.WriteLineAsync("""
                reactifact-knowledge sync|jobs

                sync  --assembly <dll> --registry <FullTypeName> [--member <name>]
                      [--source <id> ...] [--incremental | --full] [--state <path>]
                      [--jobs-db <path> | --dsn <postgres-dsn> | --no-ledger]
                      [--worker <name>] [--batch-size <n>] [--json] [--cron <expr>] [--tz <zone>]
                jobs  [--source <id>] [--status <status>] [--limit <n>]
                      [--jobs-db <path> | --dsn <postgres-dsn>] [--json]

                Environment: REACTIFACT_KNOWLEDGE_REGISTRY, REACTIFACT_KNOWLEDGE_SOURCES,
                REACTIFACT_KNOWLEDGE_STATE, REACTIFACT_KNOWLEDGE_JOBS_DB,
                REACTIFACT_KNOWLEDGE_JOBS_DSN, REACTIFACT_KNOWLEDGE_INCREMENTAL,
                REACTIFACT_KNOWLEDGE_JSON, REACTIFACT_KNOWLEDGE_CRON, REACTIFACT_KNOWLEDGE_TZ.
                """).ConfigureAwait(false);
            return args.Length == 0 ? 2 : 0;
        }
        return args[0] switch
        {
            "sync" => await SyncAsync(args[1..], output, error, cancellationToken).ConfigureAwait(false),
            "jobs" => await JobsAsync(args[1..], output, error, cancellationToken).ConfigureAwait(false),
            _ => await UnknownAsync(args[0], error).ConfigureAwait(false),
        };
    }

    private static async Task<int> UnknownAsync(string command, TextWriter error)
    {
        await error.WriteLineAsync($"unknown knowledge command '{command}'").ConfigureAwait(false);
        return 2;
    }

    private static async Task<int> SyncAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(args, SyncFlags, SyncValues);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--help"))
        {
            return await RunAsync([], output, error, cancellationToken).ConfigureAwait(false);
        }
        if (options.Positionals.Count > 0)
        {
            await error.WriteLineAsync($"unexpected argument '{options.Positionals[0]}'").ConfigureAwait(false);
            return 2;
        }
        var assemblyPath = options.Value("--assembly");
        var registryName = options.Value("--registry");
        if (string.IsNullOrWhiteSpace(assemblyPath) || string.IsNullOrWhiteSpace(registryName))
        {
            var envRegistry = Env("REGISTRY");
            if (string.IsNullOrWhiteSpace(envRegistry))
            {
                await error.WriteLineAsync("--assembly and --registry are required").ConfigureAwait(false);
                return 2;
            }
            var parts = envRegistry.Split("::", 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                assemblyPath = parts[0];
                registryName = parts[1];
            }
            else
            {
                await error.WriteLineAsync("REACTIFACT_KNOWLEDGE_REGISTRY must be 'assembly::Type'").ConfigureAwait(false);
                return 2;
            }
        }
        IPipelineRegistry registry;
        try
        {
            registry = KnowledgeRegistryLoader.Load(assemblyPath!, registryName!, options.Value("--member"));
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        var sources = ResolveSources(options, registry, error);
        if (sources is null)
        {
            return 2;
        }
        IReadOnlyList<IngestSpec> specs;
        try
        {
            specs = BuildSpecs(options, sources);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        IJobLedger ledger;
        try
        {
            ledger = CreateLedger(options, out var ledgerError);
            if (ledgerError is not null)
            {
                await error.WriteLineAsync(ledgerError).ConfigureAwait(false);
                return 2;
            }
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        var worker = options.Value("--worker");
        if (string.IsNullOrWhiteSpace(worker))
        {
            worker = $"cli@{Environment.MachineName}";
        }
        var asJson = WantJson(options);
        var cron = options.Value("--cron") ?? Env("CRON");
        if (!string.IsNullOrWhiteSpace(cron))
        {
            return await RunCronAsync(options, cron, specs, registry, ledger, worker, asJson, output, error, cancellationToken)
                .ConfigureAwait(false);
        }
        try
        {
            var reports = await KnowledgeJobRunner.RunSpecsAsync(specs, registry, ledger, worker,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            await PrintReportsAsync(reports, asJson, output).ConfigureAwait(false);
            return ExitCode(reports);
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> RunCronAsync(
        CommandOptions options,
        string expression,
        IReadOnlyList<IngestSpec> specs,
        IPipelineRegistry registry,
        IJobLedger ledger,
        string worker,
        bool asJson,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        CronSchedule schedule;
        TimeZoneInfo zone;
        try
        {
            schedule = CronSchedule.Parse(expression);
            var tzName = options.Value("--tz") ?? Env("TZ") ?? "UTC";
            zone = tzName.Equals("UTC", StringComparison.OrdinalIgnoreCase)
                ? TimeZoneInfo.Utc
                : TimeZoneInfo.FindSystemTimeZoneById(tzName);
        }
        catch (Exception ex) when (ex is FormatException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            await error.WriteLineAsync($"error: {ex.Message}").ConfigureAwait(false);
            return 2;
        }
        await output.WriteLineAsync(
            $"scheduler: {expression} ({zone.Id}), sources=[{string.Join(", ", specs.Select(spec => spec.SourceId))}]")
            .ConfigureAwait(false);
        while (!cancellationToken.IsCancellationRequested)
        {
            var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
            var next = schedule.Next(now);
            var delay = next - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            var started = DateTimeOffset.UtcNow;
            cancellationToken.ThrowIfCancellationRequested();
            var reports = await KnowledgeJobRunner.RunSpecsAsync(specs, registry, ledger, worker,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            await PrintReportsAsync(reports, asJson, output).ConfigureAwait(false);
            await output.WriteLineAsync(
                FormattableString.Invariant($"tick: {(DateTimeOffset.UtcNow - started).TotalSeconds:F1}s, next={schedule.Next(next).ToString("O", CultureInfo.InvariantCulture)}"))
                .ConfigureAwait(false);
        }
        await output.WriteLineAsync("scheduler: stopped").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> JobsAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        CommandOptions options;
        try
        {
            options = CommandOptions.Parse(args, JobsFlags, JobsValues);
        }
        catch (CliUsageException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        if (options.Flag("--help"))
        {
            return await RunAsync([], output, error, cancellationToken).ConfigureAwait(false);
        }
        IJobLedger ledger;
        try
        {
            ledger = CreateLedger(options, out var ledgerError);
            if (ledgerError is not null)
            {
                await error.WriteLineAsync(ledgerError).ConfigureAwait(false);
                return 2;
            }
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        var limit = 20;
        if (options.Value("--limit") is { } rawLimit &&
            (!int.TryParse(rawLimit, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1))
        {
            await error.WriteLineAsync("--limit must be a positive integer").ConfigureAwait(false);
            return 2;
        }
        var jobs = await ledger.ListAsync(options.Value("--source"), options.Value("--status"), limit, cancellationToken)
            .ConfigureAwait(false);
        if (WantJson(options))
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(jobs.Select(job => job.ToDictionary()).ToArray(), PrettyJson))
                .ConfigureAwait(false);
            return 0;
        }
        if (jobs.Count == 0)
        {
            await output.WriteLineAsync("no jobs").ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync($"{"ID",-10} {"SOURCE",-22} {"STATUS",-9} {"STARTED",-26} {"DOCS",5} {"CHUNKS",7}  ERROR")
            .ConfigureAwait(false);
        foreach (var job in jobs)
        {
            var docs = StatInt(job.Stats, "documents_ingested");
            var chunks = StatInt(job.Stats, "chunks_indexed");
            await output.WriteLineAsync(
                $"{job.Id[..Math.Min(8, job.Id.Length)],-10} {job.SourceId,-22} {job.Status.ToWireValue(),-9} " +
                $"{(job.StartedAt?.ToString("O", CultureInfo.InvariantCulture) ?? ""),-26} {docs,5} {chunks,7}  {job.Error}")
                .ConfigureAwait(false);
        }
        return 0;
    }

    private static int StatInt(IReadOnlyDictionary<string, object?> stats, string key)
    {
        if (!stats.TryGetValue(key, out var raw) || raw is null)
        {
            return 0;
        }
        if (raw is JsonElement element)
        {
            return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) ? value : 0;
        }
        return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<string>? ResolveSources(CommandOptions options, IPipelineRegistry registry, TextWriter error)
    {
        var requested = options.Values("--source").ToList();
        if (requested.Count == 0)
        {
            var envSources = Env("SOURCES");
            if (!string.IsNullOrWhiteSpace(envSources))
            {
                requested = envSources.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            }
        }
        if (requested.Count == 0)
        {
            requested = registry.Sources.ToList();
        }
        if (requested.Count == 0)
        {
            error.WriteLine("no sources: pass --source or register them on the registry");
            return null;
        }
        return requested;
    }

    private static IReadOnlyList<IngestSpec> BuildSpecs(CommandOptions options, IReadOnlyList<string> sources)
    {
        var envIncremental = Env("INCREMENTAL");
        bool incremental;
        if (options.Flag("--full"))
        {
            incremental = false;
        }
        else if (envIncremental is not null)
        {
            incremental = envIncremental is not ("0" or "false" or "no");
        }
        else
        {
            incremental = !options.Flag("--no-incremental");
        }
        var state = options.Value("--state") ?? Env("STATE") ?? DefaultState;
        int? batchSize = null;
        if (options.Value("--batch-size") is { } rawBatch ||
            Env("BATCH_SIZE") is { } envBatch && (rawBatch = envBatch) is not null)
        {
            if (!int.TryParse(rawBatch, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1)
            {
                throw new CliUsageException("--batch-size must be a positive integer");
            }
            batchSize = parsed;
        }
        return sources.Select(source => new IngestSpec
        {
            SourceId = source,
            Incremental = incremental,
            StatePath = state,
            BatchSize = batchSize,
        }).ToArray();
    }

    private static IJobLedger CreateLedger(CommandOptions options, out string? error)
    {
        error = null;
        if (options.Flag("--no-ledger"))
        {
            return NullJobLedger.Instance;
        }
        var dsn = options.Value("--dsn") ?? Env("JOBS_DSN");
        if (!string.IsNullOrWhiteSpace(dsn))
        {
            return new PostgresJobLedger(dsn);
        }
        var path = options.Value("--jobs-db") ?? Env("JOBS_DB") ?? DefaultJobsDb;
        return new SqliteJobLedger(path);
    }

    private static bool WantJson(CommandOptions options)
    {
        if (options.Flag("--json"))
        {
            return true;
        }
        var value = Env("JSON");
        return value is not null && value is not ("0" or "false" or "no");
    }

    private static async Task PrintReportsAsync(IReadOnlyList<IngestReport> reports, bool asJson, TextWriter output)
    {
        if (asJson)
        {
            var payload = reports.Select(report => new Dictionary<string, object?>
            {
                ["source_id"] = report.SourceId,
                ["documents_ingested"] = report.DocumentsIngested,
                ["chunks_indexed"] = report.ChunksIndexed,
                ["duration_ms"] = report.DurationMs,
                ["embed_cache_hits"] = report.EmbedCacheHits,
                ["embed_cache_misses"] = report.EmbedCacheMisses,
                ["documents_changed"] = report.DocumentsChanged,
                ["documents_skipped"] = report.DocumentsSkipped,
                ["documents_deleted"] = report.DocumentsDeleted,
                ["documents_failed"] = report.DocumentsFailed,
                ["failures"] = report.Failures.Select(failure => new Dictionary<string, object?>
                {
                    ["uri"] = failure.Uri,
                    ["stage"] = failure.Stage,
                    ["error"] = failure.Error,
                }).ToArray(),
                ["error"] = report.Error,
                ["skipped"] = report.Skipped,
                ["reason"] = report.Reason,
                ["status"] = report.Status.ToString().ToLowerInvariant(),
            }).ToArray();
            await output.WriteLineAsync(JsonSerializer.Serialize(payload, PrettyJson)).ConfigureAwait(false);
            return;
        }
        foreach (var report in reports)
        {
            var line = FormattableString.Invariant(
                $"{(string.IsNullOrEmpty(report.SourceId) ? "?" : report.SourceId),-24} {report.Status.ToString().ToLowerInvariant(),-8} docs={report.DocumentsIngested} chunks={report.ChunksIndexed}");
            if (report.Skipped)
            {
                line += $" ({report.Reason})";
            }
            if (!string.IsNullOrEmpty(report.Error))
            {
                line += $" error={report.Error}";
            }
            await output.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    private static int ExitCode(IReadOnlyList<IngestReport> reports) =>
        reports.Any(report => report.Status is IngestStatus.Failed or IngestStatus.Partial) ? 1 : 0;

    private static string? Env(string name)
    {
        var value = Environment.GetEnvironmentVariable(Prefix + name);
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
