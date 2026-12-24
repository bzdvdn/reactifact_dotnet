using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Reactifact.AI;

/// <summary>
/// Decorating <see cref="ILLMProvider"/> that records every completion and
/// stream call into the active <see cref="RunTrace"/> and emits a
/// <c>reactifact.llm</c> activity.
/// </summary>
public sealed class TracingLLMProvider(ILLMProvider inner) : ILLMProvider
{
    private readonly ILLMProvider _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    /// <summary>The wrapped provider.</summary>
    public ILLMProvider Inner => _inner;

    /// <inheritdoc />
    public async ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.llm");
        var startedAt = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var messages = request.Messages.Select(message => new LlmMessageTrace(
            message.Role.ToString().ToLowerInvariant(),
            message.Content,
            message.Name,
            message.ToolCallId)).ToArray();
        var tools = request.Tools.Select(tool => tool.Name).ToArray();
        try
        {
            var response = await _inner.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            var model = response.Model ?? request.Model;
            var providerName = _inner.GetType().Name;
            activity?.SetTag("reactifact.llm.model", model);
            activity?.SetTag("reactifact.llm.succeeded", true);
            ReactifactTelemetry.RecordLlmCall(
                model,
                response.Usage?.PromptTokens,
                response.Usage?.CompletionTokens,
                true,
                watch.Elapsed.TotalMilliseconds,
                provider: providerName,
                response: response.Message.Content,
                messages: messages,
                availableTools: tools,
                toolCalls: response.ToolCalls.Select(call => new LlmToolCallTrace(
                    call.Id, call.Name, call.ArgumentsJson)).ToArray(),
                reasoning: response.Reasoning,
                startedAt: startedAt);
            ReactifactTelemetry.RecordLlmCompleted(
                providerName, model, succeeded: true, watch.Elapsed.TotalMilliseconds,
                response.Usage?.PromptTokens ?? 0, response.Usage?.CompletionTokens ?? 0);
            return response;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.llm.model", request.Model);
            activity?.SetTag("reactifact.llm.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordLlmCall(
                request.Model, null, null, false, watch.Elapsed.TotalMilliseconds, ex.Message,
                messages: messages, availableTools: tools, startedAt: startedAt);
            ReactifactTelemetry.RecordLlmCompleted(
                _inner.GetType().Name, request.Model, succeeded: false, watch.Elapsed.TotalMilliseconds, 0, 0);
            throw;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.llm");
        var watch = Stopwatch.StartNew();
        var succeeded = false;
        string? error = null;
        LLMUsage? usage = null;
        try
        {
            await using var enumerator = _inner
                .StreamAsync(request, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                LLMStreamEvent current;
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
                usage = current.Usage ?? usage;
                yield return current;
            }
        }
        finally
        {
            activity?.SetTag("reactifact.llm.model", request.Model);
            activity?.SetTag("reactifact.llm.succeeded", succeeded);
            ReactifactTelemetry.RecordLlmCall(
                request.Model,
                usage?.PromptTokens,
                usage?.CompletionTokens,
                succeeded,
                watch.Elapsed.TotalMilliseconds,
                error);
            ReactifactTelemetry.RecordLlmCompleted(
                _inner.GetType().Name, request.Model, succeeded, watch.Elapsed.TotalMilliseconds,
                usage?.PromptTokens ?? 0, usage?.CompletionTokens ?? 0);
        }
    }
}
