using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>Minimal session-based chat endpoints over a Reactifact application.</summary>
public static class ReactifactChatEndpointExtensions
{
    /// <summary>
    /// Maps <c>POST {prefix}/chat</c> (body <see cref="ChatRequest"/>) and
    /// <c>GET {prefix}/chat/history/{sessionId}</c>. Each turn loads the
    /// session context, answers a pending question when possible or seeds the
    /// user message, runs the application and saves the context back.
    /// </summary>
    public static RouteGroupBuilder MapReactifactChat(
        this IEndpointRouteBuilder endpoints,
        Application application,
        ReactifactChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(options);
        var prefix = options.PathPrefix?.Trim() ?? "";
        if (prefix.Length > 0 && !prefix.StartsWith('/'))
        {
            prefix = "/" + prefix;
        }
        var group = endpoints.MapGroup(prefix.TrimEnd('/'));
        group.MapPost("/chat", (Delegate)((HttpContext context) => HandleChatAsync(context, application, options)));
        group.MapPost("/chat/stream", (Delegate)((HttpContext context) => HandleChatStreamAsync(context, application, options)));
        group.MapGet("/chat/history/{sessionId}", (string sessionId) =>
        {
            var saved = options.Store.Load(sessionId);
            if (saved is null)
            {
                return Results.NotFound();
            }
            var artifacts = saved.ListAll().Select(artifact => new ArtifactResponse
            {
                Id = artifact.Id,
                Type = artifact.TypeId,
                Version = artifact.Version,
                Sha256 = artifact.ContentHash,
                Data = JsonSerializer.SerializeToElement(artifact.Data, artifact.DataType, JsonDefaults.Options),
            }).ToArray();
            return Results.Json(new ChatHistory(sessionId, artifacts), JsonDefaults.Options);
        });
        return group;
    }

    private static async Task<IResult> HandleChatAsync(
        HttpContext context,
        Application application,
        ReactifactChatOptions options)
    {
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (error is not null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sessionContext = options.Store.Load(request!.SessionId) ?? new Context();
        if (sessionContext.LatestPendingQuestion() is { } pending)
        {
            var answer = options.PendingAnswerFactory?.Invoke(request.Message, pending.Data.AnswerTypeId);
            if (answer is null)
            {
                return Results.Json(new ChatReply(request.SessionId, "", true, pending.Data.Question,
                    ContextHashing.ContextHash(sessionContext), RunOutcome.Completed), JsonDefaults.Options);
            }
            sessionContext.ResolveQuestion(pending.Id, answer);
        }
        else
        {
            sessionContext.Create(options.SeedFactory(request.Message));
        }
        try
        {
            var result = await application.RunAsync(sessionContext, cancellationToken: context.RequestAborted)
                .ConfigureAwait(false);
            options.Store.Save(request.SessionId, sessionContext);
            var waiting = sessionContext.LatestPendingQuestion();
            var reply = new ChatReply(
                request.SessionId,
                options.ReplyFactory(result),
                waiting is not null,
                waiting?.Data.Question,
                result.Hash,
                result.Outcome,
                options.DataFactory?.Invoke(result));
            return Results.Json(reply, JsonDefaults.Options);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = ex.Message },
                JsonDefaults.Options, statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> HandleChatStreamAsync(
        HttpContext context,
        Application application,
        ReactifactChatOptions options)
    {
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (error is not null || request is null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sessionContext = options.Store.Load(request.SessionId) ?? new Context();
        if (sessionContext.LatestPendingQuestion() is { } pending)
        {
            var answer = options.PendingAnswerFactory?.Invoke(request.Message, pending.Data.AnswerTypeId);
            if (answer is null)
            {
                var waitingReply = new ChatReply(
                    request.SessionId, "", true, pending.Data.Question,
                    ContextHashing.ContextHash(sessionContext), RunOutcome.Completed);
                await StartChatSseAsync(context).ConfigureAwait(false);
                await WriteChatSseAsync(context, "message", waitingReply).ConfigureAwait(false);
                return Results.Empty;
            }
            sessionContext.ResolveQuestion(pending.Id, answer);
        }
        else
        {
            sessionContext.Create(options.SeedFactory(request.Message));
        }
        await StartChatSseAsync(context).ConfigureAwait(false);
        var channel = Channel.CreateUnbounded<ProgressEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        var writer = new ChatChannelProgress(channel.Writer);
        var drain = DrainChatProgressAsync(context.Response, channel.Reader, context.RequestAborted);
        RunResult? result = null;
        Exception? failure = null;
        try
        {
            result = await application
                .RunAsync(sessionContext, budget: null, progress: writer, cancellationToken: context.RequestAborted)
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
            failure = ex;
        }
        channel.Writer.TryComplete();
        await drain.ConfigureAwait(false);
        if (failure is not null)
        {
            await WriteChatSseAsync(context, "error",
                new Dictionary<string, object?> { ["error"] = failure.Message }).ConfigureAwait(false);
            return Results.Empty;
        }
        options.Store.Save(request.SessionId, sessionContext);
        var waiting = sessionContext.LatestPendingQuestion();
        var reply = new ChatReply(
            request.SessionId,
            options.ReplyFactory(result!),
            waiting is not null,
            waiting?.Data.Question,
            result!.Hash,
            result.Outcome,
            options.DataFactory?.Invoke(result));
        await WriteChatSseAsync(context, "message", reply).ConfigureAwait(false);
        return Results.Empty;
    }

    private static async Task<(ChatRequest? Request, string? Error)> ReadChatRequestAsync(HttpContext context)
    {
        ChatRequest? request;
        try
        {
            request = await JsonSerializer
                .DeserializeAsync<ChatRequest>(context.Request.Body, JsonDefaults.Options, context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return (null, "invalid JSON: " + ex.Message);
        }
        if (request is null || string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.Message))
        {
            return (null, "sessionId and message are required");
        }
        return (request, null);
    }

    private static async Task StartChatSseAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task DrainChatProgressAsync(
        HttpResponse response,
        ChannelReader<ProgressEvent> reader,
        CancellationToken cancellationToken)
    {
        await foreach (var progress in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var message = progress.Message ?? progress.Kind switch
            {
                ProgressKind.NodeStarted => $"Running {progress.Node}…",
                ProgressKind.GenerationStarted => "Thinking…",
                ProgressKind.RunStarted => "Starting…",
                _ => "",
            };
            if (message.Length == 0 && progress.Kind is not (ProgressKind.Status or ProgressKind.Agent or ProgressKind.Tool))
            {
                continue;
            }
            var payload = new Dictionary<string, object?>
            {
                ["kind"] = KindName(progress.Kind),
                ["message"] = message,
                ["node"] = progress.Node,
                ["generation"] = progress.Generation,
                ["data"] = progress.Data,
            };
            await WriteChatSseRawAsync(response, "status", payload, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task WriteChatSseAsync(HttpContext context, string eventName, object payload) =>
        WriteChatSseRawAsync(context.Response, eventName, payload, context.RequestAborted);

    private static async Task WriteChatSseRawAsync(
        HttpResponse response,
        string eventName,
        object payload,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string KindName(ProgressKind kind) => kind switch
    {
        ProgressKind.RunStarted => "run_start",
        ProgressKind.Status => "status",
        ProgressKind.Agent => "agent",
        ProgressKind.Tool => "tool",
        ProgressKind.RunCompleted => "run_end",
        ProgressKind.NodeStarted => "node_start",
        ProgressKind.NodeCompleted => "node_end",
        ProgressKind.GenerationStarted => "generation_start",
        ProgressKind.GenerationCompleted => "generation_end",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private sealed class ChatChannelProgress(ChannelWriter<ProgressEvent> writer) : IProgress<ProgressEvent>
    {
        public void Report(ProgressEvent value) => writer.TryWrite(value);
    }
}
