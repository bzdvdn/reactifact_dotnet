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
    /// Maps the Reactifact HTTP API under the optional path prefix:
    /// <c>POST /run</c> (JSON seed) and <c>POST /stream</c> (SSE progress + result).
    /// HTML trace/session/HITL views and contracts pages live in the optional
    /// <c>Reactifact.AspNetCore.Dashboard</c> package; use its
    /// <c>MapReactifactDashboard</c> extension to map API and pages together.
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
        var mapped = MapReactifactCore(endpoints, application, options);
        EndpointSecurity.Apply(endpoints, mapped.Group, options.RequireAuthorization);
        return mapped.Group;
    }

    internal readonly record struct ReactifactApiMapping(
        RouteGroupBuilder Group,
        Application Effective,
        ITraceStore? Store,
        string Prefix);

    internal static ReactifactApiMapping MapReactifactCore(
        IEndpointRouteBuilder endpoints,
        Application application,
        ReactifactApiOptions options)
    {
        var inputTypes = application.Pipeline.InputTypes;
        var seedType = options.SeedType ?? (inputTypes.Count == 1
            ? inputTypes[0]
            : throw new InvalidOperationException(
                $"flow '{application.Name}' has {inputTypes.Count} input types; " +
                $"set {nameof(ReactifactApiOptions)}.{nameof(ReactifactApiOptions.SeedType)} to use /run and /stream"));
        var effective = application;
        var store = options.TraceStore ?? effective.Config.TraceStore;
        if (options.TraceStore is not null)
        {
            effective = effective.WithTraceStore(options.TraceStore);
        }
        else if (store is null && options.CollectTraces)
        {
            if (options.MaxInMemoryTraces < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "MaxInMemoryTraces must be positive");
            }
            store = new InMemoryTraceStore(options.MaxInMemoryTraces);
            effective = effective.WithTraceStore(store);
        }
        else if (options.CollectTraces)
        {
            effective = effective.WithTraces(true);
        }
        if (options.RedactTraces && effective.Resources.Redactor is null)
        {
            effective = effective.WithResources(effective.Resources.WithRedactor(new RegexRedactor()));
        }
        if (options.StreamBufferCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "StreamBufferCapacity must be positive");
        }
        var prefix = NormalizePrefix(options.PathPrefix);
        var group = endpoints.MapGroup(prefix);
        group.MapPost("/run", (Delegate)((HttpContext context) => HandleRunAsync(context, effective, seedType, options)));
        group.MapPost("/stream", (Delegate)((HttpContext context) => HandleStreamAsync(context, effective, seedType, options)));
        return new ReactifactApiMapping(group, effective, store, prefix);
    }

    private static async Task<IResult> HandleRunAsync(
        HttpContext context,
        Application application,
        Type seedType,
        ReactifactApiOptions options)
    {
        if (RequestSizeLimit.Enforce(context, options.MaxRequestBodyBytes) is { } tooLarge)
        {
            return tooLarge;
        }
        var (seed, readError) = await ReadSeedAsync(context, seedType).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }
        var runContext = new Context();
        runContext.Create(seed!);
        var ownedApplication = WithOwner(application, context, options);
        try
        {
            var run = await ownedApplication.RunAsync(runContext, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return Results.Json(RunResponseFactory.From(ownedApplication, run, options.IncludeTrace), JsonDefaults.Options);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (NodeExecutionException ex)
        {
            return Error(
                StatusCodes.Status500InternalServerError,
                options.ExposeErrorDetails ? ex.Message : "run_failed",
                options.ExposeErrorDetails ? ex.NodeName : null);
        }
        catch (Exception ex)
        {
            return Error(
                StatusCodes.Status500InternalServerError,
                options.ExposeErrorDetails ? ex.Message : "run_failed");
        }
    }

    private static async Task HandleStreamAsync(HttpContext context, Application application, Type seedType,
        ReactifactApiOptions options)
    {
        if (RequestSizeLimit.Enforce(context, options.MaxRequestBodyBytes) is { } tooLarge)
        {
            await tooLarge.ExecuteAsync(context).ConfigureAwait(false);
            return;
        }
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
        context.Response.Headers.CacheControl = "no-cache, no-transform";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);

        var channel = Channel.CreateBounded<ProgressEvent>(new BoundedChannelOptions(options.StreamBufferCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false,
        });
        var writer = new ChannelProgress(channel.Writer);
        var drain = DrainProgressAsync(context.Response, channel.Reader, context.RequestAborted);
        var ownedApplication = WithOwner(application, context, options);
        RunResult? run = null;
        Exception? error = null;
        try
        {
            run = await ownedApplication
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
            var payload = new Dictionary<string, object?>
            {
                ["error"] = options.ExposeErrorDetails ? error.Message : "run_failed",
            };
            if (options.ExposeErrorDetails && error is NodeExecutionException nodeError)
            {
                payload["node"] = nodeError.NodeName;
            }
            await WriteSseAsync(context.Response, "error", payload, context.RequestAborted).ConfigureAwait(false);
            return;
        }
        await WriteSseAsync(
            context.Response,
            "result",
            RunResponseFactory.From(ownedApplication, run!, includeTrace: true),
            context.RequestAborted).ConfigureAwait(false);
    }

    private static Application WithOwner(Application application, HttpContext context, ReactifactApiOptions options)
    {
        var owner = PrincipalResolver.Resolve(context, options.OwnerResolver);
        return string.IsNullOrWhiteSpace(owner)
            ? application
            : application.WithResourceContext(application.ResourceContext with { OwnerId = owner });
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
        // A bounded DropOldest channel keeps TryWrite non-blocking and memory bounded.
        public void Report(ProgressEvent value) => writer.TryWrite(value);
    }
}
