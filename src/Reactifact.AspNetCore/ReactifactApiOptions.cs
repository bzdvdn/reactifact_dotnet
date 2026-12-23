namespace Reactifact.AspNetCore;

/// <summary>Options for <c>MapReactifact</c>.</summary>
public sealed class ReactifactApiOptions
{
    /// <summary>
    /// CLR type used to deserialize the <c>/run</c> and <c>/stream</c> seed
    /// body. When null it is inferred if the flow declares exactly one input type.
    /// </summary>
    public Type? SeedType { get; set; }

    /// <summary>Optional route prefix, for example <c>/api/reactifact</c>.</summary>
    public string PathPrefix { get; set; } = "";

    /// <summary>Optional trace store; when set the application saves traces there and <c>/traces</c> serves them.</summary>
    public ITraceStore? TraceStore { get; set; }

    /// <summary>Enable in-memory run traces when no <see cref="TraceStore"/> is supplied (default true).</summary>
    public bool CollectTraces { get; set; } = true;

    /// <summary>Include the full <see cref="RunTrace"/> in the <c>/run</c> response (default true).</summary>
    public bool IncludeTrace { get; set; } = true;

    /// <summary>Serve the embedded traces/contracts dashboard at <c>GET /ui</c> (default true).</summary>
    public bool EnableUi { get; set; } = true;
}
