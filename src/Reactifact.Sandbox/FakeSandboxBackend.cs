namespace Reactifact.Sandbox;

/// <summary>Deterministic in-memory sandbox backend for tests and dry runs.</summary>
public sealed class FakeSandboxBackend : ISandboxBackend
{
    private readonly Queue<object?> _responses = new();
    private readonly List<FakeSandbox> _sessions = [];
    private readonly object _gate = new();

    /// <summary>Creates a fake backend.</summary>
    /// <param name="available">When false, <see cref="OpenAsync"/> throws <see cref="SandboxUnavailable"/>.</param>
    /// <param name="responder">Optional async responder receiving sandbox and normalized argv.</param>
    /// <param name="responses">Optional queue of scripted responses (SandboxResult, string, int, exception or null).</param>
    /// <param name="files">Initial files copied into every opened sandbox.</param>
    /// <param name="defaultPolicy">Policy used when <c>policy</c> is null.</param>
    public FakeSandboxBackend(
        bool available = true,
        Func<FakeSandbox, IReadOnlyList<string>, ValueTask<object?>>? responder = null,
        IEnumerable<object?>? responses = null,
        IReadOnlyDictionary<string, object>? files = null,
        SandboxPolicy? defaultPolicy = null)
    {
        Available = available;
        Responder = responder;
        Responses = responses?.ToArray() ?? [];
        Files = files ?? new Dictionary<string, object>(StringComparer.Ordinal);
        DefaultPolicy = defaultPolicy ?? new SandboxPolicy();
    }

    /// <summary>Backend name (<c>fake</c>).</summary>
    public string Name => "fake";

    /// <summary>Accepted policy type (<see cref="SandboxPolicy"/>).</summary>
    public Type PolicyType => typeof(SandboxPolicy);

    /// <summary>Whether <see cref="OpenAsync"/> succeeds.</summary>
    public bool Available { get; set; }

    /// <summary>Optional async responder.</summary>
    public Func<FakeSandbox, IReadOnlyList<string>, ValueTask<object?>>? Responder { get; set; }

    /// <summary>Scripted responses consumed in order when no responder is set.</summary>
    public IReadOnlyList<object?> Responses
    {
        get
        {
            lock (_gate)
            {
                return _responses.ToArray();
            }
        }
        init
        {
            lock (_gate)
            {
                _responses.Clear();
                if (value is not null)
                {
                    foreach (var item in value)
                    {
                        _responses.Enqueue(item);
                    }
                }
            }
        }
    }

    /// <summary>Initial files copied into every opened sandbox.</summary>
    public IReadOnlyDictionary<string, object> Files { get; init; }

    /// <summary>Default policy.</summary>
    public SandboxPolicy DefaultPolicy { get; init; }

    /// <summary>Sessions opened by this backend in order.</summary>
    public IReadOnlyList<FakeSandbox> Sessions
    {
        get
        {
            lock (_gate)
            {
                return _sessions.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<ISandbox> OpenAsync(SandboxPolicy? policy = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Available)
        {
            throw new SandboxUnavailable("fake sandbox backend is unavailable");
        }
        var selected = policy ?? DefaultPolicy;
        if (selected is not SandboxPolicy)
        {
            throw new ArgumentException("FakeSandboxBackend requires SandboxPolicy", nameof(policy));
        }
        var sandbox = new FakeSandbox(this, selected, Files);
        lock (_gate)
        {
            _sessions.Add(sandbox);
        }
        return ValueTask.FromResult<ISandbox>(sandbox);
    }

    internal ValueTask<object?> RespondAsync(FakeSandbox sandbox, IReadOnlyList<string> argv, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Responder is not null)
        {
            return Responder(sandbox, argv);
        }
        lock (_gate)
        {
            if (_responses.Count > 0)
            {
                return ValueTask.FromResult(_responses.Dequeue());
            }
        }
        return ValueTask.FromResult<object?>(null);
    }
}
