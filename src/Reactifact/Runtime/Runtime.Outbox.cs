using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;

namespace Reactifact;

internal sealed partial class Runtime
{
    private static Task DrainOutboxAsync(TurnState state, Context context) =>
        OutboxDrainer.DrainAsync(
            context, state.Dispatcher, state.OutboxRetry, state.OnDispatchError, state.Resources, state.Token);

    private static string ReturnId(ArtifactEvent? trigger, RuntimeResources resources, object data)
    {
        if (trigger is not null)
        {
            var prefix = ArtifactTypes.PrefixOf(data.GetType());
            return $"{prefix}:{trigger.ArtifactId}:{Hashing.ShortHash(data)}";
        }
        return resources.IdFactory?.Invoke(ArtifactTypes.PrefixOf(data.GetType())) ?? AutoIds.For(data);
    }

    // --------------------------------------------------------------- HITL

    private static void BridgeResolvedQuestions(Context context)
    {
        foreach (var questionArtifact in context.List<PendingQuestion>())
        {
            var question = questionArtifact.Data;
            if (question.Status != QuestionStatus.Resolved || question.Resolution is null)
            {
                continue;
            }
            if (!ArtifactTypes.TryResolve(question.AnswerTypeId, out var answerType) || answerType is null)
            {
                throw new InvalidOperationException(
                    $"pending question '{questionArtifact.Id}': unknown answer type '{question.AnswerTypeId}'. " +
                    "Register the answer type with ArtifactTypes.Register<T>().");
            }
            var answerId = $"{ArtifactTypes.PrefixOf(answerType)}:{questionArtifact.Id}";
            if (context.Get(answerId) is not null)
            {
                continue;
            }
            var resolution = question.Resolution;
            if (!answerType.IsInstanceOfType(resolution))
            {
                if (resolution is JsonElement element)
                {
                    resolution = JsonSerializer.Deserialize(element.GetRawText(), answerType,
                        JsonDefaults.Options);
                }
                if (resolution is null || !answerType.IsInstanceOfType(resolution))
                {
                    throw new InvalidOperationException(
                        $"pending question '{questionArtifact.Id}': answer is not a {answerType.Name}");
                }
            }
            var patch = new Patch { Author = "human" };
            patch.Reads.Add(questionArtifact.Id);
            patch.Operations.Add(new CreateOperation(answerId, resolution));
            patch.Operations.Add(new LinkOperation(answerId, Relations.DerivedFrom, questionArtifact.Id));
            patch.Operations.Add(new UpdateOperation(questionArtifact.Id,
                question with { Status = QuestionStatus.Answered }, questionArtifact.Version));
            context.ApplyPatch(patch);
        }
    }
}

/// <summary>Shared outbox drain used by the runtime and explicit application flush.</summary>
internal static class OutboxDrainer
{
    public static async Task<int> DrainAsync(
        Context context,
        IOutboxDispatcher? dispatcher,
        OutboxRetryPolicy? retryPolicy,
        Action<Artifact<PendingAction>, Exception>? onDispatchError,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        if (dispatcher is null)
        {
            return 0;
        }
        var logger = ReactifactLog.CreateLogger(resources, "Reactifact.Outbox");
        var retry = retryPolicy ?? new OutboxRetryPolicy();
        retry.Validate();
        var maxAttempts = Math.Max(1, retry.MaxAttempts);
        var pending = context.PendingActions();
        var processed = 0;
        foreach (var original in pending)
        {
            var action = original;
            processed++;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    await dispatcher.DispatchAsync(action, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (attempt < maxAttempts)
                    {
                        logger.LogWarning(ex,
                            "outbox dispatch failed action={ActionId} kind={Kind} attempt={Attempt} retrying=true",
                            action.Id, action.Data.Kind, attempt);
                        action = MarkAction(context, action, ActionStatus.Pending, ex.Message, incrementAttempt: true);
                        var delay = retry.DelayBeforeRetry(attempt);
                        if (delay > TimeSpan.Zero)
                        {
                            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                        }
                        continue;
                    }
                    logger.LogError(ex,
                        "outbox dispatch failed action={ActionId} kind={Kind} attempt={Attempt} retrying=false",
                        action.Id, action.Data.Kind, attempt);
                    action = MarkAction(context, action, ActionStatus.Failed, ex.Message, incrementAttempt: true);
                    if (onDispatchError is not null)
                    {
                        try
                        {
                            onDispatchError(action, ex);
                        }
                        catch (Exception)
                        {
                            // Observability is best-effort and must never break the run.
                        }
                    }
                    throw;
                }
                logger.LogDebug("outbox dispatched action={ActionId} kind={Kind}",
                    action.Id, action.Data.Kind);
                MarkAction(context, action, ActionStatus.Dispatched, null, incrementAttempt: false);
                break;
            }
        }
        return processed;
    }

    private static Artifact<PendingAction> MarkAction(
        Context context,
        Artifact<PendingAction> action,
        ActionStatus status,
        string? error,
        bool incrementAttempt)
    {
        var updated = action.Data with
        {
            Status = status,
            Error = error,
            Attempts = action.Data.Attempts + (incrementAttempt ? 1 : 0),
        };
        var patch = new Patch { Author = "outbox" };
        patch.Operations.Add(new UpdateOperation(action.Id, updated, action.Version));
        context.ApplyPatch(patch);
        return context.Require<PendingAction>(action.Id);
    }
}
