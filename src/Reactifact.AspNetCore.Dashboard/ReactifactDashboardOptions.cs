namespace Reactifact.AspNetCore;

/// <summary>Options for <c>MapReactifactDashboard</c>: API options plus dashboard pages.</summary>
public class ReactifactDashboardOptions : ReactifactApiOptions
{
    /// <summary>
    /// Browser dashboard id used to namespace table column and saved view
    /// preferences in localStorage. Empty keeps the shared legacy keys.
    /// </summary>
    public string DashboardId { get; set; } = "";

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
    /// Show traces without an owner id to authenticated users. False by default
    /// so legacy unowned traces do not leak across tenants.
    /// </summary>
    public bool AllowUnownedTraces { get; set; }

    /// <summary>HTML page title for the traces dashboard (default <c>Reactifact traces</c>).</summary>
    public string Title { get; set; } = "Reactifact traces";

    /// <summary>HTML page title for the contracts page (default <c>Reactifact contracts</c>).</summary>
    public string ContractsTitle { get; set; } = "Reactifact contracts";

    /// <summary>Map the contracts HTML/JSON endpoints (default true).</summary>
    public bool MapContractsPage { get; set; } = true;

    /// <summary>Map the trace/session/HITL HTML and UI JSON endpoints (default true).</summary>
    public bool MapTracePages { get; set; } = true;
}
