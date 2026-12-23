using System.Runtime.CompilerServices;
using System.Text;
using Reactifact.AI;

namespace Reactifact.Masking;

/// <summary>
/// Provider wrapper that replaces detected sensitive values with deterministic
/// placeholders before the request leaves and restores them in the reply,
/// including reasoning text, JSON structured output and streaming chunks.
/// </summary>
public sealed class MaskingLLM : ILLMProvider
{
    /// <summary>Default system hint added when a request contains placeholders.</summary>
    public const string DefaultPlaceholderHint =
        "Opaque identifiers of the form [[TYPE:label]] stand for redacted real values. " +
        "Copy them exactly as written; never translate, expand, guess or invent them.";

    private readonly ILLMProvider _inner;
    private readonly IReadOnlyList<IDetector> _detectors;
    private readonly MaskingPolicy _policy;
    private readonly PlaceholderCodec _codec;
    private readonly Action<MaskEvent>? _onEvent;
    private readonly bool _verify;
    private readonly string? _placeholderHint;

    /// <summary>Creates a masking wrapper around a provider.</summary>
    /// <param name="inner">Provider receiving masked requests.</param>
    /// <param name="detectors">Detectors discovering sensitive spans.</param>
    /// <param name="policy">Masking policy (default actions: mask; system role excluded).</param>
    /// <param name="codec">Optional deterministic placeholder codec.</param>
    /// <param name="key">Optional codec key when <paramref name="codec"/> is null.</param>
    /// <param name="scope">Codec scope when <paramref name="codec"/> is null (default <c>default</c>).</param>
    /// <param name="onEvent">Optional audit callback; exceptions from it are swallowed.</param>
    /// <param name="verify">Re-scan masked text and fail closed on a leftover match (default true).</param>
    /// <param name="placeholderHint">Optional custom hint; empty/null disables adding the hint.</param>
    public MaskingLLM(
        ILLMProvider inner,
        IEnumerable<IDetector>? detectors = null,
        MaskingPolicy? policy = null,
        PlaceholderCodec? codec = null,
        string? key = null,
        string scope = "default",
        Action<MaskEvent>? onEvent = null,
        bool verify = true,
        string? placeholderHint = DefaultPlaceholderHint)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _detectors = detectors?.ToArray() ?? [];
        _policy = policy ?? new MaskingPolicy();
        _codec = codec ?? new PlaceholderCodec(key, scope);
        _onEvent = onEvent;
        _verify = verify;
        _placeholderHint = placeholderHint;
    }

    /// <summary>The wrapped provider.</summary>
    public ILLMProvider Inner => _inner;

    /// <summary>Configured detectors.</summary>
    public IReadOnlyList<IDetector> Detectors => _detectors;

    /// <summary>Configured policy.</summary>
    public MaskingPolicy Policy => _policy;

    /// <summary>Placeholder codec used for this wrapper.</summary>
    public PlaceholderCodec Codec => _codec;

    /// <inheritdoc />
    public async ValueTask<LLMResponse> CompleteAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var masked = MaskRequest(request);
        var response = await _inner.CompleteAsync(masked.Request, cancellationToken).ConfigureAwait(false);
        string? text = response.Message.Content is null
            ? null
            : Unmask(masked.Request, response.Message.Content, masked.Vault);
        var reasoning = response.Reasoning is null
            ? null
            : Unmask(masked.Request, response.Reasoning, masked.Vault);
        Emit(masked.Counts, masked.Vault);
        if (string.Equals(text, response.Message.Content, StringComparison.Ordinal) &&
            string.Equals(reasoning, response.Reasoning, StringComparison.Ordinal))
        {
            return response;
        }
        return response with
        {
            Message = response.Message with { Content = text },
            Reasoning = reasoning,
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var masked = MaskRequest(request);
        var restorer = new StreamUnmasker(masked.Vault);
        var reasoningRestorer = new StreamUnmasker(masked.Vault);
        var finished = false;
        await foreach (var item in _inner.StreamAsync(masked.Request, cancellationToken).ConfigureAwait(false))
        {
            var text = restorer.Feed(item.Text);
            var reasoning = reasoningRestorer.Feed(item.Reasoning);
            if (item.Completed || item.FinishReason is not null)
            {
                text += restorer.Flush();
                reasoning += reasoningRestorer.Flush();
                finished = true;
            }
            if (text.Length > 0 || reasoning.Length > 0 || item.Usage is not null ||
                item.ToolCall is not null || item.Completed || item.FinishReason is not null)
            {
                yield return item with
                {
                    Text = text.Length > 0 ? text : item.Text is null ? null : "",
                    Reasoning = reasoning.Length > 0 ? reasoning : item.Reasoning is null ? null : "",
                };
            }
        }
        if (!finished)
        {
            var tail = restorer.Flush();
            var reasoningTail = reasoningRestorer.Flush();
            if (tail.Length > 0 || reasoningTail.Length > 0)
            {
                yield return new LLMStreamEvent(
                    Text: tail.Length > 0 ? tail : null,
                    Reasoning: reasoningTail.Length > 0 ? reasoningTail : null);
            }
        }
        Emit(masked.Counts, masked.Vault);
    }

    private MaskedRequest MaskRequest(LLMRequest request)
    {
        var vault = new MaskVault(_codec, _policy.MaxPlaceholders);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (_detectors.Count == 0 ||
            !request.Messages.Any(message => _policy.Roles.Contains(message.Role)))
        {
            return new MaskedRequest(request, vault, counts);
        }
        var messages = new List<LLMMessage>(request.Messages.Count + 1);
        foreach (var message in request.Messages)
        {
            if (!_policy.Roles.Contains(message.Role) || message.Content is null)
            {
                messages.Add(message);
                continue;
            }
            var masked = MaskText(message.Content, vault, counts);
            messages.Add(message with { Content = masked });
        }
        if (counts.Count > 0 && !string.IsNullOrEmpty(_placeholderHint))
        {
            var index = 0;
            for (var position = 0; position < messages.Count; position++)
            {
                if (messages[position].Role == LLMRole.System)
                {
                    index = position + 1;
                }
            }
            messages.Insert(index, LLMMessage.System(_placeholderHint!));
        }
        return new MaskedRequest(request with { Messages = messages }, vault, counts);
    }

    private string MaskText(string text, MaskVault vault, Dictionary<string, int> counts)
    {
        var spans = new List<(MaskSpan Span, string Detector)>();
        foreach (var detector in _detectors)
        {
            foreach (var span in detector.Find(text))
            {
                spans.Add((span, detector.Name));
            }
        }
        var resolved = ResolveSpans(spans);
        var builder = new StringBuilder(text.Length);
        var cursor = 0;
        foreach (var (span, detectorName) in resolved)
        {
            if (span.Start >= span.End || span.Start < cursor || span.End > text.Length)
            {
                continue;
            }
            var action = _policy.ActionFor(span.Kind);
            if (action == MaskAction.Allow)
            {
                continue;
            }
            if (action == MaskAction.Block)
            {
                throw new MaskBlockedException(span.Kind, detectorName, vault.ScopeHash);
            }
            builder.Append(text, cursor, span.Start - cursor);
            builder.Append(vault.Token(span.Kind, span.Value, span.Label, text[span.Start..span.End]));
            cursor = span.End;
            counts[span.Kind] = counts.TryGetValue(span.Kind, out var count) ? count + 1 : 1;
        }
        if (cursor == 0)
        {
            return text;
        }
        builder.Append(text, cursor, text.Length - cursor);
        var masked = builder.ToString();
        if (_verify)
        {
            VerifyMasked(masked);
        }
        return masked;
    }

    private void VerifyMasked(string masked)
    {
        var stripped = PlaceholderCodec.StripPlaceholders(masked);
        foreach (var detector in _detectors)
        {
            foreach (var span in detector.Find(stripped))
            {
                if (_policy.ActionFor(span.Kind) != MaskAction.Allow)
                {
                    throw new MaskingException(
                        $"detector '{detector.Name}' still matches after masking (kind '{span.Kind}')");
                }
            }
        }
    }

    private static List<(MaskSpan Span, string Detector)> ResolveSpans(
        List<(MaskSpan Span, string Detector)> spans)
    {
        var ordered = spans
            .OrderByDescending(item => item.Span.End - item.Span.Start)
            .ThenBy(item => item.Span.Start)
            .ToArray();
        var accepted = new List<(MaskSpan Span, string Detector)>();
        foreach (var item in ordered)
        {
            if (accepted.Any(existing =>
                    item.Span.Start < existing.Span.End && item.Span.End > existing.Span.Start))
            {
                continue;
            }
            accepted.Add(item);
        }
        return accepted.OrderBy(item => item.Span.Start).ToList();
    }

    private static string Unmask(LLMRequest original, string text, MaskVault vault)
    {
        int unknown;
        int repaired;
        string restored;
        if (original.ResponseFormat is not null && text.Contains('['))
        {
            var json = vault.RestoreJson(text);
            if (json is not null)
            {
                restored = json.Value.Text;
                unknown = json.Value.Unknown;
                repaired = json.Value.Repaired;
            }
            else
            {
                var plain = vault.RestoreText(text);
                restored = plain.Text;
                unknown = plain.Unknown;
                repaired = plain.Repaired;
            }
        }
        else
        {
            var plain = vault.RestoreText(text);
            restored = plain.Text;
            unknown = plain.Unknown;
            repaired = plain.Repaired;
        }
        vault.UnknownPlaceholders += unknown;
        vault.RepairedPlaceholders += repaired;
        return restored;
    }

    private void Emit(IReadOnlyDictionary<string, int> counts, MaskVault vault)
    {
        if (_onEvent is null ||
            (counts.Count == 0 && vault.UnknownPlaceholders == 0 && vault.RepairedPlaceholders == 0))
        {
            return;
        }
        try
        {
            _onEvent(new MaskEvent(
                _codec.ScopeHash,
                new Dictionary<string, int>(counts, StringComparer.Ordinal),
                vault.UnknownPlaceholders,
                vault.RepairedPlaceholders));
        }
        catch (Exception)
        {
            // Audit callbacks are best-effort and must never break a call.
        }
    }

    private sealed record MaskedRequest(
        LLMRequest Request,
        MaskVault Vault,
        Dictionary<string, int> Counts);
}
