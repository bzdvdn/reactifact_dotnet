using Microsoft.AspNetCore.Http;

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

    /// <summary>
    /// Optional browser dashboard id used to namespace table column and saved
    /// view preferences in localStorage. Empty keeps the historical shared keys.
    /// </summary>
    public string DashboardId { get; set; } = "";

    /// <summary>
    /// Optional trace store; when set the application saves traces there and <c>/traces</c> serves them.
    /// </summary>
    public ITraceStore? TraceStore { get; set; }

    /// <summary>Enable in-memory run traces when no <see cref="TraceStore"/> is supplied (default true).</summary>
    public bool CollectTraces { get; set; } = true;

    /// <summary>Include the full <see cref="RunTrace"/> in the <c>/run</c> response (default true).</summary>
    public bool IncludeTrace { get; set; } = true;

    /// <summary>
    /// Optional directory containing overrides for the embedded HTML/CSS pages
    /// (<c>traces.html</c>, <c>trace_run.html</c>, <c>sessions.html</c>,
    /// <c>session.html</c>, <c>hitl.html</c>, <c>contracts.html</c>, <c>app.css</c>).
    /// Files missing from the directory fall back to the embedded copies.
    /// </summary>
    public string? TemplateDirectory { get; set; }

    /// <summary>Optional artifact/timeline columns shown on the traces dashboard and returned as <c>fields</c>.</summary>
    public IReadOnlyList<TraceColumn> TraceColumns { get; set; } = [];

    /// <summary>
    /// Require an authorized user on all mapped endpoints. When null (default),
    /// authorization is required automatically if the host registered
    /// ASP.NET Core authorization services; set false to explicitly allow anonymous access.
    /// </summary>
    public bool? RequireAuthorization { get; set; }

    /// <summary>
    /// Include exception messages in HTTP error responses (default false; enable only for trusted development hosts).
    /// </summary>
    public bool ExposeErrorDetails { get; set; }

    /// <summary>
    /// Apply a default pattern-based <see cref="RegexRedactor"/> to trace text
    /// when the application has no redactor configured (default true).
    /// </summary>
    public bool RedactTraces { get; set; } = true;

    /// <summary>Maximum number of traces kept by the default in-memory store (default 1000).</summary>
    public int MaxInMemoryTraces { get; set; } = 1000;

    /// <summary>Maximum accepted HTTP request body size in bytes; 0 disables the check (default 1 MiB).</summary>
    public long MaxRequestBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Optional resolver for the current owner/principal id. Defaults to the
    /// authenticated user's name identifier/subject/name.
    /// </summary>
    public Func<HttpContext, string?>? OwnerResolver { get; set; }

    /// <summary>
    /// Show traces without an owner id to authenticated users. False by default
    /// so legacy unowned traces do not leak across tenants.
    /// </summary>
    public bool AllowUnownedTraces { get; set; }
}
