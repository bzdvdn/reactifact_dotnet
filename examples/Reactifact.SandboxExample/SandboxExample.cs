using System.Text.Json;
using Reactifact.Sandbox;

namespace Reactifact.SandboxExample;

/// <summary>
/// Backend-neutral sandbox example: write a Python snippet into a fresh
/// sandbox, run it, parse JSON output into a typed CodeResult. No fallback to
/// in-process execution; the default CLI backend is a deterministic fake, use
/// <c>--backend docker</c> for real Docker/Podman isolation.
/// </summary>
public static class SandboxExample
{
    /// <summary>Default compound-growth Python snippet.</summary>
    public const string DefaultCode = """
        import json
        principal = 1000
        rate = 0.08
        years = 5
        future_value = round(principal * (1 + rate) ** years, 2)
        print(json.dumps({
            "principal": principal,
            "rate": rate,
            "years": years,
            "future_value": future_value,
        }))
        """;

    /// <summary>Default demo task.</summary>
    public static readonly CodeTask DefaultTask = new();

    /// <summary>Builds the CodeTask → sandbox → CodeResult flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("sandbox-demo");
        var task = flow.Input<CodeTask>();
        var result = flow.Node<CodeResult>(
            "run_code",
            async ctx =>
            {
                var data = ctx.Get<CodeTask>("task").Data;
                var backend = ctx.Resources.Require<ISandboxBackend>();
                await using var sandbox = await backend.OpenAsync(cancellationToken: ctx.CancellationToken).ConfigureAwait(false);
                await sandbox.WriteFileAsync("/workspace/task.py", data.Code, ctx.CancellationToken).ConfigureAwait(false);
                var run = await sandbox.RunAsync(
                    new[] { "python", "/workspace/task.py" },
                    timeout: 30.0,
                    cancellationToken: ctx.CancellationToken).ConfigureAwait(false);
                return new CodeResult(
                    data.Title,
                    run.ExitCode,
                    run.Stdout,
                    run.Stderr,
                    run.ExitCode == 0 ? ParseOutput(run.Stdout) : null);
            },
            Inputs.Of(("task", task)));
        flow.Output(result);
        return flow;
    }

    /// <summary>Builds the application with a concrete sandbox backend.</summary>
    public static Application BuildApplication(ISandboxBackend backend, bool traces = true)
    {
        ArgumentNullException.ThrowIfNull(backend);
        return BuildFlow().BuildApplication(new RunConfig
        {
            Resources = SandboxResources.Create(backend),
            Traces = traces,
        });
    }

    /// <summary>Runs the example pipeline with a concrete backend.</summary>
    public static Task<RunResult> RunTaskAsync(CodeTask? task, ISandboxBackend backend, bool traces = true) =>
        BuildApplication(backend, traces).RunAsync(task ?? DefaultTask);

    /// <summary>Runs the CLI.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.SandboxExample — run Python in an isolated sandbox

                Usage:
                  dotnet run --project examples/Reactifact.SandboxExample -- [--backend fake|docker]
                      [--runtime docker|podman] [--image python:3.12-slim] [--json]
                """).ConfigureAwait(false);
            return 0;
        }
        var backendName = ValueOf(args, "--backend") ?? "fake";
        var runtime = ValueOf(args, "--runtime") ?? "docker";
        var image = ValueOf(args, "--image") ?? "python:3.12-slim";
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        ISandboxBackend backend;
        if (string.Equals(backendName, "docker", StringComparison.OrdinalIgnoreCase))
        {
            backend = new DockerSandboxBackend(runtime, defaultPolicy: new DockerSandboxPolicy { Image = image, Timeout = 30.0 });
        }
        else if (string.Equals(backendName, "fake", StringComparison.OrdinalIgnoreCase))
        {
            backend = new FakeSandboxBackend(responder: (sandbox, argv) =>
            {
                if (argv.Count >= 2 && argv[0] == "python" && argv[1] == "/workspace/task.py")
                {
                    var code = sandbox.Files.TryGetValue("/workspace/task.py", out var bytes)
                        ? System.Text.Encoding.UTF8.GetString(bytes)
                        : "";
                    _ = code;
                    return ValueTask.FromResult<object?>(new SandboxResult
                    {
                        ExitCode = 0,
                        Stdout = """{"principal": 1000, "future_value": 1469.33}""",
                    });
                }
                return ValueTask.FromResult<object?>(new SandboxResult { ExitCode = 0 });
            });
        }
        else
        {
            await error.WriteLineAsync($"unknown backend '{backendName}' (use fake or docker)").ConfigureAwait(false);
            return 2;
        }
        try
        {
            var run = await RunTaskAsync(DefaultTask, backend).ConfigureAwait(false);
            var result = run.Context.Latest<CodeResult>()?.Data;
            if (result is null)
            {
                await error.WriteLineAsync("The flow produced no CodeResult.").ConfigureAwait(false);
                return 1;
            }
            if (json)
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                    .ConfigureAwait(false);
                return result.ExitCode == 0 ? 0 : 1;
            }
            await output.WriteLineAsync($"task: {result.Title}").ConfigureAwait(false);
            await output.WriteLineAsync($"exit_code: {result.ExitCode}").ConfigureAwait(false);
            await output.WriteLineAsync($"stdout: {result.Stdout.Trim()}").ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(result.Stderr))
            {
                await output.WriteLineAsync($"stderr: {result.Stderr.Trim()}").ConfigureAwait(false);
            }
            if (result.Output is not null)
            {
                await output.WriteLineAsync($"output: {JsonSerializer.Serialize(result.Output, JsonDefaults.Options)}").ConfigureAwait(false);
            }
            await output.WriteLineAsync($"trace spans: {run.Trace?.Spans.Count ?? 0}").ConfigureAwait(false);
            return result.ExitCode == 0 ? 0 : 1;
        }
        catch (SandboxUnavailable ex)
        {
            await error.WriteLineAsync($"Sandbox unavailable: {ex.Message}\nStart Docker/Podman (or pass --runtime) and ensure the image ('{image}') can be pulled.").ConfigureAwait(false);
            return 2;
        }
        catch (SandboxError ex)
        {
            await error.WriteLineAsync($"Sandbox failed: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (NodeExecutionException ex) when (ex.InnerException is SandboxUnavailable unavailable)
        {
            await error.WriteLineAsync($"Sandbox unavailable: {unavailable.Message}\nStart Docker/Podman (or pass --runtime) and ensure the image ('{image}') can be pulled.").ConfigureAwait(false);
            return 2;
        }
        catch (NodeExecutionException ex) when (ex.InnerException is SandboxError sandboxError)
        {
            await error.WriteLineAsync($"Sandbox failed: {sandboxError.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    private static IReadOnlyDictionary<string, object?>? ParseOutput(string stdout)
    {
        try
        {
            using var document = JsonDocument.Parse(stdout);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(
                    property => property.Name,
                    property => (object?)property.Value.Clone(),
                    StringComparer.Ordinal)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ValueOf(string[] args, string option)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], option, StringComparison.Ordinal))
            {
                return index + 1 < args.Length ? args[index + 1] : null;
            }
            if (args[index].StartsWith(option + "=", StringComparison.Ordinal))
            {
                return args[index][(option.Length + 1)..];
            }
        }
        return null;
    }
}
