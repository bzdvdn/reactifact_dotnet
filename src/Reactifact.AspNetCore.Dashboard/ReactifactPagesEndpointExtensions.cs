using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>
/// Pluggable HTML pages and JSON companions for traces and contracts,
/// analogous to Python's <c>create_trace_router</c> and
/// <c>create_contracts_router</c>.
/// </summary>
public static class ReactifactPagesEndpointExtensions
{
    /// <summary>
    /// Maps the trace inspect surface under <paramref name="prefix"/>:
    /// <c>GET /traces</c> (HTML list), <c>GET /traces/{id}</c> (HTML run detail),
    /// <c>GET /api/traces</c>, <c>GET /api/traces/latest</c> and
    /// <c>GET /api/traces/{id}</c> (JSON).
    /// </summary>
    public static RouteGroupBuilder MapReactifactTracePages(
        this IEndpointRouteBuilder endpoints,
        ITraceStore store,
        string prefix = "",
        string title = "Reactifact traces",
        string? templateDirectory = null,
        IReadOnlyList<TraceColumn>? traceColumns = null,
        Func<HttpContext, string?>? ownerResolver = null,
        bool allowUnownedTraces = false,
        string? dashboardId = null,
        bool? requireAuthorization = null,
        TraceReadOptions? readOptions = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(store);
        var normalized = NormalizePrefix(prefix);
        var group = endpoints.MapGroup(normalized);
        MapTracePages(group, store, normalized, title, templateDirectory, traceColumns,
            ownerResolver, allowUnownedTraces, dashboardId, readOptions);
        EndpointSecurity.Apply(endpoints, group, requireAuthorization);
        return group;
    }

    /// <summary>
    /// Maps only the trace/session/HITL HTML pages, assets and UI JSON API
    /// (<c>/traces</c>, <c>/sessions</c>, <c>/api/ui/*</c>) without the
    /// compatibility <c>/api/traces</c> JSON aliases. <paramref name="basePath"/>
    /// controls URLs embedded in the rendered pages (useful when the host strips
    /// <c>URL_PREFIX</c> with <c>UsePathBase</c> and maps routes at the root).
    /// </summary>
    public static RouteGroupBuilder MapReactifactTraceUi(
        this IEndpointRouteBuilder endpoints,
        ITraceStore store,
        string? basePath = null,
        string title = "Reactifact traces",
        string? templateDirectory = null,
        IReadOnlyList<TraceColumn>? traceColumns = null,
        Func<HttpContext, string?>? ownerResolver = null,
        bool allowUnownedTraces = false,
        string? dashboardId = null,
        bool? requireAuthorization = null,
        string routePrefix = "",
        bool compatAliases = false,
        TraceReadOptions? readOptions = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(store);
        var normalizedRoute = NormalizePrefix(routePrefix);
        var group = endpoints.MapGroup(normalizedRoute);
        var effectiveBase = basePath is null ? normalizedRoute : NormalizePrefix(basePath);
        _ = title;
        UiTraceEndpointMapper.Map(group, store, effectiveBase, templateDirectory, traceColumns,
            ownerResolver, allowUnownedTraces, dashboardId, compatAliases, readOptions);
        EndpointSecurity.Apply(endpoints, group, requireAuthorization);
        return group;
    }

    /// <summary>
    /// Maps the contracts inspect surface under <paramref name="prefix"/>:
    /// <c>GET /contracts</c> (HTML page), <c>GET /api/contracts</c> (wiring JSON),
    /// <c>GET /contracts.md</c>, <c>GET /contracts/describe</c> and
    /// <c>GET /contracts/mermaid</c>.
    /// </summary>
    public static RouteGroupBuilder MapReactifactContractsPage(
        this IEndpointRouteBuilder endpoints,
        Application application,
        string prefix = "",
        string title = "Reactifact contracts",
        string? templateDirectory = null,
        bool? requireAuthorization = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(application);
        var normalized = NormalizePrefix(prefix);
        var group = endpoints.MapGroup(normalized);
        MapContractsPages(group, application, normalized, title, templateDirectory);
        EndpointSecurity.Apply(endpoints, group, requireAuthorization);
        return group;
    }

    internal static void MapTracePages(
        IEndpointRouteBuilder group,
        ITraceStore? store,
        string basePath,
        string title,
        string? templateDirectory = null,
        IReadOnlyList<TraceColumn>? traceColumns = null,
        Func<HttpContext, string?>? ownerResolver = null,
        bool allowUnownedTraces = false,
        string? dashboardId = null,
        TraceReadOptions? readOptions = null)
    {
        _ = title;
        var routes = UiTraceEndpointMapper.Map(group, store, basePath, templateDirectory, traceColumns,
            ownerResolver, allowUnownedTraces, dashboardId, false, readOptions);
        routes.MapGet("/api/traces", async (CancellationToken cancellationToken) =>
        {
            IReadOnlyList<RunTrace> traces = store is null
                ? []
                : await store.ListAsync(cancellationToken).ConfigureAwait(false);
            return Results.Json(traces, JsonDefaults.Options);
        });
        routes.MapGet("/api/traces/latest", async (CancellationToken cancellationToken) =>
        {
            var trace = store is null
                ? null
                : await store.LatestAsync(cancellationToken).ConfigureAwait(false);
            return trace is not null
                ? Results.Json(trace, JsonDefaults.Options)
                : Results.NotFound();
        });
        routes.MapGet("/api/traces/{id}", async (string id, CancellationToken cancellationToken) =>
        {
            var trace = store is null
                ? null
                : await store.GetAsync(id, cancellationToken).ConfigureAwait(false);
            return trace is not null
                ? Results.Json(trace, JsonDefaults.Options)
                : Results.NotFound();
        });
    }

    internal static void MapContractsPages(
        IEndpointRouteBuilder group,
        Application application,
        string basePath,
        string title,
        string? templateDirectory = null)
    {
        var routes = group is RouteGroupBuilder parent ? parent.MapGroup("") : group;
        if (routes is RouteGroupBuilder pageGroup)
        {
            pageGroup.AddEndpointFilter(async (invocationContext, next) =>
            {
                DashboardSecurityHeaders.Apply(invocationContext.HttpContext);
                return await next(invocationContext);
            });
        }
        routes.MapGet("/contracts", (HttpContext context) =>
            Results.Content(
                ContractsPageHtml.Render(
                    application, basePath, title, templateDirectory, DashboardSecurityHeaders.EnsureNonce(context)),
                "text/html; charset=utf-8"));
        routes.MapGet("/api/contracts", () =>
            Results.Json(application.Pipeline.Wiring(), JsonDefaults.Options));
        routes.MapGet("/contracts/describe", () =>
            Results.Text(application.Pipeline.Describe(), "text/plain"));
        routes.MapGet("/contracts/mermaid", () =>
            Results.Text(application.Pipeline.Mermaid(), "text/plain"));
        routes.MapGet("/contracts.md", () =>
            Results.Text(RenderMarkdown(application), "text/markdown; charset=utf-8"));
    }

    private static string RenderMarkdown(Application application)
    {
        var wiring = application.Pipeline.Wiring();
        var lines = new List<string>
        {
            $"# {wiring.Flow} contracts",
            "",
            $"- nodes: {wiring.Nodes.Count}",
            $"- edges: {wiring.Edges.Count}",
            $"- inputs: {wiring.Inputs.Count}",
            $"- outputs: {wiring.Outputs.Count}",
            "",
            "## Nodes",
            "",
            "| Node | Produces | Stage | Priority | Inputs |",
            "| --- | --- | --- | --- | --- |",
        };
        foreach (var node in wiring.Nodes)
        {
            var inputs = string.Join(", ", node.Inputs.Select(binding => $"{binding.Name}: {binding.Type} ({binding.Event})"));
            lines.Add($"| `{node.Name}` | `{node.Produces}` | {node.Stage ?? "—"} | {node.Priority} | {inputs} |");
        }
        lines.Add("");
        lines.Add("## Mermaid");
        lines.Add("");
        lines.Add("```mermaid");
        lines.Add(application.Pipeline.Mermaid());
        lines.Add("```");
        return string.Join("\n", lines);
    }

    private static string NormalizePrefix(string? prefix)
    {
        var trimmed = (prefix ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return "";
        }
        if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed;
        }
        return trimmed.TrimEnd('/');
    }
}
