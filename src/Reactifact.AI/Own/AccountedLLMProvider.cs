using System.Runtime.CompilerServices;

namespace Reactifact.AI;

/// <summary>
/// Transparent provider decorator that accounts token usage, computed cost and
/// call counts into an optional <see cref="RuntimeResources.UsageTracker"/>,
/// <see cref="RuntimeResources.Quota"/> and its own <see cref="Usage"/> totals.
/// Use it for direct provider calls outside <see cref="ToolLoop"/>, which
/// already accounts its own calls.
/// </summary>
public sealed class AccountedLLMProvider : ILLMProvider
{
    private readonly ILLMProvider _inner;
    private readonly RuntimeResources? _resources;
    private readonly Pricer? _pricer;
    private readonly QuotaTracker? _quota;
    private readonly string? _quotaKey;

    /// <summary>Wraps a provider with usage accounting.</summary>
    /// <param name="inner">Provider being wrapped.</param>
    /// <param name="resources">Optional runtime resources supplying pricer, usage tracker and quota.</param>
    /// <param name="pricer">Optional explicit pricer overriding <see cref="RuntimeResources.Pricer"/>.</param>
    /// <param name="quota">Optional explicit quota tracker overriding <see cref="RuntimeResources.Quota"/>.</param>
    /// <param name="quotaKey">Optional quota key overriding <see cref="RuntimeResources.QuotaKey"/>.</param>
    public AccountedLLMProvider(
        ILLMProvider inner,
        RuntimeResources? resources = null,
        Pricer? pricer = null,
        QuotaTracker? quota = null,
        string? quotaKey = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _resources = resources;
        _pricer = pricer;
        _quota = quota;
        _quotaKey = quotaKey;
    }

    /// <summary>The wrapped provider.</summary>
    public ILLMProvider Inner => _inner;

    /// <summary>Usage accumulated by this wrapper across all calls.</summary>
    public UsageTracker Usage { get; } = new();

    /// <inheritdoc />
    public async ValueTask<LLMResponse> CompleteAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var response = await _inner.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        Account(response.Usage, response.Model ?? request.Model ?? "", calls: 1);
        return response;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        LLMUsage? usage = null;
        var model = request.Model ?? "";
        await foreach (var item in _inner.StreamAsync(request, cancellationToken).ConfigureAwait(false))
        {
            if (item.Usage is not null)
            {
                usage = item.Usage;
            }
            if (!string.IsNullOrEmpty(item.Model))
            {
                model = item.Model;
            }
            yield return item;
        }
        Account(usage, model, calls: 1);
    }

    private void Account(LLMUsage? usage, string model, int calls)
    {
        var prompt = usage?.PromptTokens ?? 0;
        var completion = usage?.CompletionTokens ?? 0;
        var pricer = _pricer ?? _resources?.Pricer;
        var cost = pricer is not null ? Pricing.CostOf(pricer, model, prompt, completion) : 0.0;
        Usage.Record(prompt, completion, cost, calls);
        _resources?.UsageTracker?.Record(prompt, completion, cost, calls);
        var quota = _quota ?? _resources?.Quota;
        if (quota is not null)
        {
            quota.Record(_quotaKey ?? _resources?.QuotaKey() ?? "default",
                tokens: prompt + completion, cost: cost, calls: calls);
        }
    }
}
