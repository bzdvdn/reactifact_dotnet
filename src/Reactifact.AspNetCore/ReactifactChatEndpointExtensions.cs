using System.Text.Json;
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
        ChatRequest? request;
        try
        {
            request = await JsonSerializer
                .DeserializeAsync<ChatRequest>(context.Request.Body, JsonDefaults.Options, context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = "invalid JSON: " + ex.Message },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        if (request is null || string.IsNullOrWhiteSpace(request.SessionId) || string.IsNullOrWhiteSpace(request.Message))
        {
            return Results.Json(new Dictionary<string, object?> { ["error"] = "sessionId and message are required" },
                JsonDefaults.Options, statusCode: StatusCodes.Status400BadRequest);
        }
        var sessionContext = options.Store.Load(request.SessionId) ?? new Context();
        if (sessionContext.LatestPendingQuestion() is { } pending)
        {
            if (options.PendingAnswerFactory is null)
            {
                return Results.Json(new ChatReply(request.SessionId, "", true, pending.Data.Question,
                    ContextHashing.ContextHash(sessionContext), RunOutcome.Completed), JsonDefaults.Options);
            }
            var answer = options.PendingAnswerFactory(request.Message, pending.Data.AnswerTypeId);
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
}
