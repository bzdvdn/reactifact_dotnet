using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>OpenAI-compatible image generator posting to <c>{baseUrl}/images</c> and decoding <c>b64_json</c> or fetching a returned URL.</summary>
public sealed class OpenAICompatibleImageProvider : IImageProvider
{
    private readonly string _baseUrl;
    private readonly string? _apiKey;
    private readonly string _authHeader;
    private readonly string? _authScheme;
    private const int MaxMediaBytes = 64 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly HttpClient _downloadHttp;

    /// <summary>Creates an image provider.</summary>
    public OpenAICompatibleImageProvider(
        string baseUrl = "https://api.openai.com/v1",
        string? apiKey = null,
        string model = "gpt-image-1",
        double timeout = 120.0,
        string authHeader = "Authorization",
        string authScheme = "Bearer",
        int n = 1,
        string? size = null,
        string? quality = null,
        int retryAttempts = 3,
        HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (timeout <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        }
        if (retryAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(retryAttempts), "retryAttempts must be at least 1");
        }
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _authHeader = authHeader;
        _authScheme = authScheme;
        Model = model;
        N = n;
        Size = size;
        Quality = quality;
        RetryAttempts = retryAttempts;
        if (httpClient is null)
        {
            _http = ProviderSupport.CreateClient(TimeSpan.FromSeconds(timeout));
            _downloadHttp = ProviderSupport.CreateGuardedClient(TimeSpan.FromSeconds(timeout));
        }
        else
        {
            _http = httpClient;
            _downloadHttp = httpClient;
        }
    }

    /// <summary>Default model id.</summary>
    public string Model { get; }
    /// <summary>Default image count.</summary>
    public int N { get; }
    /// <summary>Default image size, when set.</summary>
    public string? Size { get; }
    /// <summary>Default quality, when set.</summary>
    public string? Quality { get; }
    /// <summary>Maximum attempts for transient HTTP failures.</summary>
    public int RetryAttempts { get; }
    /// <summary>Base API URL.</summary>
    public string BaseUrl => _baseUrl;

    /// <inheritdoc />
    public async ValueTask<byte[]?> GenerateAsync(
        string prompt,
        string? size = null,
        int? n = null,
        string? quality = null,
        string? style = null,
        string? aspectRatio = null,
        string? resolution = null,
        string? outputFormat = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        var payload = new Dictionary<string, object?>
        {
            ["model"] = Model,
            ["prompt"] = prompt,
            ["n"] = n ?? N,
        };
        if (size is not null) payload["size"] = size;
        else if (Size is not null) payload["size"] = Size;
        if (quality is not null) payload["quality"] = quality;
        else if (Quality is not null) payload["quality"] = Quality;
        if (style is not null) payload["style"] = style;
        if (aspectRatio is not null) payload["aspect_ratio"] = aspectRatio;
        if (resolution is not null) payload["resolution"] = resolution;
        if (outputFormat is not null) payload["output_format"] = outputFormat;
        using var response = await SendWithRetryAsync(
            _http,
            () => CreateRequest(HttpMethod.Post, $"{_baseUrl}/images", JsonSerializer.Serialize(payload, JsonDefaults.Options), "application/json"),
            cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (document.RootElement.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Array &&
            data.GetArrayLength() > 0 &&
            data[0].ValueKind == JsonValueKind.Object)
        {
            var first = data[0];
            if (first.TryGetProperty("b64_json", out var b64) && b64.ValueKind == JsonValueKind.String &&
                b64.GetString() is { Length: > 0 } encoded)
            {
                if ((long)encoded.Length > (long)MaxMediaBytes * 4 / 3 + 4)
                {
                    throw new HttpRequestException($"image payload exceeds the {MaxMediaBytes} byte limit");
                }
                return Convert.FromBase64String(encoded);
            }
            if (first.TryGetProperty("url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String &&
                urlElement.GetString() is { Length: > 0 } url)
            {
                OutboundHttpGuard.ValidateUri(url, paramName: "url");
                using var fetched = await SendWithRetryAsync(
                    _downloadHttp,
                    () => CreateDownloadRequest(url),
                    cancellationToken).ConfigureAwait(false);
                return await ProviderSupport.ReadBytesLimitedAsync(
                    fetched.Content, MaxMediaBytes, cancellationToken).ConfigureAwait(false);
            }
        }
        return null;
    }

    private static HttpRequestMessage CreateDownloadRequest(string url)
    {
        // Never attach the provider API key to a content URL returned in a response.
        return new HttpRequestMessage(HttpMethod.Get, url);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url, string? body, string? contentType)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, contentType!);
        }
        if (!string.IsNullOrEmpty(_apiKey))
        {
            var value = string.IsNullOrEmpty(_authScheme) ? _apiKey : $"{_authScheme} {_apiKey}";
            request.Headers.TryAddWithoutValidation(_authHeader, value);
        }
        return request;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        HttpClient client,
        Func<HttpRequestMessage> factory,
        CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            try
            {
                using var request = factory();
                var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }
                if ((int)response.StatusCode is not (429 or >= 500))
                {
                    response.EnsureSuccessStatusCode();
                }
                lastError = new HttpRequestException($"image provider returned {(int)response.StatusCode}");
                response.Dispose();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
            }
            if (attempt < RetryAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
        throw lastError ?? new HttpRequestException("image generation failed");
    }
}
