using System.Text.Json;

namespace Reactifact.AI;

/// <summary>OpenAI-compatible <c>/embeddings</c> implementation of <see cref="IEmbedder"/>.</summary>
public sealed class OpenAICompatibleEmbedder : IEmbedder
{
    private const string ProviderName = "OpenAI-compatible embedder";
    private readonly HttpClient _http;
    private readonly LLMHttpOptions? _options;

    /// <summary>Creates an embedder over an injected <see cref="HttpClient"/>.</summary>
    /// <param name="http">HTTP client used for requests; owned by the caller.</param>
    /// <param name="model">Default embedding model id.</param>
    /// <param name="baseUrl">Base URL including API prefix, for example <c>https://api.openai.com/v1</c>.</param>
    /// <param name="apiKey">Optional bearer API key.</param>
    /// <param name="options">Optional HTTP/auth/body options.</param>
    public OpenAICompatibleEmbedder(
        HttpClient http,
        string model,
        string baseUrl,
        string? apiKey = null,
        LLMHttpOptions? options = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options;
        Model = !string.IsNullOrWhiteSpace(model)
            ? model
            : throw new ArgumentException("model must be non-empty", nameof(model));
        BaseUrl = !string.IsNullOrWhiteSpace(baseUrl)
            ? baseUrl.TrimEnd('/')
            : throw new ArgumentException("baseUrl must be non-empty", nameof(baseUrl));
        ApiKey = options?.ApiKey ?? apiKey;
    }

    /// <summary>Default embedding model id.</summary>
    public string Model { get; }

    /// <summary>Base URL including API prefix.</summary>
    public string BaseUrl { get; }

    /// <summary>Optional API key.</summary>
    public string? ApiKey { get; }

    /// <inheritdoc />
    public async ValueTask<EmbeddingResponse> EmbedAsync(
        EmbeddingRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model ?? Model,
            ["input"] = request.Inputs.ToArray(),
        };
        ProviderSupport.ApplyExtraBody(payload, _options);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/embeddings")
        {
            Content = ProviderSupport.JsonContent(payload),
        };
        ProviderSupport.ApplyAuth(httpRequest, ApiKey, _options, "Authorization", "Bearer");
        ProviderSupport.ApplyExtraHeaders(httpRequest, _options);
        using var response = await _http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw ProviderSupport.StatusError(ProviderName, response, body);
        }
        using var document = ProviderSupport.ParseJson(ProviderName, body, (int)response.StatusCode);
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array)
        {
            throw new LLMProviderException(ProviderName + " response has no data array: " + body, responseBody: body);
        }
        var indexed = new List<(int Index, float[] Vector)>();
        var ordinal = 0;
        foreach (var item in data.EnumerateArray())
        {
            var index = ordinal;
            if (item.TryGetProperty("index", out var indexElement) &&
                indexElement.ValueKind == JsonValueKind.Number &&
                indexElement.TryGetInt32(out var parsedIndex))
            {
                index = parsedIndex;
            }
            if (!item.TryGetProperty("embedding", out var embedding) ||
                embedding.ValueKind != JsonValueKind.Array)
            {
                throw new LLMProviderException(ProviderName + " response item has no embedding: " + body, responseBody: body);
            }
            var vector = embedding.EnumerateArray().Select(value => value.GetSingle()).ToArray();
            indexed.Add((index, vector));
            ordinal++;
        }
        var vectors = indexed.OrderBy(item => item.Index).Select(item => item.Vector).ToArray();
        EmbeddingUsage? usage = null;
        if (root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
        {
            usage = new EmbeddingUsage(
                ProviderSupport.GetLong(usageElement, "prompt_tokens"),
                ProviderSupport.GetLong(usageElement, "total_tokens"));
        }
        return new EmbeddingResponse
        {
            Vectors = vectors,
            Model = ProviderSupport.GetString(root, "model") ?? request.Model ?? Model,
            Usage = usage,
        };
    }
}
