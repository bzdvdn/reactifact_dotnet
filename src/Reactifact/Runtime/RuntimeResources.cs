using System.Collections.Concurrent;

namespace Reactifact;

/// <summary>
/// Typed collaborator registry for a run: named resources by type or
/// <see cref="ResourceKey{T}"/>, string-keyed extras, an optional fallback
/// <see cref="IServiceProvider"/>, an injectable id factory and ownership of
/// disposable resources (closed LIFO).
/// </summary>
/// <remarks>
/// Resolution order for <see cref="Resolve{T}"/>/<see cref="GetService"/>:
/// typed registrations (including application/scenario overrides), then the
/// fallback <see cref="IServiceProvider"/>. Custom resources can still be
/// registered as typed resources without touching the service provider.
/// Collection mutations are thread-safe, but registrations are resolved live:
/// configure resources before starting concurrent runs (or use per-run
/// <see cref="RunConfig.ResourcesFactory"/> / immutable overrides) so an
/// in-flight run does not observe a mid-run registry change.
/// </remarks>
public sealed class RuntimeResources : IServiceProvider, IAsyncDisposable, IDisposable
{
    private readonly ConcurrentDictionary<object, object> _typed = new();
    private readonly object _ownedGate = new();
    private readonly List<object> _owned = [];
    private readonly object _extrasGate = new();
    private readonly Dictionary<string, object?> _extras = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ISource> _sources = new(StringComparer.Ordinal);
    private readonly AsyncLocal<RunOverlay?> _run = new();
    private IServiceProvider? _services;
    private IRedactor? _redactor;
    private GuardrailPolicy? _guardrails;
    private Microsoft.Extensions.Logging.ILoggerFactory? _loggerFactory;
    private Principal? _principal;
    private IAuthorizer? _authorizer;
    private Budget? _budget;
    private UsageTracker? _usageTracker;
    private Pricer? _pricer;
    private QuotaTracker? _quota;
    private volatile bool _frozen;
    private bool _disposed;

    /// <summary>Creates an empty registry with an optional fallback service provider and id factory.</summary>
    public RuntimeResources(IServiceProvider? services = null, Func<string, string>? idFactory = null)
    {
        _services = services;
        IdFactory = idFactory;
    }

    /// <summary>True after <see cref="Freeze"/>; further configuration mutations throw.</summary>
    public bool IsFrozen => _frozen;

    /// <summary>Freezes this registry against further configuration mutations (idempotent).</summary>
    public void Freeze() => _frozen = true;

    private void EnsureMutable()
    {
        if (_frozen)
        {
            throw new InvalidOperationException(
                "RuntimeResources is frozen after being attached to an Application; " +
                "configure it before building the application or use WithOverrides/ResourcesFactory per run.");
        }
    }

    /// <summary>Optional fallback service provider consulted after typed registrations.</summary>
    public IServiceProvider? Services
    {
        get => _services;
        private set
        {
            EnsureMutable();
            _services = value;
        }
    }

    /// <summary>Optional redactor applied to trace text (never to live context state).</summary>
    public IRedactor? Redactor
    {
        get => _redactor;
        set
        {
            EnsureMutable();
            _redactor = value;
        }
    }

    /// <summary>Optional guardrail policy applied to agent-produced artifacts before commit.</summary>
    public GuardrailPolicy? Guardrails
    {
        get => _guardrails;
        set
        {
            EnsureMutable();
            _guardrails = value;
        }
    }

    /// <summary>Optional injectable cost model for token usage accounting.</summary>
    public Pricer? Pricer
    {
        get => _run.Value?.Pricer ?? _pricer;
        set
        {
            if (_run.Value is { } active)
            {
                active.Pricer = value;
            }
            else
            {
                EnsureMutable();
                _pricer = value;
            }
        }
    }

    /// <summary>Optional cross-turn quota tracker checked at turn start and recorded by LLM calls.</summary>
    public QuotaTracker? Quota
    {
        get => _run.Value?.Quota ?? _quota;
        set
        {
            if (_run.Value is { } active)
            {
                active.Quota = value;
            }
            else
            {
                EnsureMutable();
                _quota = value;
            }
        }
    }

    /// <summary>
    /// Active per-turn budget. During a run this value is scoped to the
    /// async execution flow, so concurrent runs on one shared registry do not
    /// overwrite each other's budget. Assigning outside a run sets the default.
    /// </summary>
    public Budget? Budget
    {
        get => _run.Value is { } active ? active.Budget : _budget;
        set
        {
            if (_run.Value is { } active)
            {
                active.Budget = value;
            }
            else
            {
                EnsureMutable();
                _budget = value;
            }
        }
    }

    /// <summary>
    /// Per-turn token/cost usage accumulator. During a run this value is
    /// scoped to the async execution flow. Assigning outside a run sets the default.
    /// </summary>
    public UsageTracker? UsageTracker
    {
        get => _run.Value is { } active ? active.UsageTracker : _usageTracker;
        set
        {
            if (_run.Value is { } active)
            {
                active.UsageTracker = value;
            }
            else
            {
                EnsureMutable();
                _usageTracker = value;
            }
        }
    }

    /// <summary>
    /// Starts an isolated per-run scope for budget, usage, pricer and quota
    /// overlays. The overlay flows through async calls and parallel tasks,
    /// keeping concurrent runs on the same registry independent.
    /// </summary>
    internal IDisposable BeginRun(Budget budget, UsageTracker usage)
    {
        var previous = _run.Value;
        _run.Value = new RunOverlay
        {
            Budget = budget,
            UsageTracker = usage,
            Pricer = _pricer,
            Quota = _quota,
        };
        return new RunScope(this, previous);
    }

    /// <summary>Key a quota tracker counts against: the principal id when set, otherwise <c>default</c>.</summary>
    public string QuotaKey() => Principal?.Id ?? "default";

    /// <summary>Optional logger factory used by framework components during a run.</summary>
    public Microsoft.Extensions.Logging.ILoggerFactory? LoggerFactory
    {
        get => _loggerFactory;
        set
        {
            EnsureMutable();
            _loggerFactory = value;
        }
    }

    /// <summary>Registered query-time sources in registration order.</summary>
    public IReadOnlyList<ISource> Sources =>
        _sources.Values.OrderByDescending(source => source.Preferred).ToArray();

    /// <summary>Principal the run acts for (used with <see cref="Authorizer"/>).</summary>
    public Principal? Principal
    {
        get => _principal;
        set
        {
            EnsureMutable();
            _principal = value;
        }
    }

    /// <summary>Optional authorization policy enforced for run/create/update/delete/execute.</summary>
    public IAuthorizer? Authorizer
    {
        get => _authorizer;
        set
        {
            EnsureMutable();
            _authorizer = value;
        }
    }

    /// <summary>Whether the current principal may perform the action on the resource; always true without a policy.</summary>
    public bool Can(string action, string resource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        return Authorizer is null || Authorizer.Authorize(Principal, action, resource);
    }

    /// <summary>Throws <see cref="AuthorizationError"/> when the current principal is denied.</summary>
    public void RequireAuthorized(string action, string resource)
    {
        if (!Can(action, resource))
        {
            throw new AuthorizationError(action, resource, Principal);
        }
    }

    /// <summary>Creates a focused authorization collaborator bound to this registry.</summary>
    public Access CreateAccess() => new(Authorizer, Principal);

    /// <summary>
    /// Optional factory for artifact ids created without an explicit id
    /// (receives the artifact type prefix). When null, content-addressed
    /// <see cref="AutoIds"/> is used.
    /// </summary>
    public Func<string, string>? IdFactory { get; }

    /// <summary>Creates a deterministic counter-based id factory scoped to this instance.</summary>
    /// <param name="prefix">Id prefix, default <c>id</c>.</param>
    public static Func<string, string> CounterIdFactory(string prefix = "id")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var counter = 0;
        return name => $"{prefix}:{name}:{Interlocked.Increment(ref counter)}";
    }

    /// <summary>Registers a resource under its CLR type (overwriting a previous registration).</summary>
    /// <param name="instance">Resource instance.</param>
    /// <param name="owned">When true, <see cref="DisposeAsync"/> closes the instance.</param>
    public T Register<T>(T instance, bool owned = false) where T : class
    {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(instance);
        _typed[typeof(T)] = instance;
        if (owned)
        {
            lock (_ownedGate)
            {
                _owned.Add(instance);
            }
        }
        return instance;
    }

    /// <summary>Registers a resource under a typed <see cref="ResourceKey{T}"/>.</summary>
    /// <param name="key">Typed resource key.</param>
    /// <param name="instance">Resource instance.</param>
    /// <param name="owned">When true, <see cref="DisposeAsync"/> closes the instance.</param>
    public T Register<T>(ResourceKey<T> key, T instance, bool owned = false) where T : class
    {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(instance);
        _typed[key] = instance;
        if (owned)
        {
            lock (_ownedGate)
            {
                _owned.Add(instance);
            }
        }
        return instance;
    }

    /// <summary>Resolves a typed resource or fallback service, or returns null when absent.</summary>
    public T? TryGet<T>() where T : class => Resolve<T>();

    /// <summary>Resolves a typed resource or fallback service, or returns null when absent.</summary>
    public T? Resolve<T>() where T : class => (T?)GetService(typeof(T));

    /// <summary>Resolves a typed resource or fallback service, or returns null when absent.</summary>
    public T? Get<T>() where T : class => Resolve<T>();

    /// <summary>Resolves a required typed resource or fallback service.</summary>
    /// <exception cref="MissingResourceException">The resource is not registered.</exception>
    public T Require<T>() where T : class =>
        Resolve<T>() ?? throw new MissingResourceException(typeof(T));

    /// <summary>Returns the resource registered under a typed key, or null.</summary>
    public T? Get<T>(ResourceKey<T> key) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        return _typed.TryGetValue(key, out var value) ? (T)value : null;
    }

    /// <summary>Returns the resource registered under a typed key, or null.</summary>
    public T? TryGet<T>(ResourceKey<T> key) where T : class => Get(key);

    /// <summary>Returns the resource registered under a typed key or throws.</summary>
    /// <exception cref="MissingResourceException">The keyed resource is not registered.</exception>
    public T Require<T>(ResourceKey<T> key) where T : class =>
        Get(key) ?? throw new MissingResourceException(key.ToString());

    /// <summary>True when a typed registration or fallback service can be resolved for <typeparamref name="T"/>.</summary>
    public bool Has<T>() where T : class => Resolve<T>() is not null;

    /// <summary>True when a resource is registered under the typed key.</summary>
    public bool Has<T>(ResourceKey<T> key) where T : class => Get(key) is not null;

    /// <summary>Registers a query-time source by its <see cref="ISource.SourceId"/> (overwrites duplicates).</summary>
    public T RegisterSource<T>(T source) where T : class, ISource
    {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.SourceId);
        _sources[source.SourceId] = source;
        return source;
    }

    /// <summary>Registers a query-time source by its source id.</summary>
    public ISource RegisterSource(ISource source)
    {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.SourceId);
        _sources[source.SourceId] = source;
        return source;
    }

    /// <summary>Resolves a registered source by id, or null when absent.</summary>
    public ISource? GetSource(string sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        return _sources.TryGetValue(sourceId, out var source) ? source : null;
    }

    /// <summary>Stores a string-keyed extra value.</summary>
    public void Set(string name, object? value)
    {
        EnsureMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_extrasGate)
        {
            _extras[name] = value;
        }
    }

    /// <summary>Reads a string-keyed extra value, or null when absent.</summary>
    public object? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_extrasGate)
        {
            return _extras.TryGetValue(name, out var value) ? value : null;
        }
    }

    /// <summary>Registered keys (CLR types and <see cref="ResourceKey{T}"/> instances) in registration order.</summary>
    public IReadOnlyList<object> Registered => _typed.Keys.ToArray();

    /// <summary>Registered CLR type keys only (excluding <see cref="ResourceKey{T}"/> keys).</summary>
    public IReadOnlyList<Type> RegisteredTypes => _typed.Keys.OfType<Type>().ToArray();

    /// <summary>Values of every typed registration (read-only introspection).</summary>
    public IReadOnlyList<object> Values() => _typed.Values.ToArray();

    /// <summary>Returns a shallow copy with one typed override; the original registry is unchanged.</summary>
    public RuntimeResources WithOverride<T>(T instance) where T : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        return WithOverrides(new Dictionary<Type, object> { [typeof(T)] = instance });
    }

    /// <summary>Returns a shallow copy with typed overrides; owned resources are not transferred to the copy.</summary>
    public RuntimeResources WithOverrides(IReadOnlyDictionary<Type, object> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        var copy = Clone();
        foreach (var pair in overrides)
        {
            copy._typed[pair.Key] = pair.Value;
        }
        return copy;
    }

    /// <summary>Returns a shallow copy whose fallback service provider is replaced; original is unchanged.</summary>
    public RuntimeResources WithServices(IServiceProvider? services)
    {
        var copy = Clone();
        copy.Services = services;
        return copy;
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceType == typeof(RuntimeResources) || serviceType == typeof(IServiceProvider))
        {
            return this;
        }
        if (_typed.TryGetValue(serviceType, out var typed))
        {
            return typed;
        }
        return Services?.GetService(serviceType);
    }

    /// <summary>Builds resources in a scope and disposes them when the scope leaves.</summary>
    public static ResourceScope OpenScope(Func<RuntimeResources> factory) => ResourceScope.Create(factory);

    /// <summary>Builds resources asynchronously in a scope and disposes them when the scope leaves.</summary>
    public static Task<ResourceScope> OpenScopeAsync(Func<Task<RuntimeResources>> factory) =>
        ResourceScope.CreateAsync(factory);

    /// <summary>Closes owned resources in reverse registration order (async closers first, then sync).</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        await CloseAllAsync().ConfigureAwait(false);
    }

    /// <summary>Synchronously closes owned resources in reverse registration order.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        CloseAllAsync().GetAwaiter().GetResult();
    }

    private async Task CloseAllAsync()
    {
        object[] owned;
        lock (_ownedGate)
        {
            owned = _owned.ToArray();
            _owned.Clear();
        }
        var errors = new List<Exception>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (var index = owned.Length - 1; index >= 0; index--)
        {
            var resource = owned[index];
            if (!seen.Add(resource))
            {
                continue;
            }
            try
            {
                switch (resource)
                {
                    case IAsyncDisposable asyncDisposable:
                        await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                        break;
                    case IDisposable disposable:
                        disposable.Dispose();
                        break;
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }
        if (errors.Count > 0)
        {
            throw new AggregateException("failed to close runtime resources", errors);
        }
    }

    /// <summary>Returns a shallow copy whose trace redactor is replaced.</summary>
    public RuntimeResources WithRedactor(IRedactor? redactor)
    {
        var copy = Clone();
        copy.Redactor = redactor;
        return copy;
    }

    private RuntimeResources Clone()
    {
        var copy = new RuntimeResources(_services, IdFactory)
        {
            _redactor = _redactor,
            _guardrails = _guardrails,
            _principal = _principal,
            _authorizer = _authorizer,
            _loggerFactory = _loggerFactory,
            _pricer = _pricer,
            _quota = _quota,
            _budget = _budget,
            _usageTracker = _usageTracker,
        };
        foreach (var pair in _typed)
        {
            copy._typed[pair.Key] = pair.Value;
        }
        lock (_extrasGate)
        {
            foreach (var pair in _extras)
            {
                copy._extras[pair.Key] = pair.Value;
            }
        }
        foreach (var pair in _sources)
        {
            copy._sources[pair.Key] = pair.Value;
        }
        return copy;
    }

    private sealed class RunOverlay
    {
        public Budget? Budget { get; set; }
        public UsageTracker? UsageTracker { get; set; }
        public Pricer? Pricer { get; set; }
        public QuotaTracker? Quota { get; set; }
    }

    private sealed class RunScope(RuntimeResources owner, RunOverlay? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            owner._run.Value = previous;
        }
    }
}
