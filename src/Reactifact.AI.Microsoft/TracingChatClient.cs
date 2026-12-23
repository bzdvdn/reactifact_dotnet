using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>
/// Decorating <see cref="IChatClient"/> that records every call (model, token
/// usage, duration, error) into the active <see cref="RunTrace"/> and emits a
/// <c>reactifact.llm</c> activity on <see cref="ReactifactTelemetry.Source"/>.
/// </summary>
public sealed class TracingChatClient(IChatClient inner) : IChatClient
{
    private readonly IChatClient _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.llm");
        var watch = Stopwatch.StartNew();
        try
        {
            var response = await _inner.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            var model = response.ModelId ?? options?.ModelId;
            var prompt = response.Usage?.InputTokenCount;
            var completion = response.Usage?.OutputTokenCount;
            activity?.SetTag("reactifact.llm.model", model);
            activity?.SetTag("reactifact.llm.succeeded", true);
            var transcript = messages.Select(message => new LlmMessageTrace(
                message.Role.ToString().ToLowerInvariant(),
                message.Text,
                message.AuthorName)).ToArray();
            ReactifactTelemetry.RecordLlmCall(
                model, prompt, completion, true, watch.Elapsed.TotalMilliseconds,
                response: response.Text,
                messages: transcript,
                startedAt: DateTimeOffset.UtcNow - watch.Elapsed);
            return response;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.llm.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordLlmCall(
                options?.ModelId, null, null, false, watch.Elapsed.TotalMilliseconds, ex.Message,
                messages: messages.Select(message => new LlmMessageTrace(
                    message.Role.ToString().ToLowerInvariant(),
                    message.Text,
                    message.AuthorName)).ToArray(),
                startedAt: DateTimeOffset.UtcNow - watch.Elapsed);
            throw;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.llm");
        var watch = Stopwatch.StartNew();
        var succeeded = false;
        string? error = null;
        try
        {
            await using var enumerator = _inner
                .GetStreamingResponseAsync(messages, options, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                ChatResponseUpdate current;
                try
                {
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        succeeded = true;
                        break;
                    }
                    current = enumerator.Current;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                    throw;
                }
                if (current.ModelId is { } model)
                {
                    activity?.SetTag("reactifact.llm.model", model);
                }
                yield return current;
            }
        }
        finally
        {
            activity?.SetTag("reactifact.llm.succeeded", succeeded);
            ReactifactTelemetry.RecordLlmCall(
                options?.ModelId, null, null, succeeded, watch.Elapsed.TotalMilliseconds, error);
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(IChatClient)
            ? this
            : _inner.GetService(serviceType, serviceKey);

    /// <inheritdoc />
    public void Dispose() => _inner.Dispose();
}
