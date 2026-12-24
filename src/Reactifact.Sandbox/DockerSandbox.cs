using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Reactifact.Sandbox;

/// <summary>One running Docker/Podman container managed by a <see cref="DockerSandboxBackend"/>.</summary>
public sealed partial class DockerSandbox : ISandbox
{
    private readonly DockerSandboxBackend _backend;
    private readonly string _containerId;
    private bool _closed;

    internal DockerSandbox(
        DockerSandboxBackend backend,
        string name,
        DockerSandboxPolicy policy,
        string containerId)
    {
        _backend = backend;
        Id = name;
        Policy = policy;
        _containerId = containerId;
    }

    /// <summary>Container/session name.</summary>
    public string Id { get; }

    /// <summary>Runtime name (<c>docker</c> or <c>podman</c>).</summary>
    public string Backend => _backend.Name;

    /// <summary>Effective Docker policy.</summary>
    public SandboxPolicy Policy { get; }

    /// <summary>Container image.</summary>
    public string Image => ((DockerSandboxPolicy)Policy).Image;

    /// <summary>Container id returned by the runtime.</summary>
    public string ContainerId => _containerId;

    /// <summary>Whether the container was closed.</summary>
    public bool Closed => _closed;

    /// <inheritdoc />
    public async ValueTask<SandboxResult> RunAsync(
        object command,
        string? cwd = null,
        double? timeout = null,
        IReadOnlyDictionary<string, string>? env = null,
        object? stdin = null,
        CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var argv = Normalize(command);
        var workdir = string.IsNullOrWhiteSpace(cwd) ? Policy.Workdir : cwd;
        if (workdir.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("sandbox cwd cannot contain NUL", nameof(cwd));
        }
        var effectiveTimeout = timeout ?? Policy.Timeout;
        if (effectiveTimeout <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "sandbox timeout must be positive");
        }
        var envMap = env ?? new Dictionary<string, string>();
        foreach (var pair in envMap)
        {
            if (!EnvKeyRegex().IsMatch(pair.Key))
            {
                throw new ArgumentException($"invalid sandbox environment key '{pair.Key}'", nameof(env));
            }
            if ((pair.Value ?? "").Contains('\0', StringComparison.Ordinal))
            {
                throw new ArgumentException($"sandbox environment value for '{pair.Key}' has NUL", nameof(env));
            }
        }
        var stdinBytes = ToBytes(stdin);
        var args = new List<string> { "exec" };
        if (stdinBytes is not null)
        {
            args.Add("-i");
        }
        args.AddRange(["--workdir", workdir]);
        foreach (var pair in envMap.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            args.AddRange(["--env", $"{pair.Key}={pair.Value}"]);
        }
        args.Add(Id);
        args.AddRange(argv);

        var started = Stopwatch.GetTimestamp();
        try
        {
            var (code, stdout, stderr) = await _backend.RunCliAsync(
                args,
                input: stdinBytes,
                timeout: effectiveTimeout,
                maxOutputBytes: Policy.MaxOutputBytes,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            var elapsed = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
            var outText = Clip(Encoding.UTF8.GetString(stdout), Policy.MaxOutputChars, out var outClip);
            var errText = Clip(Encoding.UTF8.GetString(stderr), Policy.MaxOutputChars, out var errClip);
            return new SandboxResult
            {
                Command = argv,
                ExitCode = code,
                Stdout = outText,
                Stderr = errText,
                DurationMs = elapsed,
                Truncated = outClip || errClip,
                Backend = Backend,
                SandboxId = Id,
                Image = Image,
            };
        }
        catch (TimeoutException)
        {
            await CloseAsync().ConfigureAwait(false);
            var elapsed = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
            return new SandboxResult
            {
                Command = argv,
                ExitCode = 124,
                Stderr = $"command timed out after {effectiveTimeout} s",
                DurationMs = elapsed,
                TimedOut = true,
                Backend = Backend,
                SandboxId = Id,
                Image = Image,
            };
        }
        catch (SandboxError ex) when (ex.Message.StartsWith("command output exceeded", StringComparison.Ordinal))
        {
            await CloseAsync().ConfigureAwait(false);
            var elapsed = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
            return new SandboxResult
            {
                Command = argv,
                ExitCode = 137,
                Stderr = ex.Message,
                DurationMs = elapsed,
                Truncated = true,
                OutputLimitExceeded = true,
                Backend = Backend,
                SandboxId = Id,
                Image = Image,
            };
        }
    }

    /// <inheritdoc />
    public async ValueTask<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var (code, stdout, stderr) = await _backend.RunCliAsync(
            ["exec", Id, "sh", "-lc", "cat -- \"$1\"", "reactifact", path],
            timeout: Policy.Timeout,
            maxOutputBytes: Policy.MaxOutputBytes,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            var detail = Encoding.UTF8.GetString(stderr).Trim();
            throw new SandboxError($"could not read '{path}' from sandbox '{Id}': {(detail.Length > 0 ? detail : $"exit code {code}")}");
        }
        return stdout;
    }

    /// <inheritdoc />
    public async ValueTask WriteFileAsync(string path, object data, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var payload = data switch
        {
            string text => Encoding.UTF8.GetBytes(text),
            byte[] bytes => bytes,
            ReadOnlyMemory<byte> memory => memory.ToArray(),
            _ => throw new ArgumentException("sandbox file data must be a string or byte array", nameof(data)),
        };
        var args = new List<string>
        {
            "exec", "-i", Id, "sh", "-lc",
            "mkdir -p -- \"$(dirname -- \"$1\")\" && cat > \"$1\"", "reactifact", path,
        };
        var (code, _, stderr) = await _backend.RunCliAsync(
            args,
            input: payload,
            timeout: Policy.Timeout,
            maxOutputBytes: Policy.MaxOutputBytes,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            var detail = Encoding.UTF8.GetString(stderr).Trim();
            throw new SandboxError($"could not write '{path}' in sandbox '{Id}': {(detail.Length > 0 ? detail : $"exit code {code}")}");
        }
    }

    /// <inheritdoc />
    public async ValueTask CloseAsync()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        await _backend.CleanupAsync(Id).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => CloseAsync();

    private void EnsureOpen()
    {
        if (_closed)
        {
            throw new SandboxClosed($"sandbox '{Id}' is closed");
        }
    }

    private static IReadOnlyList<string> Normalize(object command) => command switch
    {
        string shell => SandboxCommands.Normalize(shell),
        IReadOnlyList<string> argv => SandboxCommands.Normalize(argv),
        _ => throw new ArgumentException("sandbox command must be a string or argv list", nameof(command)),
    };

    private static byte[]? ToBytes(object? stdin) => stdin switch
    {
        null => null,
        string text => Encoding.UTF8.GetBytes(text),
        byte[] bytes => bytes,
        ReadOnlyMemory<byte> memory => memory.ToArray(),
        _ => throw new ArgumentException("sandbox stdin must be a string or byte array", nameof(stdin)),
    };

    private static string Clip(string text, int limit, out bool clipped)
    {
        if (text.Length <= limit)
        {
            clipped = false;
            return text;
        }
        clipped = true;
        return $"{text[..limit]}\n…[truncated {text.Length - limit} chars]";
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex EnvKeyRegex();
}
