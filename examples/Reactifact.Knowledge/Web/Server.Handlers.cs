using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Reactifact;

namespace Reactifact.KnowledgeExample;

public static partial class KnowledgeServer
{
    private static async Task<IResult> HandleChatStreamAsync(HttpContext context, Chat chat)
    {
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (request is null || error is not null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sid = request.Value.SessionId ?? Guid.NewGuid().ToString("N");
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
        try
        {
            await foreach (var item in chat.StreamAsync(request.Value.Message, sid, context.RequestAborted)
                               .ConfigureAwait(false))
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
                        await WriteSseAsync(context.Response,
                            item.Kind == ChatEventKind.Tool ? "tool" : "status",
                            new Dictionary<string, object?>
                            {
                                ["message"] = item.Message,
                                ["data"] = item.Data.Count == 0 ? null : item.Data,
                            }, context.RequestAborted).ConfigureAwait(false);
                        break;
                    case ChatEventKind.Message:
                        if (item.Result is { } result)
                        {
                            await WriteSseAsync(context.Response, "message", MessagePayload(result),
                                context.RequestAborted).ConfigureAwait(false);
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
            await WriteSseAsync(context.Response, "error",
                new Dictionary<string, object?> { ["error"] = ex.Message }, context.RequestAborted)
                .ConfigureAwait(false);
        }
        return Results.Empty;
    }

    private static async Task<IResult> HandleChatAsync(HttpContext context, Chat chat)
    {
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (request is null || error is not null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sid = request.Value.SessionId ?? Guid.NewGuid().ToString("N");
        var turn = await chat.InvokeAsync(request.Value.Message, sid, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(MessagePayload(turn), JsonDefaults.Options);
    }

    private static Dictionary<string, object?> MessagePayload(ChatTurnResult result)
    {
        var payload = new Dictionary<string, object?>
        {
            ["session_id"] = result.SessionId,
            ["reply"] = result.Reply,
            ["waiting"] = result.Waiting,
            ["sources"] = Array.Empty<string>(),
            ["claims"] = Array.Empty<object>(),
            ["calculations"] = Array.Empty<object>(),
        };
        if (result.Data is IDictionary<string, object?> state)
        {
            foreach (var key in new[] { "sources", "claims", "calculations", "insufficient" })
            {
                if (state.TryGetValue(key, out var value))
                {
                    payload[key] = value;
                }
            }
        }
        return payload;
    }

    private static async Task<IResult> HandleHistoryAsync(string sessionId, HttpContext context, Chat chat)
    {
        var state = await chat.HistoryAsync(sessionId, context.RequestAborted).ConfigureAwait(false)
                    ?? new Dictionary<string, object?>
                    {
                        ["messages"] = Array.Empty<object>(),
                        ["waiting"] = false,
                    };
        return Results.Json(state, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleDeleteAsync(string sessionId, HttpContext context, Chat chat)
    {
        await chat.DeleteSessionAsync(sessionId, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(new Dictionary<string, object?> { ["ok"] = true }, JsonDefaults.Options);
    }

    private static async Task<((string Message, string? SessionId)? Request, string? Error)> ReadChatRequestAsync(
        HttpContext context)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body,
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, "message is required");
            }
            string? message = null;
            if (root.TryGetProperty("message", out var messageElement) &&
                messageElement.ValueKind == JsonValueKind.String)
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
        catch (JsonException ex)
        {
            return (null, "invalid JSON: " + ex.Message);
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
}
