using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Reactifact.Knowledge;
using Reactifact.Knowledge.AspNetCore;

namespace Reactifact.KnowledgeFormats;

/// <summary>ASP.NET shell: the /knowledge status page plus the demo query endpoint.</summary>
public static class KnowledgeFormatsWeb
{
    /// <summary>Builds the web app, optionally running the incremental ingest first.</summary>
    public static WebApplication BuildWebApplication(
        string? dataDir = null,
        string? url = null,
        bool ingest = true,
        bool reset = false)
    {
        var workspace = KnowledgeFormatsExample.Prepare(dataDir, reset);
        if (ingest)
        {
            var report = workspace.RunIngestAsync().GetAwaiter().GetResult();
            if (report.Status is IngestStatus.Failed or IngestStatus.Partial)
            {
                throw new InvalidOperationException(
                    $"ingestion failed: {report.Error ?? report.Status.ToString()}");
            }
        }
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        if (url is not null)
        {
            builder.WebHost.UseUrls(url);
        }
        var web = builder.Build();
        var docStore = new JsonDocStore(workspace.StatePath);
        web.MapKnowledge(docStore, workspace.Index, workspace.Ledger, prefix: "/knowledge");
        web.MapGet("/", () => Results.Redirect("/knowledge/"));
        web.MapGet("/api/query", async (HttpContext context) =>
        {
            var query = context.Request.Query["q"].FirstOrDefault() ?? "";
            if (string.IsNullOrWhiteSpace(query))
            {
                return Results.Json(new Dictionary<string, object?>
                {
                    ["query"] = query,
                    ["hits"] = Array.Empty<object>(),
                }, JsonDefaults.Options);
            }
            var topK = 3;
            if (int.TryParse(context.Request.Query["top_k"].FirstOrDefault(), out var parsed))
            {
                topK = Math.Clamp(parsed, 1, 20);
            }
            var hybrid = !bool.TryParse(context.Request.Query["hybrid"].FirstOrDefault(), out var hybridValue) || hybridValue;
            var hits = await workspace.Pipeline.QueryAsync(
                query,
                topK: topK,
                hybrid: hybrid,
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return Results.Json(new Dictionary<string, object?>
            {
                ["query"] = query,
                ["hits"] = hits.Select(hit => new Dictionary<string, object?>
                {
                    ["uri"] = hit.SourceUri,
                    ["score"] = Math.Round(hit.Score, 4),
                    ["text"] = hit.Text,
                }).ToArray(),
            }, JsonDefaults.Options);
        });
        web.MapGet("/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        web.MapGet("/api/health", () => Results.Json(new Dictionary<string, object?> { ["ok"] = true }));
        return web;
    }
}
