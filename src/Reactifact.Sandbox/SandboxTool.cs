using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.Sandbox;

/// <summary>
/// Runs commands in an <see cref="ISandboxBackend"/> on behalf of an LLM
/// agent. Passing <c>backend</c> opens and closes an ephemeral isolated
/// sandbox per call; passing <c>sandbox</c> reuses an already-open session
/// owned by the caller.
/// </summary>
public sealed class SandboxTool
{
    private readonly ISandboxBackend? _backend;
    private readonly ISandbox? _sandbox;
    private readonly SandboxPolicy? _policy;
    private readonly IReadOnlyDictionary<string, string> _env;
    private readonly double? _timeout;

    /// <summary>Creates a sandbox tool.</summary>
    public SandboxTool(
        ISandboxBackend? backend = null,
        ISandbox? sandbox = null,
        SandboxPolicy? policy = null,
        string name = "run_in_sandbox",
        string? description = null,
        IReadOnlyDictionary<string, string>? env = null,
        bool destructive = false,
        double? timeout = null)
    {
        if ((backend is null) == (sandbox is null))
        {
            throw new ArgumentException("SandboxTool requires exactly one of backend or sandbox");
        }
        if (timeout is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _backend = backend;
        _sandbox = sandbox;
        _policy = policy;
        _env = env is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(env, StringComparer.Ordinal);
        _timeout = timeout;
        Name = name;
        Description = description ?? "Run a shell command inside an isolated sandbox workspace.";
        Destructive = destructive;
    }

    /// <summary>Tool name.</summary>
    public string Name { get; }

    /// <summary>Tool description.</summary>
    public string Description { get; }

    /// <summary>Whether the command is marked destructive.</summary>
    public bool Destructive { get; }

    /// <summary>JSON schema of the tool arguments.</summary>
    public string ParametersSchema =>
        """{"type":"object","properties":{"command":{"type":"string","description":"Shell command to execute inside the isolated sandbox; it runs with /bin/sh -lc in the sandbox workspace."},"cwd":{"type":["string","null"],"description":"Optional working directory inside the sandbox."},"timeout":{"type":["number","null"],"description":"Optional command timeout in seconds."}},"required":["command"],"additionalProperties":false}""";

    /// <summary>Executes a shell command in a sandbox.</summary>
    public async ValueTask<SandboxToolResult> ExecuteAsync(
        string command,
        string? cwd = null,
        double? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (timeout is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        }
        var close = false;
        ISandbox sandbox;
        if (_sandbox is not null)
        {
            sandbox = _sandbox;
        }
        else
        {
            sandbox = await _backend!.OpenAsync(_policy, cancellationToken).ConfigureAwait(false);
            close = true;
        }
        try
        {
            var result = await sandbox.RunAsync(
                command,
                cwd: cwd,
                timeout: timeout ?? _timeout,
                env: _env.Count > 0 ? _env : null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return new SandboxToolResult(FormatOutput(result), result);
        }
        finally
        {
            if (close)
            {
                await sandbox.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Wraps this tool as an <see cref="LLMTool"/> for <c>ToolLoop</c>.</summary>
    public LLMTool ToLLMTool()
    {
        return new LLMTool
        {
            Name = Name,
            Description = Description,
            ParametersSchema = ParametersSchema,
            Destructive = Destructive,
            Handler = async (argumentsJson, _, cancellationToken) =>
            {
                using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("command", out var commandElement) ||
                    commandElement.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidOperationException("sandbox tool requires a string 'command' argument");
                }
                var command = commandElement.GetString() ?? "";
                string? cwd = null;
                if (root.TryGetProperty("cwd", out var cwdElement) && cwdElement.ValueKind == JsonValueKind.String)
                {
                    cwd = cwdElement.GetString();
                }
                double? timeout = null;
                if (root.TryGetProperty("timeout", out var timeoutElement) && timeoutElement.ValueKind == JsonValueKind.Number)
                {
                    timeout = timeoutElement.GetDouble();
                }
                var output = await ExecuteAsync(command, cwd, timeout, cancellationToken).ConfigureAwait(false);
                return (object)new Dictionary<string, object?>
                {
                    ["ok"] = output.Ok,
                    ["text"] = output.Text,
                    ["result"] = output.Result,
                };
            },
        };
    }

    private static string FormatOutput(SandboxResult result)
    {
        var parts = new List<string>();
        if (result.Stdout.Length > 0)
        {
            parts.Add(result.Stdout);
        }
        if (result.Stderr.Length > 0)
        {
            parts.Add(result.Stderr);
        }
        if (result.OutputLimitExceeded)
        {
            parts.Add("[output limit exceeded]");
        }
        else if (result.TimedOut)
        {
            parts.Add("[command timed out]");
        }
        else if (result.ExitCode != 0)
        {
            parts.Add($"[exit code {result.ExitCode}]");
        }
        return string.Join("\n", parts);
    }
}
