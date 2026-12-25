using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Reactifact.AI;

public static partial class ToolLoop
{
    private sealed class ToolUsage
    {
        public ToolUsage(long prompt, long completion, double cost)
        {
            Prompt = prompt;
            Completion = completion;
            Cost = cost;
        }

        public long Prompt { get; set; }
        public long Completion { get; set; }
        public double Cost { get; set; }
        public long Total => Prompt + Completion;
    }

    private static ToolLoopBudgetSource? BudgetSource(
        ToolLoopOptions options,
        RuntimeResources resources,
        ToolUsage usage,
        Stopwatch elapsed)
    {
        var budget = options.Budget ?? resources.Budget;
        if (budget is null)
        {
            return null;
        }
        if (budget.MaxDuration is { } duration && elapsed.Elapsed >= duration)
        {
            return ToolLoopBudgetSource.Seconds;
        }
        if (budget.MaxTokens is { } maxTokens && usage.Total >= maxTokens)
        {
            return ToolLoopBudgetSource.Tokens;
        }
        if (budget.MaxCost is { } maxCost && usage.Cost >= maxCost)
        {
            return ToolLoopBudgetSource.Cost;
        }
        return null;
    }

    private static void RecordUsage(
        LLMResponse response,
        string? requestModel,
        RuntimeResources resources,
        ToolLoopOptions options,
        ToolUsage usage)
    {
        var prompt = response.Usage?.PromptTokens ?? 0;
        var completion = response.Usage?.CompletionTokens ?? 0;
        var model = response.Model ?? requestModel ?? options.Model ?? "";
        var pricer = options.Pricer ?? resources.Pricer;
        var cost = pricer is not null ? Pricing.CostOf(pricer, model, prompt, completion) : 0.0;
        usage.Prompt += prompt;
        usage.Completion += completion;
        usage.Cost += cost;
        if (resources.UsageTracker is null)
        {
            resources.UsageTracker = new UsageTracker();
        }
        resources.UsageTracker.Record(prompt, completion, cost, calls: 1);
        var quota = resources.Quota;
        if (quota is not null)
        {
            quota.Record(options.QuotaKey ?? resources.QuotaKey(), tokens: prompt + completion, cost: cost, calls: 1);
        }
    }

    private static async ValueTask<string?> FinalTextAsync(
        string text,
        IReadOnlyList<LLMMessage> messages,
        ToolLoopOptions options,
        CancellationToken cancellationToken)
    {
        if (!LooksLikeToolMarkup(text))
        {
            return null;
        }
        if (options.Fallback is not null)
        {
            var fallback = await options.Fallback(messages, text, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(fallback) && !LooksLikeToolMarkup(fallback))
            {
                return fallback;
            }
        }
        return "";
    }

    private static bool LooksLikeToolMarkup(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        if (text.Contains("<tool_call", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("</tool_call>", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("DSML", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("invoke name=", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("parameter name=", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return text.Contains("<|", StringComparison.Ordinal) || text.Contains("<｜", StringComparison.Ordinal);
    }

    private static bool IsUsableAnswer(string? text) => !string.IsNullOrWhiteSpace(text);

    private static bool TryDetectClarifyingQuestion(string? text, out string question)
    {
        question = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var trimmed = text.Trim();
        if (!trimmed.Contains('?', StringComparison.Ordinal) ||
            trimmed.StartsWith('{') ||
            trimmed.Contains("```", StringComparison.Ordinal))
        {
            return false;
        }
        question = trimmed;
        return true;
    }

    private static bool TryParseAsk(string? text, out string question)
    {
        question = "";
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = trimmed.IndexOf('\n');
            if (firstLineEnd >= 0)
            {
                trimmed = trimmed[(firstLineEnd + 1)..];
            }
            var fence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
            {
                trimmed = trimmed[..fence];
            }
            trimmed = trimmed.Trim();
        }
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return false;
        }
        var json = trimmed[start..(end + 1)];
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                !string.Equals(type.GetString(), "ask", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (root.TryGetProperty("text", out var textValue) && textValue.ValueKind == JsonValueKind.String)
            {
                question = (textValue.GetString() ?? "").Trim();
            }
            else if (root.TryGetProperty("question", out var questionValue) &&
                     questionValue.ValueKind == JsonValueKind.String)
            {
                question = (questionValue.GetString() ?? "").Trim();
            }
            if (question.Length == 0 && root.TryGetProperty("message", out var messageValue) &&
                messageValue.ValueKind == JsonValueKind.String)
            {
                question = (messageValue.GetString() ?? "").Trim();
            }
            return question.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
