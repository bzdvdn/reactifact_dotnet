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
        string? dashboardId = null,
        bool compatAliases = false,
        TraceReadOptions? readOptions = null)
    {
        var safeStore = store ?? new InMemoryTraceStore(1000);
        var service = new UiTraceService(safeStore, columns, readOptions);
        var effectiveReadOptions = (readOptions ?? new TraceReadOptions()).Normalize();
        var baseUrl = (basePath ?? "").TrimEnd('/');
        var routes = group is RouteGroupBuilder parent ? parent.MapGroup("") : group;
        if (routes is RouteGroupBuilder routeGroup)
        {
            routeGroup.AddEndpointFilter(async (invocationContext, next) =>
            {
                var httpContext = invocationContext.HttpContext;
                DashboardSecurityHeaders.Apply(httpContext);
                var owner = PrincipalResolver.Resolve(httpContext, ownerResolver);
                using var scope = TraceAccessScope.Enter(owner, allowUnownedTraces);
                return await next(invocationContext);
            });
        }

        routes.MapGet("/traces/assets/app.css", () =>
            Results.Text(HtmlTemplates.LoadRaw("app.css", templateDirectory), "text/css; charset=utf-8"));
        routes.MapGet("/traces/assets/favicon.svg", () =>
            Results.Text(HtmlTemplates.LoadRaw("favicon.svg", templateDirectory), "image/svg+xml"));
        routes.MapGet("/traces/assets/mermaid.min.js", () =>
            Results.Text(HtmlTemplates.LoadRaw("mermaid.min.js", templateDirectory), "text/javascript; charset=utf-8"));

        routes.MapGet("/traces", (HttpContext context) => Html(HtmlTemplates.Render("traces.html",
            new Dictionary<string, string>
            {
                ["BASE"] = baseUrl,
                ["DASHBOARD_ID"] = JsonSerializer.Serialize(dashboardId ?? ""),
            }, templateDirectory, DashboardSecurityHeaders.EnsureNonce(context))));
        routes.MapGet("/sessions", (HttpContext context) => Html(HtmlTemplates.Render("sessions.html",
            new Dictionary<string, string> { ["BASE"] = baseUrl }, templateDirectory,
            DashboardSecurityHeaders.EnsureNonce(context))));
        routes.MapGet("/hitl", (HttpContext context) => Html(HtmlTemplates.Render("hitl.html",
            new Dictionary<string, string> { ["BASE"] = baseUrl }, templateDirectory,
            DashboardSecurityHeaders.EnsureNonce(context))));
        routes.MapGet("/sessions/{id}", async (string id, HttpContext context) =>
        {
            if (await service.TimelineAsync(id, context.RequestAborted).ConfigureAwait(false) is null)
            {
                return Results.NotFound();
            }
            return Html(HtmlTemplates.Render("session.html", new Dictionary<string, string>
            {
                ["BASE"] = baseUrl,
                ["SESSION_ID"] = JsonSerializer.Serialize(id),
            }, templateDirectory, DashboardSecurityHeaders.EnsureNonce(context)));
        });
        routes.MapGet("/traces/{id}", async (string id, HttpContext context) =>
        {
            if (await service.FindAsync(id, context.RequestAborted).ConfigureAwait(false) is null)
            {
                return Results.NotFound();
            }
            return Html(HtmlTemplates.Render("trace_run.html", new Dictionary<string, string>
            {
                ["BASE"] = baseUrl,
                ["RUN_ID"] = JsonSerializer.Serialize(id),
            }, templateDirectory, DashboardSecurityHeaders.EnsureNonce(context)));
        });

        routes.MapGet("/api/ui/columns", () => Json(service.ListColumns()));
        routes.MapGet("/api/columns", () => Json(service.ListColumns()));
        routes.MapGet("/api/ui/traces", async (HttpContext context) =>
        {
            return Json(await service.ListTracesAsync(context.Request.Query, context.RequestAborted)
                .ConfigureAwait(false));
        });
        routes.MapGet("/api/ui/traces/export", async (HttpContext context) =>
        {
            return await ExportAsync(service, context.Request.Query, columns, effectiveReadOptions, context.RequestAborted)
                .ConfigureAwait(false);
        });
        routes.MapGet("/api/ui/traces/{id}", async (string id, HttpContext context) =>
        {
            var limit = ParseNullableInt(context.Request.Query["span_limit"]);
            var offset = ParseInt(context.Request.Query["span_offset"], 0);
            var trace = await service.GetTraceAsync(id, limit, offset, context.RequestAborted).ConfigureAwait(false);
            return trace is null ? Results.NotFound() : Json(trace);
        });
        routes.MapDelete("/api/ui/traces/{id}", async (string id, HttpContext context) =>
        {
            return await service.DeleteTraceAsync(id, context.RequestAborted).ConfigureAwait(false)
                ? Json(new Dictionary<string, object?> { ["deleted"] = 1 })
                : Results.NotFound();
        });
        routes.MapGet("/api/ui/traces/{id}/tags", async (string id, HttpContext context) =>
        {
            if (await service.FindAsync(id, context.RequestAborted).ConfigureAwait(false) is null)
            {
                return Results.NotFound();
            }
            var items = await service.AnnotationsAsync(id, context.RequestAborted).ConfigureAwait(false);
            return Json(new Dictionary<string, object?>
            {
                ["items"] = items,
                ["total"] = items.Count,
            });
        });
        routes.MapPost("/api/ui/traces/{id}/tags", async (string id, HttpContext context) =>
        {
            if (await service.FindAsync(id, context.RequestAborted).ConfigureAwait(false) is null)
            {
                return Results.NotFound();
            }
            if (DashboardRequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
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
            var count = await service.TagRunsAsync(
                [id], tag, ReadString(root, "note") ?? "", ReadString(root, "color") ?? "",
                context.RequestAborted).ConfigureAwait(false);
            return Json(new Dictionary<string, object?> { ["tagged"] = count });
        });
        routes.MapDelete("/api/ui/traces/{id}/tags/{tag}", async (string id, string tag, HttpContext context) =>
        {
            if (await service.FindAsync(id, context.RequestAborted).ConfigureAwait(false) is null)
            {
                return Results.NotFound();
            }
            var count = await service.UntagRunsAsync([id], tag, context.RequestAborted).ConfigureAwait(false);
            return Json(new Dictionary<string, object?> { ["untagged"] = count });
        });
        routes.MapPost("/api/ui/traces/tags", async (HttpContext context) =>
        {
            if (DashboardRequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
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
            var count = await service.TagRunsAsync(
                ids, tag, ReadString(root, "note") ?? "", ReadString(root, "color") ?? "",
                context.RequestAborted).ConfigureAwait(false);
            return count == 0
                ? Results.NotFound()
                : Json(new Dictionary<string, object?> { ["tagged"] = count });
        });
        routes.MapPost("/api/ui/traces/tags/remove", async (HttpContext context) =>
        {
            if (DashboardRequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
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
            var count = await service.UntagRunsAsync(ids, tag, context.RequestAborted).ConfigureAwait(false);
            return Json(new Dictionary<string, object?> { ["untagged"] = count });
        });
        routes.MapPost("/api/ui/traces/delete", async (HttpContext context) =>
        {
            if (DashboardRequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
            {
                return tooLarge;
            }
            using var document = await ReadJsonAsync(context).ConfigureAwait(false);
            if (document is null)
            {
                return Results.BadRequest();
            }
            var ids = ReadStrings(document.RootElement, "run_ids");
            var deleted = 0;
            foreach (var id in ids)
            {
                if (await service.DeleteTraceAsync(id, context.RequestAborted).ConfigureAwait(false))
                {
                    deleted++;
                }
            }
            return deleted == 0
                ? Results.NotFound()
                : Json(new Dictionary<string, object?> { ["deleted"] = deleted });
        });
        routes.MapGet("/api/ui/traces/{id}/diagram", async (string id, HttpContext context) =>
        {
            var sequence = ParseBool(context.Request.Query["sequence"], true);
            var diagram = await service.DiagramAsync(id, sequence, context.RequestAborted).ConfigureAwait(false);
            return diagram is null ? Results.NotFound() : Json(diagram);
        });
        routes.MapGet("/api/ui/traces/{id}/compare", async (string id, HttpContext context) =>
        {
            var other = context.Request.Query["with"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(other))
            {
                return Results.BadRequest();
            }
            var result = await service.CompareAsync(id, other, context.RequestAborted).ConfigureAwait(false);
            return result is null ? Results.NotFound() : Json(result);
        });
        routes.MapGet("/api/ui/traces/{id}/children", async (string id, HttpContext context) =>
        {
            var limit = Math.Clamp(ParseInt(context.Request.Query["limit"], 50), 1, 200);
            var offset = Math.Max(0, ParseInt(context.Request.Query["offset"], 0));
            var result = await service.ChildrenAsync(id, limit, offset, context.RequestAborted).ConfigureAwait(false);
            return result is null ? Results.NotFound() : Json(result);
        });
        routes.MapGet("/api/ui/tags", async (HttpContext context) =>
        {
            return Json(await service.ListTagsAsync(context.RequestAborted).ConfigureAwait(false));
        });
        routes.MapPost("/api/ui/tags", async (HttpContext context) =>
        {
            if (DashboardRequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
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
            await service.SetTagColorAsync(
                name, ReadString(document.RootElement, "color") ?? "", context.RequestAborted).ConfigureAwait(false);
            return Json(new Dictionary<string, object?> { ["ok"] = true });
        });
        routes.MapMethods("/api/ui/tags/{name}", ["PATCH"], async (string name, HttpContext context) =>
        {
            if (DashboardRequestSizeLimit.Enforce(context, MaxUiRequestBodyBytes) is { } tooLarge)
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
                await service.SetTagColorAsync(name, color, context.RequestAborted).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(newName) && newName != name)
            {
                await service.RenameTagAsync(name, newName, color, context.RequestAborted).ConfigureAwait(false);
            }
            else if (color is not null)
            {
                await service.SetTagColorAsync(name, color, context.RequestAborted).ConfigureAwait(false);
            }
            return Json(new Dictionary<string, object?> { ["ok"] = true });
        });
        routes.MapDelete("/api/ui/tags/{name}", async (string name, HttpContext context) =>
        {
            await service.DeleteTagAsync(name, context.RequestAborted).ConfigureAwait(false);
            return Json(new Dictionary<string, object?> { ["ok"] = true });
        });
        routes.MapGet("/api/ui/sessions", async (HttpContext context) =>
        {
            return Json(await service.SessionsAsync(context.Request.Query, context.RequestAborted)
                .ConfigureAwait(false));
        });
        routes.MapGet("/api/ui/sessions/{id}/timeline", async (string id, HttpContext context) =>
        {
            var timeline = await service.TimelineAsync(id, context.RequestAborted).ConfigureAwait(false);
            return timeline is null ? Results.NotFound() : Json(timeline);
        });
        routes.MapGet("/api/ui/sessions/{id}/runs", async (string id, HttpContext context) =>
        {
            if (await service.TimelineAsync(id, context.RequestAborted).ConfigureAwait(false) is null)
            {
                return Results.NotFound();
            }
            var limit = Math.Clamp(ParseInt(context.Request.Query["limit"], 200), 1, 1000);
            var offset = Math.Max(0, ParseInt(context.Request.Query["offset"], 0));
            var items = new List<Dictionary<string, object?>>();
            foreach (var trace in (await service.AllTracesAsync(context.RequestAborted).ConfigureAwait(false))
                         .Where(trace => string.Equals(trace.SessionId, id, StringComparison.Ordinal))
                         .OrderBy(trace => trace.StartedAt)
                         .Skip(offset).Take(limit))
            {
                var annotations = await service.AnnotationsAsync(trace.Id, context.RequestAborted)
                    .ConfigureAwait(false);
                items.Add(UiTraceProjection.Summary(trace, annotations));
            }
            return Json(new Dictionary<string, object?>
            {
                ["items"] = items.ToArray(),
                ["total"] = items.Count,
            });
        });
        routes.MapDelete("/api/ui/sessions/{id}", async (string id, HttpContext context) =>
        {
            var count = await service.DeleteSessionAsync(id, context.RequestAborted).ConfigureAwait(false);
            return count == 0
                ? Results.NotFound()
                : Json(new Dictionary<string, object?> { ["deleted"] = count });
        });
        routes.MapGet("/api/ui/hitl", async (HttpContext context) =>
        {
            return Json(await service.HitlAsync(context.Request.Query, context.RequestAborted)
                .ConfigureAwait(false));
        });
        routes.MapGet("/api/ui/artifacts/{id}/runs", async (string id, HttpContext context) =>
        {
            var limit = Math.Clamp(ParseInt(context.Request.Query["limit"], 50), 1, 200);
            var offset = Math.Max(0, ParseInt(context.Request.Query["offset"], 0));
            var result = await service.ArtifactRunsAsync(
                id, context.Request.Query["scope"].FirstOrDefault(), limit, offset,
                context.RequestAborted).ConfigureAwait(false);
            return Json(result);
        });
        if (compatAliases)
        {
            routes.MapGet("/api/traces", async (HttpContext context) =>
            {
                return Json(await service.ListTracesAsync(context.Request.Query, context.RequestAborted)
                    .ConfigureAwait(false));
            });
            routes.MapGet("/api/traces/export", async (HttpContext context) =>
            {
                return await ExportAsync(service, context.Request.Query, columns, effectiveReadOptions, context.RequestAborted)
                    .ConfigureAwait(false);
            });
            routes.MapGet("/api/traces/{id}", async (string id, HttpContext context) =>
            {
                var limit = ParseNullableInt(context.Request.Query["span_limit"]);
                var offset = ParseInt(context.Request.Query["span_offset"], 0);
                var trace = await service.GetTraceAsync(id, limit, offset, context.RequestAborted)
                    .ConfigureAwait(false);
                return trace is null ? Results.NotFound() : Json(trace);
            });
            routes.MapDelete("/api/traces/{id}", async (string id, HttpContext context) =>
                await service.DeleteTraceAsync(id, context.RequestAborted).ConfigureAwait(false)
                    ? Json(new Dictionary<string, object?> { ["deleted"] = 1 })
                    : Results.NotFound());
            routes.MapDelete("/api/sessions/{id}", async (string id, HttpContext context) =>
            {
                var count = await service.DeleteSessionAsync(id, context.RequestAborted).ConfigureAwait(false);
                return count == 0
                    ? Results.NotFound()
                    : Json(new Dictionary<string, object?> { ["deleted"] = count });
            });
        }
        return routes;
    }

    private static IResult Html(string content) => Results.Content(content, "text/html; charset=utf-8");

    private static IResult Json(object? value) => Results.Json(value, JsonDefaults.Options);

    private static async Task<IResult> ExportAsync(
        UiTraceService service,
        IQueryCollection query,
        IReadOnlyList<TraceColumn>? columns,
        TraceReadOptions readOptions,
        CancellationToken cancellationToken)
    {
        var ids = query["ids"].Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        var selected = new List<RunTrace>();
        if (ids.Length > 0)
        {
            foreach (var id in ids)
            {
                if (await service.FindAsync(id!, cancellationToken).ConfigureAwait(false) is { } trace)
                {
                    selected.Add(trace);
                }
            }
        }
        else
        {
            selected.AddRange(await service.MatchingTracesAsync(query, cancellationToken).ConfigureAwait(false));
        }
        var limit = Math.Clamp(ParseInt(query["limit"], 200), 1, 1000);
        var allTraces = await service.AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<Dictionary<string, object?>>();
        foreach (var trace in selected.Take(limit))
        {
            var annotations = await service.AnnotationsAsync(trace.Id, cancellationToken).ConfigureAwait(false);
            var item = UiTraceProjection.Trace(trace, annotations);
            item["fields"] = columns is null
                ? new Dictionary<string, string>()
                : UiTraceColumns.Extract(columns, trace, allTraces, readOptions.ColumnScanLimit);
            items.Add(item);
        }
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
            ["count"] = items.Count,
            ["items"] = items.ToArray(),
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
