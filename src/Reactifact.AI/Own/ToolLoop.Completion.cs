using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Reactifact.AI;

public static partial class ToolLoop
{
    private static async Task<LLMResponse> CompleteAsync(
        ILLMProvider provider,
        LLMRequest request,
        bool stream,
        int round,
        Action<ToolLoopEvent> emit,
        CancellationToken cancellationToken)
    {
        if (!stream)
        {
            return await CompleteNonStreamingAsync(provider, request, cancellationToken).ConfigureAwait(false);
        }
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.llm");
        var startedAt = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var traceMessages = request.Messages.Select(message => new LlmMessageTrace(
            message.Role.ToString().ToLowerInvariant(),
            message.Content,
            message.Name,
            message.ToolCallId)).ToArray();
        var traceTools = request.Tools.Select(tool => tool.Name).ToArray();
        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        var calls = new List<LLMToolCall>();
        LLMUsage? usage = null;
        try
        {
            await foreach (var item in provider.StreamAsync(request, cancellationToken).ConfigureAwait(false))
            {
                if (!string.IsNullOrEmpty(item.Text))
                {
                    text.Append(item.Text);
                    emit(new TextDeltaEvent(round, item.Text));
                }
                if (!string.IsNullOrEmpty(item.Reasoning))
                {
                    reasoning.Append(item.Reasoning);
                    emit(new ReasoningDeltaEvent(round, item.Reasoning));
                }
                if (item.ToolCall is not null)
                {
                    calls.Add(item.ToolCall);
                    emit(new ToolCallDeltaEvent(round, calls.Count - 1, item.ToolCall.Id, item.ToolCall,
                        item.ToolCall.ArgumentsJson));
                }
                if (item.Usage is not null)
                {
                    usage = item.Usage;
                }
            }
            var response = new LLMResponse
            {
                Message = LLMMessage.Assistant(
                    text.Length > 0 ? text.ToString() : null,
                    calls.Count > 0 ? calls : null),
                Model = request.Model,
                Usage = usage,
                FinishReason = calls.Count > 0 ? "tool_calls" : "stop",
                Reasoning = reasoning.Length > 0 ? reasoning.ToString() : null,
            };
            activity?.SetTag("reactifact.llm.model", response.Model);
            activity?.SetTag("reactifact.llm.succeeded", true);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    response.Model,
                    response.Usage?.PromptTokens,
                    response.Usage?.CompletionTokens,
                    true,
                    watch.Elapsed.TotalMilliseconds,
                    provider: provider.GetType().Name,
                    response: response.Message.Content,
                    messages: traceMessages,
                    availableTools: traceTools,
                    toolCalls: calls.Select(call => new LlmToolCallTrace(
                        call.Id, call.Name, call.ArgumentsJson)).ToArray(),
                    reasoning: response.Reasoning,
                    startedAt: startedAt);
            }
            return response;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.llm.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    request.Model, null, null, false, watch.Elapsed.TotalMilliseconds, ex.Message,
                    messages: traceMessages, availableTools: traceTools, startedAt: startedAt);
            }
            throw;
        }
    }

    private static async Task<LLMResponse> CompleteNonStreamingAsync(
        ILLMProvider provider,
        LLMRequest request,
        CancellationToken cancellationToken)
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
            var response = await provider.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            var model = response.Model ?? request.Model;
            activity?.SetTag("reactifact.llm.model", model);
            activity?.SetTag("reactifact.llm.succeeded", true);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    model,
                    response.Usage?.PromptTokens,
                    response.Usage?.CompletionTokens,
                    true,
                    watch.Elapsed.TotalMilliseconds,
                    provider: provider.GetType().Name,
                    response: response.Message.Content,
                    messages: messages,
                    availableTools: tools,
                    toolCalls: response.ToolCalls.Select(call => new LlmToolCallTrace(
                        call.Id, call.Name, call.ArgumentsJson)).ToArray(),
                    reasoning: response.Reasoning,
                    startedAt: startedAt);
            }
            return response;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.llm.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            if (provider is not TracingLLMProvider)
            {
                ReactifactTelemetry.RecordLlmCall(
                    request.Model, null, null, false, watch.Elapsed.TotalMilliseconds, ex.Message,
                    messages: messages, availableTools: tools, startedAt: startedAt);
            }
            throw;
        }
    }

    private static async Task<ToolLoopResult> FinishAsync(
        ILLMProvider provider,
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        int iterations,
        int executed,
        string lastAssistantText,
        string stopReason,
        ToolLoopBudgetSource? budgetSource,
        ToolLoopOptions options,
        RuntimeResources resources,
        ToolUsage usage,
        Action<ToolLoopEvent> emit,
        CancellationToken cancellationToken,
        int asks = 0)
    {
        if (stopReason == "budget" && options.FinalAnswerOnBudget != ToolLoopFinalAnswerMode.Always)
        {
            var text = options.FinalAnswerOnBudget == ToolLoopFinalAnswerMode.LastText
                ? lastAssistantText
                : "";
            var error = options.FinalAnswerOnBudget == ToolLoopFinalAnswerMode.LastText &&
                        !string.IsNullOrWhiteSpace(text)
                ? null
                : "budget exhausted before final answer";
            var status = budgetSource == ToolLoopBudgetSource.ToolCalls
                ? ToolLoopStatus.MaxToolCallsExceeded
                : ToolLoopStatus.BudgetExceeded;
            emit(new FinalAnswerEvent(text, status, "budget", budgetSource, Budget: true));
            return new ToolLoopResult
            {
                Status = status,
                State = BuildState(messages, observations, null, [], iterations, executed, asks, usage: usage),
                Observations = observations.ToArray(),
                StopReason = "budget",
                BudgetSource = budgetSource,
                LastAssistantText = lastAssistantText,
                Error = error,
            };
        }
        var request = new LLMRequest
        {
            Messages = messages.ToArray(),
            Tools = [],
            Model = options.Model,
            SystemPrompt = options.SystemPrompt,
            Temperature = options.Temperature,
            MaxOutputTokens = options.MaxOutputTokens,
            ResponseFormat = options.ResponseFormat,
        };
        var response = await CompleteAsync(provider, request, options.Stream, iterations + 1, emit, cancellationToken)
            .ConfigureAwait(false);
        RecordUsage(response, request.Model, resources, options, usage);
        messages.Add(response.Message);
        var rawText = response.Message.Content ?? "";
        if (options.AllowClarify && TryParseAsk(rawText, out var finishQuestion) &&
            asks < Math.Max(0, options.MaxAsks))
        {
            asks++;
            emit(new ClarificationRequestedEvent(iterations + 1, finishQuestion));
            return new ToolLoopResult
            {
                Status = ToolLoopStatus.WaitingForClarification,
                State = BuildState(messages, observations, null, [], iterations, executed, asks, finishQuestion, usage),
                Observations = observations.ToArray(),
                StopReason = "waiting_for_clarification",
                LastAssistantText = lastAssistantText,
            };
        }
        var fallbackText = await FinalTextAsync(rawText, messages, options, cancellationToken).ConfigureAwait(false);
        var finalText = fallbackText ?? rawText;
        if (IsUsableAnswer(finalText) && !LooksLikeToolMarkup(finalText))
        {
            lastAssistantText = finalText;
        }
        var usedFallback = fallbackText is not null && !string.Equals(finalText, rawText, StringComparison.Ordinal);
        if (usedFallback)
        {
            stopReason = "fallback";
        }
        var stopStatus = stopReason != "budget"
            ? ToolLoopStatus.MaxIterationsExceeded
            : budgetSource == ToolLoopBudgetSource.ToolCalls
                ? ToolLoopStatus.MaxToolCallsExceeded
                : ToolLoopStatus.BudgetExceeded;
        emit(new FinalAnswerEvent(finalText, stopStatus, stopReason, budgetSource,
            Fallback: usedFallback, Budget: stopReason == "budget"));
        return new ToolLoopResult
        {
            Status = stopStatus,
            State = BuildState(messages, observations, null, [], iterations, executed, asks, usage: usage),
            Observations = observations.ToArray(),
            FinalAnswer = finalText,
            StopReason = stopReason,
            BudgetSource = budgetSource,
            LastAssistantText = lastAssistantText,
        };
    }

    private static ToolLoopState BuildState(
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        LLMToolCall? pending,
        IReadOnlyList<LLMToolCall> remaining,
        int iterations,
        int executed,
        int asks = 0,
        string? pendingQuestion = null,
        ToolUsage? usage = null) => new()
        {
            Messages = messages.ToArray(),
            Observations = observations.ToArray(),
            PendingCall = pending,
            PendingRemaining = remaining,
            Iterations = iterations,
            ToolCallsExecuted = executed,
            Asks = asks,
            PendingQuestionText = pendingQuestion,
            PromptTokens = usage?.Prompt ?? 0,
            CompletionTokens = usage?.Completion ?? 0,
            Cost = usage?.Cost ?? 0.0,
        };

    private static ToolLoopResult Waiting(
        List<LLMMessage> messages,
        List<ToolObservation> observations,
        LLMToolCall pending,
        IReadOnlyList<LLMToolCall> remaining,
        int iterations,
        int executed,
        string lastAssistantText,
        int asks = 0,
        ToolUsage? usage = null) => new()
        {
            Status = ToolLoopStatus.WaitingForApproval,
            State = BuildState(messages, observations, pending, remaining, iterations, executed, asks, usage: usage),
            Observations = observations.ToArray(),
            StopReason = "waiting_for_approval",
            LastAssistantText = lastAssistantText,
        };

}
