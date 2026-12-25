using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>Maps the Python-parity trace dashboard pages, assets and JSON API.</summary>
internal static class UiTraceEndpointMapper
{
    private const long MaxUiRequestBodyBytes = 256 * 1024;

    public static IEndpointRouteBuilder Map(
        IEndpointRouteBuilder group,
        ITraceStore? store,
        string basePath,
        string? templateDirectory,
        IReadOnlyList<TraceColumn>? columns = null,
        Func<HttpContext, string?>? ownerResolver = null,
        bool allowUnownedTraces = false,
        string? dashboardId = null)
    {
        var safeStore = store ?? new InMemoryTraceStore(1000);
        var service = new UiTraceService(safeStore, columns);
        var baseUrl = (basePath ?? "").TrimEnd('/');
        var routes = group is RouteGroupBuilder parent ? parent.MapGroup("") : group;
        if (routes is RouteGroupBuilder routeGroup)
        {
            routeGroup.AddEndpointFilter(async (invocationContext, next) =>
            {
                var httpContext = invocationContext.HttpContext;
                DashboardSecurityHeaders.Apply(httpContext.Response);
                var owner = PrincipalResolver.Resolve(httpContext, ownerResolver);
                using var scope = TraceAccessScope.Enter(owner, allowUnownedTraces);
                return await next(invocationContext);
            });
        }

        routes.MapGet("/traces/assets/app.css", () =>
            Results.Text(HtmlTemplates.LoadRaw("app.css", templateDirectory), "text/css; charset=utf-8"));
        routes.MapGet("/traces/assets/favicon.svg", () =>
            Results.Text(HtmlTemplates.LoadRaw("favicon.svg", templateDirectory), "image/svg+xml"));

        routes.MapGet("/traces", () => Html(HtmlTemplates.Render("traces.html",
            new Dictionary<string, string>
            {
                ["BASE"] = baseUrl,
                ["DASHBOARD_ID"] = JsonSerializer.Serialize(dashboardId ?? ""),
            }, templateDirectory)));
        routes.MapGet("/sessions", () => Html(HtmlTemplates.Render("sessions.html",
            new Dictionary<string, string> { ["BASE"] = baseUrl }, templateDirectory)));
        routes.MapGet("/hitl", () => Html(HtmlTemplates.Render("hitl.html",
            new Dictionary<string, string> { ["BASE"] = baseUrl }, templateDirectory)));
        routes.MapGet("/sessions/{id}", (string id) =>
        {
            if (service.Timeline(id) is null)
            {
                return Results.NotFound();
            }
            return Html(HtmlTemplates.Render("session.html", new Dictionary<string, string>
            {
                ["BASE"] = baseUrl,
                ["SESSION_ID"] = JsonSerializer.Serialize(id),
            }, templateDirectory));
        });
        routes.MapGet("/traces/{id}", (string id) =>
        {
            if (service.Find(id) is null)
            {
                return Results.NotFound();
            }
            return Html(HtmlTemplates.Render("trace_run.html", new Dictionary<string, string>
            {
                ["BASE"] = baseUrl,
                ["RUN_ID"] = JsonSerializer.Serialize(id),
            }, templateDirectory));
        });

        routes.MapGet("/api/ui/columns", () => Json(service.ListColumns()));
        routes.MapGet("/api/columns", () => Json(service.ListColumns()));
        routes.MapGet("/api/ui/traces", (HttpContext context) => Json(service.ListTraces(context.Request.Query)));
        routes.MapGet("/api/ui/traces/export", (HttpContext context) => Export(service, context.Request.Query, columns));
        routes.MapGet("/api/ui/traces/{id}", (string id, HttpContext context) =>
        {
            var limit = ParseNullableInt(context.Request.Query["span_limit"]) ?? 500;
            var offset = ParseInt(context.Request.Query["span_offset"], 0);
            var trace = service.GetTrace(id, limit, offset);
            return trace is null ? Results.NotFound() : Json(trace);
        });
        routes.MapDelete("/api/ui/traces/{id}", (string id) =>
            service.DeleteTrace(id) ? Json(new Dictionary<string, object?> { ["deleted"] = 1 }) : Results.NotFound());
        routes.MapGet("/api/ui/traces/{id}/tags", (string id) =>
            service.Find(id) is null
                ? Results.NotFound()
                : Json(new Dictionary<string, object?>
                {
                    ["items"] = service.Annotations(id),
                    ["total"] = service.Annotations(id).Count,
                }));
        routes.MapPost("/api/ui/traces/{id}/tags", async (string id, HttpContext context) =>
        {
            if (service.Find(id) is null)
            {
                return Results.NotFound();
            }
            if (RequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
            {
                return tooLarge;
            }
            using var document = await ReadJsonAsync(context).ConfigureAwait(false);
            if (document is null)
            {
                return Results.BadRequest();
            }
            var root = document.RootElement;
            var tag = ReadString(root, "tag") ?? "";
            if (string.IsNullOrWhiteSpace(tag))
            {
                return Results.BadRequest();
            }
            var count = service.TagRuns([id], tag, ReadString(root, "note") ?? "", ReadString(root, "color") ?? "");
            return Json(new Dictionary<string, object?> { ["tagged"] = count });
        });
        routes.MapDelete("/api/ui/traces/{id}/tags/{tag}", (string id, string tag) =>
        {
            if (service.Find(id) is null)
            {
                return Results.NotFound();
            }
            return Json(new Dictionary<string, object?> { ["untagged"] = service.UntagRuns([id], tag) });
        });
        routes.MapPost("/api/ui/traces/tags", async (HttpContext context) =>
        {
            if (RequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
            {
                return tooLarge;
            }
            using var document = await ReadJsonAsync(context).ConfigureAwait(false);
            if (document is null)
            {
                return Results.BadRequest();
            }
            var root = document.RootElement;
            var ids = ReadStrings(root, "run_ids");
            var tag = ReadString(root, "tag") ?? "";
            if (ids.Length == 0 || string.IsNullOrWhiteSpace(tag))
            {
                return Results.BadRequest();
            }
            var count = service.TagRuns(ids, tag, ReadString(root, "note") ?? "", ReadString(root, "color") ?? "");
            return count == 0
                ? Results.NotFound()
                : Json(new Dictionary<string, object?> { ["tagged"] = count });
        });
        routes.MapPost("/api/ui/traces/tags/remove", async (HttpContext context) =>
        {
            if (RequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
            {
                return tooLarge;
            }
            using var document = await ReadJsonAsync(context).ConfigureAwait(false);
            if (document is null)
            {
                return Results.BadRequest();
            }
            var root = document.RootElement;
            var ids = ReadStrings(root, "run_ids");
            var tag = ReadString(root, "tag") ?? "";
            if (ids.Length == 0 || string.IsNullOrWhiteSpace(tag))
            {
                return Results.BadRequest();
            }
            return Json(new Dictionary<string, object?> { ["untagged"] = service.UntagRuns(ids, tag) });
        });
        routes.MapPost("/api/ui/traces/delete", async (HttpContext context) =>
        {
            if (RequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
            {
                return tooLarge;
            }
            using var document = await ReadJsonAsync(context).ConfigureAwait(false);
            if (document is null)
            {
                return Results.BadRequest();
            }
            var ids = ReadStrings(document.RootElement, "run_ids");
            var deleted = ids.Count(id => service.DeleteTrace(id));
            return deleted == 0
                ? Results.NotFound()
                : Json(new Dictionary<string, object?> { ["deleted"] = deleted });
        });
        routes.MapGet("/api/ui/traces/{id}/diagram", (string id, HttpContext context) =>
        {
            var sequence = ParseBool(context.Request.Query["sequence"], true);
            var diagram = service.Diagram(id, sequence);
            return diagram is null ? Results.NotFound() : Json(diagram);
        });
        routes.MapGet("/api/ui/traces/{id}/compare", (string id, HttpContext context) =>
        {
            var other = context.Request.Query["with"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(other))
            {
                return Results.BadRequest();
            }
            var result = service.Compare(id, other);
            return result is null ? Results.NotFound() : Json(result);
        });
        routes.MapGet("/api/ui/traces/{id}/children", (string id, HttpContext context) =>
        {
            var limit = Math.Clamp(ParseInt(context.Request.Query["limit"], 50), 1, 200);
            var offset = Math.Max(0, ParseInt(context.Request.Query["offset"], 0));
            var result = service.Children(id, limit, offset);
            return result is null ? Results.NotFound() : Json(result);
        });
        routes.MapGet("/api/ui/tags", () => Json(service.ListTags()));
        routes.MapPost("/api/ui/tags", async (HttpContext context) =>
        {
            if (RequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
            {
                return tooLarge;
            }
            using var document = await ReadJsonAsync(context).ConfigureAwait(false);
            if (document is null)
            {
                return Results.BadRequest();
            }
            var name = ReadString(document.RootElement, "name") ?? "";
            if (string.IsNullOrWhiteSpace(name))
            {
                return Results.BadRequest();
            }
            service.SetTagColor(name, ReadString(document.RootElement, "color") ?? "");
            return Json(new Dictionary<string, object?> { ["ok"] = true });
        });
        routes.MapMethods("/api/ui/tags/{name}", ["PATCH"], async (string name, HttpContext context) =>
        {
            if (RequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
            {
                return tooLarge;
            }
            using var document = await ReadJsonAsync(context).ConfigureAwait(false);
            if (document is null)
            {
                return Results.BadRequest();
            }
            var color = ReadString(document.RootElement, "color");
            var newName = ReadString(document.RootElement, "new_name");
            if (!string.IsNullOrWhiteSpace(color) && string.IsNullOrWhiteSpace(newName))
            {
                service.SetTagColor(name, color);
            }
            else if (!string.IsNullOrWhiteSpace(newName) && newName != name)
            {
                service.RenameTag(name, newName, color);
            }
            else if (color is not null)
            {
                service.SetTagColor(name, color);
            }
            return Json(new Dictionary<string, object?> { ["ok"] = true });
        });
        routes.MapDelete("/api/ui/tags/{name}", (string name) =>
        {
            service.DeleteTag(name);
            return Json(new Dictionary<string, object?> { ["ok"] = true });
        });
        routes.MapGet("/api/ui/sessions", (HttpContext context) => Json(service.Sessions(context.Request.Query)));
        routes.MapGet("/api/ui/sessions/{id}/timeline", (string id) =>
        {
            var timeline = service.Timeline(id);
            return timeline is null ? Results.NotFound() : Json(timeline);
        });
        routes.MapGet("/api/ui/sessions/{id}/runs", (string id, HttpContext context) =>
        {
            if (service.Timeline(id) is null)
            {
                return Results.NotFound();
            }
            var limit = Math.Clamp(ParseInt(context.Request.Query["limit"], 200), 1, 1000);
            var offset = Math.Max(0, ParseInt(context.Request.Query["offset"], 0));
            var items = service.AllTraces()
                .Where(trace => string.Equals(trace.SessionId, id, StringComparison.Ordinal))
                .OrderBy(trace => trace.StartedAt)
                .Skip(offset).Take(limit)
                .Select(trace => UiTraceProjection.Summary(trace, service.Annotations(trace.Id)))
                .ToArray();
            return Json(new Dictionary<string, object?> { ["items"] = items, ["total"] = items.Length });
        });
        routes.MapDelete("/api/ui/sessions/{id}", (string id) =>
        {
            var count = service.DeleteSession(id);
            return count == 0
                ? Results.NotFound()
                : Json(new Dictionary<string, object?> { ["deleted"] = count });
        });
        routes.MapGet("/api/ui/hitl", (HttpContext context) => Json(service.Hitl(context.Request.Query)));
        routes.MapGet("/api/ui/artifacts/{id}/runs", (string id, HttpContext context) =>
        {
            var limit = Math.Clamp(ParseInt(context.Request.Query["limit"], 50), 1, 200);
            var offset = Math.Max(0, ParseInt(context.Request.Query["offset"], 0));
            return Json(service.ArtifactRuns(id, context.Request.Query["scope"].FirstOrDefault(), limit, offset));
        });
        return routes;
    }

    private static IResult Html(string content) => Results.Content(content, "text/html; charset=utf-8");

    private static IResult Json(object? value) => Results.Json(value, JsonDefaults.Options);

    private static IResult Export(UiTraceService service, IQueryCollection query, IReadOnlyList<TraceColumn>? columns)
    {
        var ids = query["ids"].Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        IEnumerable<RunTrace> traces = ids.Length > 0
            ? ids.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => service.Find(id!)).Where(trace => trace is not null).Select(trace => trace!)
            : service.MatchingTraces(query);
        var limit = Math.Clamp(ParseInt(query["limit"], 200), 1, 1000);
        var allTraces = service.AllTraces();
        var items = traces.Take(limit).Select(trace =>
        {
            var item = UiTraceProjection.Trace(trace, service.Annotations(trace.Id));
            item["fields"] = columns is null
                ? new Dictionary<string, string>()
                : UiTraceColumns.Extract(columns, trace, allTraces);
            return item;
        }).ToArray();
        if (string.Equals(query["format"].FirstOrDefault(), "jsonl", StringComparison.OrdinalIgnoreCase))
        {
            var body = string.Join("\n", items.Select(item => JsonSerializer.Serialize(item, JsonDefaults.Options)));
            if (body.Length > 0)
            {
                body += "\n";
            }
            return Results.Text(body, "application/x-ndjson; charset=utf-8");
        }
        return Json(new Dictionary<string, object?>
        {
            ["exported_at"] = DateTimeOffset.UtcNow,
            ["filters"] = new Dictionary<string, object?>
            {
                ["session_id"] = query["session_id"].FirstOrDefault(),
                ["outcome"] = query["outcome"].FirstOrDefault(),
                ["tags"] = query["tag"].ToArray(),
                ["tag_mode"] = query["tag_mode"].FirstOrDefault() ?? "any",
                ["q"] = query["q"].FirstOrDefault(),
                ["agent"] = query["agent"].FirstOrDefault(),
                ["has_errors"] = query["has_errors"].FirstOrDefault(),
            },
            ["count"] = items.Length,
            ["items"] = items,
        });
    }

    private static async Task<JsonDocument?> ReadJsonAsync(HttpContext context)
    {
        try
        {
            return await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string[] ReadStrings(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .ToArray();
    }

    private static int? ParseNullableInt(string? value) =>
        int.TryParse(value, out var parsed) ? parsed : null;

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, out var parsed) ? parsed : fallback;

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed : fallback;
}
