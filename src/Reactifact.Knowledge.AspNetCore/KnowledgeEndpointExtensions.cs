using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.AspNetCore;

/// <summary>
/// Reusable ASP.NET Core status page and job endpoints for knowledge ingestion
/// (the .NET counterpart of Python's <c>create_knowledge_router</c>).
/// </summary>
public static class KnowledgeEndpointExtensions
{
    private static readonly Lazy<string> EmbeddedTemplate = new(LoadTemplate);

    /// <summary>
    /// Maps the read-only <c>/knowledge</c> page plus
    /// <c>GET {prefix}/api/knowledge/status</c>,
    /// <c>GET {prefix}/api/knowledge/jobs</c>,
    /// <c>GET {prefix}/api/knowledge/jobs/{id}</c> and
    /// <c>POST {prefix}/api/knowledge/jobs/{id}/cancel</c>.
    /// </summary>
    /// <param name="endpoints">Endpoint route builder.</param>
    /// <param name="docStore">Incremental document store shown on the status page.</param>
    /// <param name="index">Optional index whose type/count is reported.</param>
    /// <param name="ledger">Optional job ledger backing job endpoints (empty/404 without it).</param>
    /// <param name="prefix">Mount prefix (default <c>/knowledge</c>).</param>
    /// <param name="mapRootApi">Also map the JSON API at <c>/api/knowledge/*</c> for existing apps.</param>
    /// <param name="pageTemplate">Optional custom HTML template containing a <c>__BASE__</c> placeholder.</param>
    public static IEndpointRouteBuilder MapKnowledge(
        this IEndpointRouteBuilder endpoints,
        IDocStore docStore,
        IIndexer? index = null,
        IJobLedger? ledger = null,
        string prefix = "/knowledge",
        bool mapRootApi = false,
        string? pageTemplate = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(docStore);
        var normalized = NormalizePrefix(prefix);
        var template = pageTemplate ?? EmbeddedTemplate.Value;

        var root = endpoints.MapGroup("");
        root.MapGet(normalized.Length == 0 ? "/" : normalized, () =>
            Results.Content(RenderPage(template, normalized), "text/html; charset=utf-8"));
        RegisterApi(root, normalized + "/api/knowledge", docStore, index, ledger);
        if (mapRootApi)
        {
            RegisterApi(root, "/api/knowledge", docStore, index, ledger);
        }
        if (endpoints.ServiceProvider.GetService(typeof(IAuthorizationService)) is not null)
        {
            root.RequireAuthorization();
        }
        return root;
    }

    private static void RegisterApi(
        IEndpointRouteBuilder endpoints,
        string api,
        IDocStore docStore,
        IIndexer? index,
        IJobLedger? ledger)
    {
        endpoints.MapGet(api + "/status", () => HandleStatusAsync(docStore, index));
        endpoints.MapGet(api + "/jobs", (Delegate)((HttpContext context) => HandleJobsAsync(context, ledger)));
        endpoints.MapGet(api + "/jobs/{id}", (string id) => HandleJobAsync(id, ledger));
        endpoints.MapPost(api + "/jobs/{id}/cancel", (string id) => HandleCancelAsync(id, ledger));
    }

    private static async Task<IResult> HandleStatusAsync(IDocStore docStore, IIndexer? index)
    {
        var sources = new List<Dictionary<string, object?>>();
        foreach (var (sourceId, documents) in docStore.Sources())
        {
            var runs = docStore.Runs(sourceId).Select(ToRunDictionary).ToArray();
            sources.Add(new Dictionary<string, object?>
            {
                ["source_id"] = sourceId,
                ["documents"] = documents,
                ["runs"] = runs,
                ["last_run"] = runs.Length > 0 ? runs[0] : null,
            });
        }
        int? count = null;
        if (index is ICountableIndex countable)
        {
            count = await countable.CountAsync().ConfigureAwait(false);
        }
        return Results.Json(new Dictionary<string, object?>
        {
            ["generated_at"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["index"] = new Dictionary<string, object?>
            {
                ["type"] = index?.GetType().Name,
                ["count"] = count,
            },
            ["sources"] = sources,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleJobsAsync(HttpContext context, IJobLedger? ledger)
    {
        if (ledger is null)
        {
            return Results.Json(Array.Empty<object>(), JsonDefaults.Options);
        }
        var query = context.Request.Query;
        var source = query["source"].FirstOrDefault();
        var status = query["status"].FirstOrDefault();
        var limit = 20;
        if (query["limit"].FirstOrDefault() is { } rawLimit &&
            int.TryParse(rawLimit, out var parsed) && parsed > 0)
        {
            limit = parsed;
        }
        var jobs = await ledger.ListAsync(source, status, limit, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(jobs.Select(job => job.ToDictionary()).ToArray(), JsonDefaults.Options);
    }

    private static async Task<IResult> HandleJobAsync(string id, IJobLedger? ledger)
    {
        if (ledger is null)
        {
            return NotFound("job ledger is not configured");
        }
        var job = await ledger.GetAsync(id).ConfigureAwait(false);
        return job is null
            ? NotFound("job not found")
            : Results.Json(job.ToDictionary(), JsonDefaults.Options);
    }

    private static async Task<IResult> HandleCancelAsync(string id, IJobLedger? ledger)
    {
        if (ledger is null)
        {
            return NotFound("job ledger is not configured");
        }
        var job = await ledger.GetAsync(id).ConfigureAwait(false);
        if (job is null)
        {
            return NotFound("job not found");
        }
        await ledger.CancelAsync(id).ConfigureAwait(false);
        return Results.Json(new Dictionary<string, object?> { ["ok"] = true, ["id"] = id }, JsonDefaults.Options);
    }

    private static IResult NotFound(string detail) =>
        Results.Json(new Dictionary<string, object?> { ["detail"] = detail },
            JsonDefaults.Options, statusCode: StatusCodes.Status404NotFound);

    private static Dictionary<string, object?> ToRunDictionary(RunRecord run) => new()
    {
        ["at"] = run.At,
        ["ok"] = run.Ok,
        ["error"] = run.Error,
        ["duration_seconds"] = run.DurationSeconds,
        ["documents"] = run.Documents,
        ["chunks"] = run.Chunks,
        ["changed"] = run.Changed,
        ["skipped"] = run.Skipped,
        ["deleted"] = run.Deleted,
        ["embed_cache_hits"] = run.EmbedCacheHits,
        ["embed_cache_misses"] = run.EmbedCacheMisses,
    };

    private static string NormalizePrefix(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || prefix == "/")
        {
            return "";
        }
        var value = prefix.Trim();
        if (!value.StartsWith('/'))
        {
            value = "/" + value;
        }
        return value.TrimEnd('/');
    }

    private static string RenderPage(string template, string prefix) =>
        template.Replace("__BASE__", prefix, StringComparison.Ordinal);

    private static string LoadTemplate()
    {
        var assembly = typeof(KnowledgeEndpointExtensions).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("knowledge.html", StringComparison.Ordinal));
        if (resource is null)
        {
            return "<!doctype html><html><body><h1>Knowledge</h1><p>Template missing.</p></body></html>";
        }
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
