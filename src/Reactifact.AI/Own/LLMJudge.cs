using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reactifact.AI;

/// <summary>
/// LLM-as-judge evaluators: turns a provider into an async <see cref="OnlineEvalMetric"/>
/// that asks for strict JSON (<c>{"score": …, "comment": "…"}</c>) with a tolerant
/// parser for booleans, numbers, partial JSON and fallback prose.
/// </summary>
public static partial class LLMJudge
{
    /// <summary>Default system instruction for judge calls.</summary>
    public const string JudgeSystem =
        "You are a strict, fair evaluator. Grade the OUTPUT against the rubric and reply with JSON only, no prose outside the JSON object.";

    /// <summary>Rubric for reference-based correctness grading.</summary>
    public const string CorrectnessInstructions =
        "The REFERENCE OUTPUTS are the ground truth for the INPUTS. Score 1 if the OUTPUT is semantically equivalent to the reference (same facts/decision, wording may differ), 0 otherwise. Partial credit is not used.";

    /// <summary>Rubric for reference-free relevance grading.</summary>
    public const string RelevanceInstructions =
        "Score 1 if the OUTPUT directly and completely addresses the INPUTS, 0 if it is off-topic, evasive or ignores the request.";

    /// <summary>Rubric for grounding/faithfulness grading.</summary>
    public const string FaithfulnessInstructions =
        "Score 1 if every factual statement in the OUTPUT is supported by the provided CONTEXT, 0 if it contains claims the context does not support (hallucination).";

    /// <summary>
    /// Parses a judge reply into a normalized score and comment. Accepts JSON
    /// objects with <c>score</c>/<c>value</c> and <c>comment</c>/<c>reason</c>,
    /// booleans, numbers, numeric choices snapping and true/yes text fallback.
    /// </summary>
    public static JudgeResult Parse(
        string text,
        bool continuous = false,
        IReadOnlyList<double>? choices = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (choices is { Count: 0 })
        {
            throw new ArgumentException("choices must not be empty", nameof(choices));
        }
        var dataComment = "";
        object? raw = null;
        var match = JsonObjectRegex().Match(text);
        if (match.Success)
        {
            try
            {
                using var document = JsonDocument.Parse(match.Value);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = document.RootElement;
                    if (root.TryGetProperty("score", out var scoreElement) ||
                        root.TryGetProperty("value", out scoreElement))
                    {
                        raw = scoreElement.ValueKind switch
                        {
                            JsonValueKind.True => true,
                            JsonValueKind.False => false,
                            JsonValueKind.Number when scoreElement.TryGetDouble(out var number) => number,
                            JsonValueKind.String => scoreElement.GetString(),
                            _ => null,
                        };
                    }
                    if ((root.TryGetProperty("comment", out var commentElement) ||
                         root.TryGetProperty("reason", out commentElement)) &&
                        commentElement.ValueKind == JsonValueKind.String)
                    {
                        dataComment = commentElement.GetString() ?? "";
                    }
                }
            }
            catch (JsonException)
            {
                // Fall back to scanning the text.
            }
        }
        var score = CoerceScore(raw, text, continuous, choices);
        return new JudgeResult(score, dataComment);
    }

    /// <summary>
    /// Calls the provider with the rubric and returns the parsed judge result.
    /// </summary>
    public static async ValueTask<JudgeResult> ScoreAsync(
        ILLMProvider llm,
        string instructions,
        OnlineEvalInput input,
        string key = "score",
        string? model = null,
        bool continuous = false,
        IReadOnlyList<double>? choices = null,
        bool includeReference = false,
        double temperature = 0.0,
        int? maxTokens = null,
        JudgeParser? parse = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(llm);
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        ArgumentNullException.ThrowIfNull(input);
        var request = new LLMRequest
        {
            Messages =
            [
                LLMMessage.System(JudgeSystem),
                LLMMessage.User(BuildPrompt(instructions, input, includeReference, continuous, choices)),
            ],
            Model = model,
            Temperature = temperature,
            MaxOutputTokens = maxTokens,
        };
        var response = await llm.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        var text = response.Message.Content ?? "";
        return parse is not null
            ? parse(text)
            : Parse(text, continuous, choices);
    }

    /// <summary>Builds an async online-eval metric that grades runs with <paramref name="llm"/>.</summary>
    public static OnlineEvalMetric Metric(
        ILLMProvider llm,
        string instructions,
        string key = "score",
        string? model = null,
        bool continuous = false,
        IReadOnlyList<double>? choices = null,
        bool includeReference = false,
        double temperature = 0.0,
        int? maxTokens = null,
        JudgeParser? parse = null)
    {
        ArgumentNullException.ThrowIfNull(llm);
        return new OnlineEvalMetric(key, async (input, cancellationToken) =>
        {
            var result = await ScoreAsync(llm, instructions, input, key, model, continuous, choices,
                includeReference, temperature, maxTokens, parse, cancellationToken).ConfigureAwait(false);
            return Math.Round(Math.Clamp(result.Score, 0.0, 1.0), 4);
        });
    }

    /// <summary>Reference-based correctness judge: is the output equivalent to the reference?</summary>
    public static OnlineEvalMetric Correctness(
        ILLMProvider llm,
        string key = "correctness",
        bool continuous = false,
        IReadOnlyList<double>? choices = null,
        string? model = null,
        double temperature = 0.0,
        int? maxTokens = null,
        JudgeParser? parse = null) =>
        Metric(llm, CorrectnessInstructions, key, model, continuous, choices, includeReference: true,
            temperature, maxTokens, parse);

    /// <summary>Reference-free relevance judge: does the output address the inputs?</summary>
    public static OnlineEvalMetric Relevance(
        ILLMProvider llm,
        string key = "relevance",
        bool continuous = false,
        IReadOnlyList<double>? choices = null,
        string? model = null,
        double temperature = 0.0,
        int? maxTokens = null,
        JudgeParser? parse = null) =>
        Metric(llm, RelevanceInstructions, key, model, continuous, choices, includeReference: false,
            temperature, maxTokens, parse);

    /// <summary>Reference-free faithfulness judge: is the output grounded in provided context?</summary>
    public static OnlineEvalMetric Faithfulness(
        ILLMProvider llm,
        string key = "faithfulness",
        bool continuous = false,
        IReadOnlyList<double>? choices = null,
        string? model = null,
        double temperature = 0.0,
        int? maxTokens = null,
        JudgeParser? parse = null) =>
        Metric(llm, FaithfulnessInstructions, key, model, continuous, choices, includeReference: false,
            temperature, maxTokens, parse);

    private static string BuildPrompt(
        string instructions,
        OnlineEvalInput input,
        bool includeReference,
        bool continuous,
        IReadOnlyList<double>? choices)
    {
        var builder = new StringBuilder();
        builder.Append("Rubric:\n").Append(instructions).Append("\n\n");
        if (input.Inputs.Count > 0)
        {
            builder.Append("INPUTS:\n").Append(Render(input.Inputs)).Append("\n\n");
        }
        builder.Append("OUTPUTS:\n").Append(Render(input.Outputs)).Append("\n\n");
        if (includeReference && input.ReferenceOutputs.Count > 0)
        {
            builder.Append("REFERENCE OUTPUTS:\n").Append(Render(input.ReferenceOutputs)).Append("\n\n");
        }
        builder.Append(choices is not null
            ? $"Reply as JSON: {{\"score\": <one of [{string.Join(", ", choices.Select(choice => choice.ToString("R", CultureInfo.InvariantCulture)))}]>, \"comment\": \"<one sentence>\"}}"
            : continuous
                ? "Reply as JSON: {\"score\": <float 0..1>, \"comment\": \"<one sentence>\"}"
                : "Reply as JSON: {\"score\": <true|false>, \"comment\": \"<one sentence>\"}");
        return builder.ToString();
    }

    private static string Render(IReadOnlyDictionary<string, object?> values)
    {
        if (values.Count == 1 && values.TryGetValue("answer", out var answer) && answer is string text)
        {
            return text;
        }
        return JsonSerializer.Serialize(values, JsonDefaults.Options);
    }

    private static double CoerceScore(
        object? raw,
        string text,
        bool continuous,
        IReadOnlyList<double>? choices)
    {
        double value;
        switch (raw)
        {
            case bool flag:
                value = flag ? 1.0 : 0.0;
                break;
            case double number:
                value = number;
                break;
            case int integer:
                value = integer;
                break;
            case long longValue:
                value = longValue;
                break;
            case string stringValue when double.TryParse(stringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                break;
            default:
                var match = NumberRegex().Match(text);
                if (match.Success)
                {
                    value = double.Parse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                }
                else
                {
                    var lowered = text.ToLowerInvariant();
                    value = lowered.Contains("true", StringComparison.Ordinal) ||
                            lowered.Contains("yes", StringComparison.Ordinal)
                        ? 1.0
                        : 0.0;
                }
                break;
        }
        if (choices is { Count: > 0 })
        {
            return choices.OrderBy(choice => Math.Abs(choice - value)).First();
        }
        if (!continuous)
        {
            return value >= 0.5 ? 1.0 : 0.0;
        }
        return Math.Max(0.0, Math.Min(1.0, value));
    }

    [GeneratedRegex(@"\{.*\}", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex JsonObjectRegex();

    [GeneratedRegex(@"-?\d+(?:\.\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();
}
