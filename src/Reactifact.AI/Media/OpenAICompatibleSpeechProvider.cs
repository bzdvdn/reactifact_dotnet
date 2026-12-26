using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>OpenAI-compatible text-to-speech provider posting JSON to <c>{baseUrl}/audio/speech</c>.</summary>
public sealed class OpenAICompatibleSpeechProvider : ISpeechProvider
{
    private readonly string _baseUrl;
    private readonly string? _apiKey;
    private readonly string _authHeader;
    private readonly string? _authScheme;
    private readonly Dictionary<string, object?> _extra;
    private readonly HttpClient _http;

    /// <summary>Creates a speech provider.</summary>
    public OpenAICompatibleSpeechProvider(
        string baseUrl = "https://api.openai.com/v1",
        string? apiKey = null,
        string model = "tts-1",
        string voice = "alloy",
        double timeout = 60.0,
        string authHeader = "Authorization",
        string? authScheme = "Bearer",
        IReadOnlyDictionary<string, object?>? extraParams = null,
        int retryAttempts = 3,
        HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(voice);
        if (timeout <= 0) throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        if (retryAttempts < 1) throw new ArgumentOutOfRangeException(nameof(retryAttempts), "retryAttempts must be at least 1");
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _authHeader = authHeader;
        _authScheme = authScheme;
        _extra = extraParams is null ? [] : new Dictionary<string, object?>(extraParams, StringComparer.Ordinal);
        Model = model;
        Voice = voice;
        RetryAttempts = retryAttempts;
        _http = httpClient ?? ProviderSupport.CreateClient(TimeSpan.FromSeconds(timeout));
    }

    /// <summary>Default model.</summary>
    public string Model { get; }
    /// <summary>Default voice.</summary>
    public string Voice { get; }
    /// <summary>Base API URL.</summary>
    public string BaseUrl => _baseUrl;
    /// <summary>Maximum attempts.</summary>
    public int RetryAttempts { get; }

    /// <inheritdoc />
    public async ValueTask<byte[]> SynthesizeAsync(
        string text,
        string? voice = null,
        string? model = null,
        string? responseFormat = null,
        double? speed = null,
        string? instructions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model ?? Model,
            ["input"] = text,
            ["voice"] = voice ?? Voice,
        };
        if (responseFormat is not null) payload["response_format"] = responseFormat;
        if (speed is not null) payload["speed"] = speed.Value;
        if (instructions is not null) payload["instructions"] = instructions;
        foreach (var pair in _extra) payload[pair.Key] = pair.Value;
        Exception? lastError = null;
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            try
            {
                using var request = CreateRequest(HttpMethod.Post, $"{_baseUrl}/audio/speech");
                request.Content = new StringContent(JsonSerializer.Serialize(payload, JsonDefaults.Options), Encoding.UTF8, "application/json");
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return await ProviderSupport.ReadBytesLimitedAsync(
                        response.Content, 64 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
                }
                if ((int)response.StatusCode is not (429 or >= 500))
                {
                    response.EnsureSuccessStatusCode();
                }
                lastError = new HttpRequestException($"speech provider returned {(int)response.StatusCode}");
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
        throw lastError ?? new HttpRequestException("speech synthesis failed");
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(_apiKey))
        {
            request.Headers.TryAddWithoutValidation(_authHeader,
                string.IsNullOrEmpty(_authScheme) ? _apiKey : $"{_authScheme} {_apiKey}");
        }
        return request;
    }
}
