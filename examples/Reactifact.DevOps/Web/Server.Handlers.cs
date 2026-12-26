using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Reactifact;

namespace Reactifact.DevOps;

public static partial class DevOpsServer
{
    private static string? ResolveUser(HttpContext context, out IResult? failure)
    {
        failure = null;
        var user = context.Request.Headers["X-User"].FirstOrDefault() ?? AdminUser;
        if (DevOpsPolicy.Principals.ContainsKey(user))
        {
            return user;
        }
        context.Response.Headers["X-Allowed-Users"] = string.Join(", ", DevOpsPolicy.Principals.Keys.OrderBy(key => key, StringComparer.Ordinal));
        failure = Results.Json(new Dictionary<string, object?>
        {
            ["error"] = $"unknown devops user '{user}'",
        }, JsonDefaults.Options, statusCode: StatusCodes.Status401Unauthorized);
        return null;
    }

    private static async Task<IResult> HandleChatAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        ISessionStore sessions)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
        var (request, error) = await ReadChatRequestAsync(context).ConfigureAwait(false);
        if (request is null || error is not null)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = error ?? "invalid request" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sid = request.Value.SessionId ?? Guid.NewGuid().ToString("N");
        var turn = await chatFor(user!).InvokeAsync(request.Value.Message, sid, context.RequestAborted)
            .ConfigureAwait(false);
        return Results.Json(new Dictionary<string, object?>
        {
            ["sessionId"] = turn.SessionId,
            ["reply"] = turn.Reply,
            ["waiting"] = turn.Waiting,
            ["pendingQuestion"] = turn.PendingQuestion,
            ["hash"] = turn.Hash,
            ["outcome"] = turn.Outcome.ToString(),
            ["data"] = turn.Data,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleChatStreamAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        ISessionStore sessions)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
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
            await foreach (var item in chatFor(user!).StreamAsync(request.Value.Message, sid, context.RequestAborted)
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
                                ["source_kind"] = item.SourceKind,
                                ["data"] = item.Data.Count == 0 ? null : item.Data,
                            }, context.RequestAborted).ConfigureAwait(false);
                        break;
                    case ChatEventKind.Message:
                        if (item.Result is { } result)
                        {
                            await WriteSseAsync(context.Response, "message", new Dictionary<string, object?>
                            {
                                ["session_id"] = result.SessionId,
                                ["reply"] = result.Reply,
                                ["waiting"] = result.Waiting,
                                ["pending_question"] = result.PendingQuestion,
                                ["hash"] = result.Hash,
                                ["outcome"] = result.Outcome.ToString(),
                                ["data"] = result.Data,
                            }, context.RequestAborted).ConfigureAwait(false);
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

    private static IResult HandleLegacyHistory(ISessionStore sessions, string sessionId)
    {
        var saved = sessions.Load(sessionId);
        if (saved is null)
        {
            return Results.NotFound();
        }
        var artifacts = saved.ListAll().Select(artifact => new Dictionary<string, object?>
        {
            ["id"] = artifact.Id,
            ["type"] = ArtifactTypes.IdOf(artifact.DataType),
            ["version"] = artifact.Version,
            ["sha256"] = artifact.ContentHash,
            ["data"] = JsonSerializer.SerializeToElement(artifact.Data, artifact.DataType, JsonDefaults.Options),
        }).ToArray();
        return Results.Json(new Dictionary<string, object?>
        {
            ["sessionId"] = sessionId,
            ["artifacts"] = artifacts,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleRunHistoryAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        string sessionId)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
        var state = await chatFor(user!).HistoryAsync(sessionId, context.RequestAborted).ConfigureAwait(false);
        return Results.Json(state ?? new Dictionary<string, object?>
        {
            ["messages"] = Array.Empty<object>(),
            ["waiting"] = false,
            ["pendingQuestion"] = null,
            ["last"] = null,
        }, JsonDefaults.Options);
    }

    private static async Task<IResult> HandleDeleteRunAsync(
        HttpContext context,
        Func<string, Chat> chatFor,
        string sessionId)
    {
        var user = ResolveUser(context, out var failure);
        if (failure is not null)
        {
            return failure;
        }
        await chatFor(user!).DeleteSessionAsync(sessionId, context.RequestAborted).ConfigureAwait(false);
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
