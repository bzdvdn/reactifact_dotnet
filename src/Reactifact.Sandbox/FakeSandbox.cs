using System.Collections.Concurrent;
using System.Diagnostics;

namespace Reactifact.Sandbox;

/// <summary>In-memory stand-in for a real sandbox; performs no OS execution.</summary>
public sealed class FakeSandbox : ISandbox
{
    private readonly FakeSandboxBackend _backend;
    private readonly ConcurrentDictionary<string, byte[]> _files;
    private readonly object _gate = new();

    internal FakeSandbox(
        FakeSandboxBackend backend,
        SandboxPolicy policy,
        IReadOnlyDictionary<string, object>? files)
    {
        _backend = backend;
        Policy = policy;
        Id = "fake-" + Guid.NewGuid().ToString("N")[..10];
        Backend = backend.Name;
        Image = policy is DockerSandboxPolicy docker ? docker.Image : "";
        _files = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        if (files is not null)
        {
            foreach (var pair in files)
            {
                _files[pair.Key] = ToBytes(pair.Value);
            }
        }
    }

    /// <summary>Unique session id.</summary>
    public string Id { get; }

    /// <summary>Backend name.</summary>
    public string Backend { get; }

    /// <summary>Effective policy.</summary>
    public SandboxPolicy Policy { get; }

    /// <summary>Image, when the policy is Docker-based.</summary>
    public string Image { get; }

    /// <summary>Whether the session was closed.</summary>
    public bool Closed { get; private set; }

    /// <summary>In-memory files written in this session.</summary>
    public IReadOnlyDictionary<string, byte[]> Files =>
        _files.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);

    /// <summary>Normalized argv of commands executed in this session.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Commands
    {
        get
        {
            lock (_gate)
            {
                return _commands.ToArray();
            }
        }
    }

    private readonly List<IReadOnlyList<string>> _commands = [];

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
        var effectiveCwd = string.IsNullOrEmpty(cwd) ? Policy.Workdir : cwd;
        var effectiveTimeout = timeout ?? Policy.Timeout;
        if (effectiveTimeout <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "sandbox timeout must be positive");
        }
        lock (_gate)
        {
            _commands.Add(argv);
        }
        var started = Stopwatch.GetTimestamp();
        object? raw;
        try
        {
            raw = await _backend.RespondAsync(this, argv, cancellationToken).ConfigureAwait(false);
            if (raw is Exception exception)
            {
                throw exception;
            }
        }
        catch
        {
            throw;
        }
        var result = Coerce(raw, argv);
        var elapsedMs = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1);
        return result with
        {
            Backend = Backend,
            SandboxId = Id,
            Image = Image,
            Command = result.Command.Count == 0 ? argv : result.Command,
            DurationMs = result.DurationMs <= 0 ? elapsedMs : result.DurationMs,
        };
    }

    /// <inheritdoc />
    public ValueTask<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (!_files.TryGetValue(path, out var data))
        {
            throw new FileNotFoundException(path);
        }
        return ValueTask.FromResult(data.ToArray());
    }

    /// <inheritdoc />
    public ValueTask WriteFileAsync(string path, object data, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _files[path] = ToBytes(data);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask CloseAsync()
    {
        Closed = true;
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => CloseAsync();

    internal void EnsureOpen()
    {
        if (Closed)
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

    private static SandboxResult Coerce(object? raw, IReadOnlyList<string> argv) => raw switch
    {
        null => new SandboxResult { Command = argv },
        SandboxResult result => result,
        string text => new SandboxResult { Command = argv, Stdout = text },
        int exitCode => new SandboxResult { Command = argv, ExitCode = exitCode },
        _ => throw new InvalidOperationException(
            $"FakeSandbox responder must return SandboxResult, string, int, an exception or null, got {raw.GetType().Name}"),
    };

    private static byte[] ToBytes(object data) => data switch
    {
        string text => System.Text.Encoding.UTF8.GetBytes(text),
        byte[] bytes => bytes.ToArray(),
        ReadOnlyMemory<byte> memory => memory.ToArray(),
        _ => throw new ArgumentException("sandbox file data must be a string or byte array", nameof(data)),
    };
}
