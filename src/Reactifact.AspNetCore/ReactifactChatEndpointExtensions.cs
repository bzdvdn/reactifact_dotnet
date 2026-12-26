using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Reactifact.AspNetCore;

/// <summary>Session-based HTTP chat endpoints over a Reactifact application.</summary>
public static class ReactifactChatEndpointExtensions
{
    /// <summary>
    /// Maps the legacy chat endpoints (<c>POST /chat</c>, <c>POST /chat/stream</c>,
    /// <c>GET /chat/history/{sessionId}</c>) and the canonical chat contract
    /// (<c>POST /api/chat/stream</c> SSE with <c>session</c>/<c>status</c>/<c>tool</c>/<c>message</c>,
    /// <c>POST /api/chat</c>, <c>GET /api/runs/{sessionId}</c>,
    /// <c>DELETE /api/runs/{sessionId}</c> plus <c>/runs</c> aliases). All endpoints
    /// share one <see cref="Chat"/> engine with per-session locking.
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
        var needsOwnership = options.OwnerResolver is not null ||
                             EndpointSecurity.WillRequireAuthorization(endpoints, options.RequireAuthorization);
        if (needsOwnership && options.OwnerStore is null && options.Store is not ISessionOwnerStore)
        {
            throw new InvalidOperationException(
                "owner-scoped chat requires a session store implementing ISessionOwnerStore " +
                "or an explicit ReactifactChatOptions.OwnerStore");
        }
        var effective = application;
        if (options.RedactTraces && effective.Resources.Redactor is null)
        {
            effective = effective.WithResources(effective.Resources.WithRedactor(new RegexRedactor()));
        }
        var chat = new Chat(effective, new ChatConfig
        {
            Store = options.Store,
            SeedFactory = (message, _) => options.SeedFactory(message),
            PendingAnswerFactory = options.PendingAnswerFactory,
            ReplyFactory = options.ReplyFactory,
            DataFactory = options.DataFactory,
            HistoryFactory = options.HistoryFactory,
            ExposeErrorDetails = options.ExposeErrorDetails,
            MaxRequestBodyBytes = options.MaxRequestBodyBytes,
            OwnerStore = options.OwnerStore,
            LockProvider = options.LockProvider,
        });
        var group = endpoints.MapGroup(prefix.TrimEnd('/'));
        group.MapPost("/chat", (Delegate)((HttpContext context) => HandleChatAsync(context, chat, options)));
        group.MapPost("/chat/stream", (Delegate)((HttpContext context) =>
            HandleLegacyChatStreamAsync(context, chat, options)));
        group.MapGet("/chat/history/{sessionId}", (string sessionId, HttpContext context) =>
            HandleLegacyHistoryAsync(options, chat, sessionId, context));
        group.MapPost("/api/chat/stream", (Delegate)((HttpContext context) =>
            HandleCanonicalChatStreamAsync(context, chat, options)));
        group.MapPost("/api/chat", (Delegate)((HttpContext context) => HandleCanonicalChatAsync(context, chat, options)));
        group.MapGet("/api/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleRunHistoryAsync(sessionId, context, chat, options));
        group.MapDelete("/api/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleDeleteRunAsync(sessionId, context, chat, options));
        group.MapGet("/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleRunHistoryAsync(sessionId, context, chat, options));
        group.MapDelete("/runs/{sessionId}", (string sessionId, HttpContext context) =>
            HandleDeleteRunAsync(sessionId, context, chat, options));
        EndpointSecurity.Apply(endpoints, group, options.RequireAuthorization);
        return group;
    }

    private static async Task<IResult> HandleChatAsync(HttpContext context, Chat chat, ReactifactChatOptions options)
    {
        if (RequestSizeLimit.Enforce(context, chat.Options.MaxRequestBodyBytes) is { } tooLarge)
        {
            return tooLarge;
        }
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (error is not null || request is null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var ownerId = PrincipalResolver.Resolve(context, options.OwnerResolver);
        if (await CheckAccessAsync(chat, request.SessionId, ownerId, context.RequestAborted).ConfigureAwait(false)
            is { } denied)
        {
            return denied;
        }
        try
        {
            var turn = await chat.InvokeAsync(request.Message, request.SessionId, ownerId, context.RequestAborted)
                .ConfigureAwait(false);
            if (IsSessionConflict(turn))
            {
                return Conflict();
            }
            if (IsTurnFailed(turn))
            {
                return TurnError(chat, turn);
            }
            return Results.Json(ToLegacyReply(turn), JsonDefaults.Options);
        }
        catch (SessionAccessDeniedException)
        {
            return Forbidden();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Results.Json(new Dictionary<string, object?>
            {
                ["error"] = chat.Options.ExposeErrorDetails ? ex.Message : "chat_failed",
            },
                JsonDefaults.Options, statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> HandleLegacyChatStreamAsync(
        HttpContext context, Chat chat, ReactifactChatOptions options)
    {
        if (RequestSizeLimit.Enforce(context, chat.Options.MaxRequestBodyBytes) is { } tooLarge)
        {
            return tooLarge;
        }
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (error is not null || request is null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var ownerId = PrincipalResolver.Resolve(context, options.OwnerResolver);
        if (await CheckAccessAsync(chat, request.SessionId, ownerId, context.RequestAborted).ConfigureAwait(false)
            is { } denied)
        {
            return denied;
        }
        await StartChatSseAsync(context).ConfigureAwait(false);
        try
        {
            await foreach (var item in chat.StreamAsync(request.Message, request.SessionId, ownerId,
                               context.RequestAborted).ConfigureAwait(false))
            {
                if (item.Kind == ChatEventKind.Session)
                {
                    continue;
                }
                if (item.Kind is ChatEventKind.Status or ChatEventKind.Tool)
                {
                    var payload = new Dictionary<string, object?>
                    {
                        ["kind"] = item.SourceKind,
                        ["message"] = item.Message,
                        ["data"] = item.Data.Count == 0 ? null : item.Data,
                    };
                    await WriteSseAsync(context.Response, "status", payload, context.RequestAborted).ConfigureAwait(false);
                }
                else if (item.Result is { } result)
                {
                    if (IsSessionConflict(result))
                    {
                        await WriteSseAsync(context.Response, "error",
                            new Dictionary<string, object?> { ["error"] = "session_conflict" },
                            context.RequestAborted).ConfigureAwait(false);
                        continue;
                    }
                    await WriteSseAsync(context.Response, "message", ToLegacyReply(result), context.RequestAborted)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await WriteSseAsync(context.Response, "error",
                new Dictionary<string, object?>
                {
                    ["error"] = chat.Options.ExposeErrorDetails ? ex.Message : "chat_failed",
                }, context.RequestAborted).ConfigureAwait(false);
        }
        return Results.Empty;
    }

    private static async Task<IResult> HandleCanonicalChatStreamAsync(
        HttpContext context, Chat chat, ReactifactChatOptions options)
    {
        if (RequestSizeLimit.Enforce(context, chat.Options.MaxRequestBodyBytes) is { } tooLarge)
        {
            return tooLarge;
        }
        var (request, error) = await ReadCanonicalChatRequestAsync(context).ConfigureAwait(false);
        if (error is not null || request is null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var ownerId = PrincipalResolver.Resolve(context, options.OwnerResolver);
        if (await CheckAccessAsync(chat, request.Value.SessionId, ownerId, context.RequestAborted)
                .ConfigureAwait(false) is { } denied)
        {
            return denied;
        }
        await StartChatSseAsync(context).ConfigureAwait(false);
        try
        {
            await foreach (var item in chat.StreamAsync(request.Value.Message, request.Value.SessionId, ownerId,
                               context.RequestAborted).ConfigureAwait(false))
            {
                switch (item.Kind)
                {
                    case ChatEventKind.Session:
                        await WriteSseAsync(context.Response, "session",
                            new Dictionary<string, object?> { ["session_id"] = item.SessionId },
                            context.RequestAborted).ConfigureAwait(false);
                        break;
                    case ChatEventKind.Status:
                    case ChatEventKind.Tool:
                        var payload = new Dictionary<string, object?>
                        {
                            ["message"] = item.Message,
                            ["source_kind"] = item.SourceKind,
                        };
                        if (item.Data.Count > 0)
                        {
                            payload["data"] = item.Data;
                        }
                        await WriteSseAsync(context.Response,
                            item.Kind == ChatEventKind.Tool ? "tool" : "status",
                            payload, context.RequestAborted).ConfigureAwait(false);
                        break;
                    case ChatEventKind.Message:
                        if (item.Result is { } result)
                        {
                            if (IsSessionConflict(result))
                            {
                                await WriteSseAsync(context.Response, "error",
                                    new Dictionary<string, object?>
                                    {
                                        ["error"] = new Dictionary<string, object?>
                                        {
                                            ["code"] = "session_conflict",
                                            ["message"] = "session was modified concurrently; retry the turn",
                                        },
                                    }, context.RequestAborted).ConfigureAwait(false);
                                continue;
                            }
                            await WriteSseAsync(context.Response, "message", result, context.RequestAborted)
                                .ConfigureAwait(false);
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await WriteSseAsync(context.Response, "error", new Dictionary<string, object?>
            {
                ["error"] = new Dictionary<string, object?>
                {
                    ["code"] = chat.Options.ExposeErrorDetails ? ex.GetType().Name : "chat_failed",
                    ["message"] = chat.Options.ExposeErrorDetails ? ex.Message : "chat_failed",
                },
                ["message"] = chat.Options.ExposeErrorDetails ? ex.Message : "chat_failed",
            }, context.RequestAborted).ConfigureAwait(false);
        }
        return Results.Empty;
    }

    private static async Task<IResult> HandleCanonicalChatAsync(
        HttpContext context, Chat chat, ReactifactChatOptions options)
    {
        if (RequestSizeLimit.Enforce(context, chat.Options.MaxRequestBodyBytes) is { } tooLarge)
        {
            return tooLarge;
        }
        var (request, error) = await ReadCanonicalChatRequestAsync(context).ConfigureAwait(false);
        if (error is not null || request is null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var ownerId = PrincipalResolver.Resolve(context, options.OwnerResolver);
        if (await CheckAccessAsync(chat, request.Value.SessionId, ownerId, context.RequestAborted)
                .ConfigureAwait(false) is { } denied)
        {
            return denied;
        }
        try
        {
            var turn = await chat.InvokeAsync(request.Value.Message, request.Value.SessionId, ownerId,
                context.RequestAborted).ConfigureAwait(false);
            if (IsSessionConflict(turn))
            {
                return Conflict();
            }
            if (IsTurnFailed(turn))
            {
                return TurnError(chat, turn);
            }
            return Results.Json(turn, JsonDefaults.Options);
        }
        catch (SessionAccessDeniedException)
        {
            return Forbidden();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Results.Json(new Dictionary<string, object?>
            {
                ["error"] = chat.Options.ExposeErrorDetails ? ex.Message : "chat_failed",
            },
                JsonDefaults.Options, statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> HandleRunHistoryAsync(
        string sessionId, HttpContext context, Chat chat, ReactifactChatOptions options)
    {
        var ownerId = PrincipalResolver.Resolve(context, options.OwnerResolver);
        try
        {
            var state = await chat.HistoryAsync(sessionId, ownerId, context.RequestAborted).ConfigureAwait(false);
            return Results.Json(state, JsonDefaults.Options);
        }
        catch (SessionAccessDeniedException)
        {
            return Forbidden();
        }
    }

    private static async Task<IResult> HandleDeleteRunAsync(
        string sessionId, HttpContext context, Chat chat, ReactifactChatOptions options)
    {
        var ownerId = PrincipalResolver.Resolve(context, options.OwnerResolver);
        try
        {
            await chat.DeleteSessionAsync(sessionId, ownerId, context.RequestAborted).ConfigureAwait(false);
            return Results.Json(new Dictionary<string, object?> { ["ok"] = true }, JsonDefaults.Options);
        }
        catch (SessionAccessDeniedException)
        {
            return Forbidden();
        }
    }

    private static async Task<IResult> HandleLegacyHistoryAsync(
        ReactifactChatOptions options, Chat chat, string sessionId, HttpContext context)
    {
        var ownerId = PrincipalResolver.Resolve(context, options.OwnerResolver);
        try
        {
            await chat.CheckAccessAsync(sessionId, ownerId, context.RequestAborted).ConfigureAwait(false);
        }
        catch (SessionAccessDeniedException)
        {
            return Forbidden();
        }
        var saved = options.Store is IAsyncSessionStore asyncStore
            ? await asyncStore.LoadAsync(sessionId, context.RequestAborted).ConfigureAwait(false)
            : await Task.Run(() => options.Store.Load(sessionId), context.RequestAborted).ConfigureAwait(false);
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
    }

    private static ChatReply ToLegacyReply(ChatTurnResult result) => new(
        result.SessionId,
        result.Reply,
        result.Waiting,
        result.PendingQuestion,
        result.Hash,
        result.Outcome,
        result.Data);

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

    private static async Task<((string Message, string? SessionId)? Request, string? Error)> ReadCanonicalChatRequestAsync(
        HttpContext context)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument
                .ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return (null, "invalid JSON: " + ex.Message);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, "message is required");
            }
            string? message = null;
            if (root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
            {
                message = messageElement.GetString();
            }
            if (string.IsNullOrWhiteSpace(message))
            {
                return (null, "message is required");
            }
            string? sessionId = null;
            if (root.TryGetProperty("session_id", out var snake) && snake.ValueKind == JsonValueKind.String)
            {
                sessionId = snake.GetString();
            }
            if (string.IsNullOrWhiteSpace(sessionId) &&
                root.TryGetProperty("sessionId", out var camel) && camel.ValueKind == JsonValueKind.String)
            {
                sessionId = camel.GetString();
            }
            return ((message!, string.IsNullOrWhiteSpace(sessionId) ? null : sessionId), null);
        }
    }

    private static async ValueTask<IResult?> CheckAccessAsync(
        Chat chat, string? sessionId, string? ownerId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }
        try
        {
            await chat.CheckAccessAsync(sessionId, ownerId, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (SessionAccessDeniedException)
        {
            return Forbidden();
        }
    }

    private static IResult Forbidden() =>
        Results.Json(new Dictionary<string, object?> { ["error"] = "session access denied" },
            JsonDefaults.Options, statusCode: StatusCodes.Status403Forbidden);

    private static IResult Conflict() =>
        Results.Json(new Dictionary<string, object?>
        {
            ["error"] = "session_conflict",
            ["message"] = "session was modified concurrently; retry the turn",
        }, JsonDefaults.Options, statusCode: StatusCodes.Status409Conflict);

    private static bool IsSessionConflict(ChatTurnResult result) =>
        result.Data is IReadOnlyDictionary<string, object?> data &&
        data.TryGetValue("error_code", out var code) &&
        string.Equals(code as string, "session_conflict", StringComparison.Ordinal);

    private static bool IsTurnFailed(ChatTurnResult result) =>
        result.Data is IReadOnlyDictionary<string, object?> data &&
        data.TryGetValue("error_code", out var code) &&
        string.Equals(code as string, "turn_failed", StringComparison.Ordinal);

    private static IResult TurnError(Chat chat, ChatTurnResult result)
    {
        var message = result.Data is IReadOnlyDictionary<string, object?> data &&
                      data.TryGetValue("error", out var error) && error is not null
            ? error.ToString() ?? "turn_failed"
            : "turn_failed";
        return Results.Json(new Dictionary<string, object?>
        {
            ["error"] = chat.Options.ExposeErrorDetails ? message : "turn_failed",
            ["error_code"] = "turn_failed",
        }, JsonDefaults.Options, statusCode: StatusCodes.Status500InternalServerError);
    }

    private static async Task StartChatSseAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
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
}
