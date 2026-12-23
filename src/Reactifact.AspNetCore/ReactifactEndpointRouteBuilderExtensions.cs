using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>ASP.NET Core minimal API endpoints for a compiled Reactifact application.</summary>
public static class ReactifactEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the Reactifact HTTP surface under the optional path prefix:
    /// <c>POST /run</c> (JSON seed), <c>POST /stream</c> (SSE progress + result),
    /// <c>GET /contracts</c>, <c>GET /contracts/describe</c>,
    /// <c>GET /contracts/mermaid</c>, <c>GET /traces</c>,
    /// <c>GET /traces/latest</c> and <c>GET /traces/{id}</c>.
    /// </summary>
    /// <param name="endpoints">Endpoint route builder, for example a <c>WebApplication</c>.</param>
    /// <param name="application">Compiled application to expose.</param>
    /// <param name="configure">Optional API options (seed type, prefix, trace store).</param>
    /// <returns>The mapped route group.</returns>
    public static RouteGroupBuilder MapReactifact(
        this IEndpointRouteBuilder endpoints,
        Application application,
        Action<ReactifactApiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(application);
        var options = new ReactifactApiOptions();
        configure?.Invoke(options);
        var inputTypes = application.Pipeline.InputTypes;
        var seedType = options.SeedType ?? (inputTypes.Count == 1
            ? inputTypes[0]
            : throw new InvalidOperationException(
                $"flow '{application.Name}' has {inputTypes.Count} input types; " +
                $"set {nameof(ReactifactApiOptions)}.{nameof(ReactifactApiOptions.SeedType)} to use /run and /stream"));
        var effective = application;
        if (options.TraceStore is not null)
        {
            effective = effective.WithTraceStore(options.TraceStore);
        }
        else if (options.CollectTraces)
        {
            effective = effective.WithTraces(true);
        }
        var prefix = NormalizePrefix(options.PathPrefix);
        var group = endpoints.MapGroup(prefix);
        group.MapPost("/run", (Delegate)((HttpContext context) => HandleRunAsync(context, effective, seedType, options)));
        group.MapPost("/stream", (Delegate)((HttpContext context) => HandleStreamAsync(context, effective, seedType)));
        group.MapGet("/contracts", () => Results.Json(effective.Pipeline.Wiring(), JsonDefaults.Options));
        group.MapGet("/contracts/describe", () => Results.Text(effective.Pipeline.Describe(), "text/plain"));
        group.MapGet("/contracts/mermaid", () => Results.Text(effective.Pipeline.Mermaid(), "text/plain"));
        if (options.EnableUi)
        {
            group.MapGet("/ui", () => Results.Content(DashboardHtml.Content, "text/html; charset=utf-8"));
        }
        var store = options.TraceStore ?? effective.Config.TraceStore;
        group.MapGet("/traces", () =>
        {
            IReadOnlyList<RunTrace> traces = store is null ? [] : store.List();
            return Results.Json(traces, JsonDefaults.Options);
        });
        group.MapGet("/traces/latest", () =>
            store?.Latest() is { } trace ? Results.Json(trace, JsonDefaults.Options) : Results.NotFound());
        group.MapGet("/traces/{id}", (string id) =>
            store?.Get(id) is { } trace ? Results.Json(trace, JsonDefaults.Options) : Results.NotFound());
        return group;
    }

    private static async Task<IResult> HandleRunAsync(
        HttpContext context,
        Application application,
        Type seedType,
        ReactifactApiOptions options)
    {
        var (seed, readError) = await ReadSeedAsync(context, seedType).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }
        var runContext = new Context();
        runContext.Create(seed!);
        try
        {
            var run = await application.RunAsync(runContext, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return Results.Json(RunResponseFactory.From(application, run, options.IncludeTrace), JsonDefaults.Options);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (NodeExecutionException ex)
        {
            return Error(StatusCodes.Status500InternalServerError, ex.Message, ex.NodeName);
        }
        catch (Exception ex)
        {
            return Error(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }

    private static async Task HandleStreamAsync(HttpContext context, Application application, Type seedType)
    {
        var (seed, readError) = await ReadSeedForStreamAsync(context, seedType).ConfigureAwait(false);
        if (readError is not null)
        {
            await WriteJsonErrorAsync(context, StatusCodes.Status400BadRequest, readError).ConfigureAwait(false);
            return;
        }
        var runContext = new Context();
        runContext.Create(seed!);
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);

        var channel = Channel.CreateUnbounded<ProgressEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        var writer = new ChannelProgress(channel.Writer);
        var drain = DrainProgressAsync(context.Response, channel.Reader, context.RequestAborted);
        RunResult? run = null;
        Exception? error = null;
        try
        {
            run = await application
                .RunAsync(runContext, budget: null, progress: writer, cancellationToken: context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            channel.Writer.TryComplete();
            await drain.ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            error = ex;
        }
        channel.Writer.TryComplete();
        await drain.ConfigureAwait(false);
        if (error is not null)
        {
            var payload = new Dictionary<string, object?> { ["error"] = error.Message };
            if (error is NodeExecutionException nodeError)
            {
                payload["node"] = nodeError.NodeName;
            }
            await WriteSseAsync(context.Response, "error", payload, context.RequestAborted).ConfigureAwait(false);
            return;
        }
        await WriteSseAsync(
            context.Response,
            "result",
            RunResponseFactory.From(application, run!, includeTrace: true),
            context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task<(object? Seed, IResult? Error)> ReadSeedAsync(HttpContext context, Type seedType)
    {
        var (seed, error) = await ReadSeedForStreamAsync(context, seedType).ConfigureAwait(false);
        return (seed, error is null ? null : Error(StatusCodes.Status400BadRequest, error));
    }

    private static async Task<(object? Seed, string? Error)> ReadSeedForStreamAsync(HttpContext context, Type seedType)
    {
        try
        {
            var seed = await JsonSerializer
                .DeserializeAsync(context.Request.Body, seedType, JsonDefaults.Options, context.RequestAborted)
                .ConfigureAwait(false);
            return seed is null
                ? (null, "request body is required")
                : (seed, null);
        }
        catch (JsonException ex)
        {
            return (null, "invalid JSON: " + ex.Message);
        }
        catch (NotSupportedException ex)
        {
            return (null, "cannot deserialize seed: " + ex.Message);
        }
    }

    private static async Task DrainProgressAsync(
        HttpResponse response,
        ChannelReader<ProgressEvent> reader,
        CancellationToken cancellationToken)
    {
        await foreach (var progressEvent in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            await WriteSseAsync(response, "progress", progressEvent, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WriteSseAsync(
        HttpResponse response,
        string eventName,
        object payload,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteJsonErrorAsync(HttpContext context, int statusCode, string message)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?> { ["error"] = message }, JsonDefaults.Options);
        await context.Response.WriteAsync(payload, context.RequestAborted).ConfigureAwait(false);
    }

    private static IResult Error(int statusCode, string message, string? node = null)
    {
        var payload = new Dictionary<string, object?> { ["error"] = message };
        if (node is not null)
        {
            payload["node"] = node;
        }
        return Results.Json(payload, JsonDefaults.Options, statusCode: statusCode);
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

    private sealed class ChannelProgress(ChannelWriter<ProgressEvent> writer) : IProgress<ProgressEvent>
    {
        public void Report(ProgressEvent value) => writer.TryWrite(value);
    }
}
