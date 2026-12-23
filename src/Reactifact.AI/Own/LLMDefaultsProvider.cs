using System.Runtime.CompilerServices;

namespace Reactifact.AI;

internal sealed class LLMDefaultsProvider(ILLMProvider inner, double? temperature, int? maxOutputTokens) : ILLMProvider
{
    public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default) =>
        inner.CompleteAsync(Apply(request), cancellationToken);

    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var item in inner.StreamAsync(Apply(request), cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    private LLMRequest Apply(LLMRequest request) => request with
    {
        Temperature = request.Temperature ?? temperature,
        MaxOutputTokens = request.MaxOutputTokens ?? maxOutputTokens,
    };
}
