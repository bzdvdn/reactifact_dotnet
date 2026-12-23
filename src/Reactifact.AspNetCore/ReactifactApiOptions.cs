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

    /// <summary>
    /// Optional directory containing overrides for the embedded HTML/CSS pages
    /// (<c>layout.html</c>, <c>traces.html</c>, <c>trace_run.html</c>,
    /// <c>contracts.html</c>, <c>dashboard.html</c>, fragment templates, <c>app.css</c>).
    /// Files missing from the directory fall back to the embedded copies.
    /// </summary>
    public string? TemplateDirectory { get; set; }

    /// <summary>Optional artifact/timeline columns shown on the traces dashboard and returned as <c>fields</c>.</summary>
    public IReadOnlyList<TraceColumn> TraceColumns { get; set; } = [];
}
