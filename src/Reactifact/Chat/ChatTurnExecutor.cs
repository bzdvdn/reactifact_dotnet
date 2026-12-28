using System.Threading.Channels;

namespace Reactifact;

/// <summary>
/// Executes one chat turn: loads the session context, bridges pending human
/// questions or seeds a new message, runs the application, applies bounded
/// memory and saves with optimistic concurrency. Application-level failures
/// degrade to a fallback <see cref="ChatTurnResult"/> carrying error data.
/// </summary>
internal sealed class ChatTurnExecutor(Application application, ChatConfig options)
{
    private readonly Application _application = application;
    private readonly ChatConfig _options = options;

    private ISessionOwnerStore? OwnerStore => _options.OwnerStore ?? _options.Store as ISessionOwnerStore;

    public async Task<ChatTurnResult> ExecuteAsync(
        string sessionId,
        string message,
        string? ownerId,
        IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, object?>? request = null)
    {
        try
        {
            var loaded = await ChatSessionStoreAccess.LoadAsync(_options.Store, sessionId, cancellationToken)
                .ConfigureAwait(false);
            var existing = loaded.Context;
            var context = existing ?? new Context();
            var pending = context.LatestPendingQuestion();
            if (pending is not null)
            {
                var answer = _options.PendingAnswerFactory?.Invoke(message, pending.Data.AnswerTypeId);
                if (answer is null)
                {
                    return new ChatTurnResult(
                        sessionId,
                        "",
                        Waiting: true,
                        PendingQuestion: pending.Data.Question,
                        Hash: ContextHashing.ContextHash(context),
                        RunOutcome.Completed);
                }
                context.ResolveQuestion(pending.Id, answer);
            }
            else
            {
                context.Create(_options.SeedFactory(message, sessionId));
            }
            var runApplication = _application.WithResourceContext(
                _application.ResourceContext with
                {
                    SessionId = sessionId,
                    OwnerId = ownerId ?? _application.ResourceContext.OwnerId,
                    Request = MergeRequest(_application.ResourceContext.Request, request),
                });
            var result = await runApplication
                .RunAsync(context, budget: null, progress: progress, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (_options.Memory is { } memory)
            {
                await ApplyMemoryAsync(context, memory, cancellationToken).ConfigureAwait(false);
            }
            await ChatSessionStoreAccess.SaveAsync(_options.Store, sessionId, context, loaded, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(ownerId) && OwnerStore is { } owners &&
                !await owners.TryClaimOwnerAsync(sessionId, ownerId, cancellationToken).ConfigureAwait(false))
            {
                throw new SessionAccessDeniedException(sessionId);
            }
            var waiting = context.LatestPendingQuestion();
            return new ChatTurnResult(
                sessionId,
                _options.ReplyFactory(result),
                waiting is not null,
                waiting?.Data.Question,
                result.Hash,
                result.Outcome,
                _options.DataFactory?.Invoke(result));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var errorData = new Dictionary<string, object?>
            {
                ["error"] = _options.ExposeErrorDetails ? ex.Message : "turn_failed",
                ["error_code"] = ex is SessionConcurrencyException ? "session_conflict" : "turn_failed",
            };
            return new ChatTurnResult(
                sessionId,
                _options.FallbackReply,
                Waiting: false,
                PendingQuestion: null,
                Hash: "",
                RunOutcome.Completed,
                errorData);
        }
    }

    public ChatEvent? MapProgress(string sessionId, ProgressEvent progress)
    {
        if (_options.ProgressFilter is { } filter && !filter(progress))
        {
            return null;
        }
        if (_options.StatusKinds is { } statusKinds && !statusKinds.Contains(progress.Kind))
        {
            return null;
        }
        ChatEventKind kind;
        if (progress.Kind == ProgressKind.Tool)
        {
            kind = ChatEventKind.Tool;
        }
        else if (progress.Kind is ProgressKind.Status or ProgressKind.Agent ||
                 !string.IsNullOrWhiteSpace(progress.Message) ||
                 progress.Kind == ProgressKind.NodeStarted)
        {
            kind = ChatEventKind.Status;
        }
        else
        {
            return null;
        }
        var text = progress.Message;
        if (string.IsNullOrWhiteSpace(text) && progress.Kind == ProgressKind.NodeStarted)
        {
            text = $"Running {progress.Node}…";
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return new ChatEvent
        {
            Kind = kind,
            SessionId = sessionId,
            Message = text,
            Data = progress.Data ?? new Dictionary<string, object?>(),
            SourceKind = KindName(progress.Kind),
        };
    }

    private static IReadOnlyDictionary<string, object?> MergeRequest(
        IReadOnlyDictionary<string, object?> baseRequest,
        IReadOnlyDictionary<string, object?>? turnRequest)
    {
        if (turnRequest is null || turnRequest.Count == 0)
        {
            return baseRequest;
        }
        var merged = new Dictionary<string, object?>(baseRequest, StringComparer.Ordinal);
        foreach (var pair in turnRequest)
        {
            merged[pair.Key] = pair.Value;
        }
        return merged;
    }

    private async Task ApplyMemoryAsync(Context context, ChatMemory memory, CancellationToken cancellationToken)
    {
        if (memory.MessageTypes.Count > 0 && memory.Keep is { } keep)
        {
            var messageArtifacts = context.ListAll()
                .Where(artifact => memory.MessageTypes.Any(type => type.IsAssignableFrom(artifact.DataType)))
                .ToList();
            if (messageArtifacts.Count > keep)
            {
                var stale = messageArtifacts.Take(messageArtifacts.Count - keep).ToArray();
                string? digestText = null;
                if (memory.Summarize is not null)
                {
                    var previous = context.Get(memory.DigestId);
                    var previousText = previous is not null && ChatTranscript.TryGetText(previous.Data, out var text)
                        ? text
                        : "";
                    digestText = await memory.Summarize(
                        _application.Resources, previousText, stale, cancellationToken).ConfigureAwait(false);
                }
                var patch = new Patch { Author = "chat-memory" };
                if (memory.Summarize is not null)
                {
                    var summary = digestText ?? "";
                    patch.Operations.Add(new CreateOperation(
                        memory.DigestId,
                        memory.BuildSummary?.Invoke(summary) ?? new ChatDigest(summary)));
                }
                foreach (var artifact in stale)
                {
                    patch.Operations.Add(new DeleteOperation(artifact.Id));
                }
                context.ApplyPatch(patch);
            }
        }
        if (memory.KeepCommits is not null || memory.KeepVersionsPerArtifact is not null)
        {
            context.CompactHistory(
                memory.KeepCommits ?? int.MaxValue,
                memory.KeepVersionsPerArtifact ?? int.MaxValue);
        }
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
}

/// <summary>Forwards progress as bounded-channel chat frames; drops transient frames when full.</summary>
internal sealed class ChatProgressSink(
    string sessionId,
    ChannelWriter<ChatEvent> writer,
    ChatTurnExecutor executor) : IProgress<ProgressEvent>
{
    public void Report(ProgressEvent value)
    {
        if (executor.MapProgress(sessionId, value) is { } item)
        {
            writer.TryWrite(item);
        }
    }
}
