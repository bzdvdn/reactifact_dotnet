using System.Net.Http.Headers;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>OpenAI-compatible speech-to-text provider posting multipart audio to <c>{baseUrl}/audio/transcriptions</c>.</summary>
public sealed class OpenAICompatibleTranscriber : ITranscriberProvider
{
    private readonly string _baseUrl;
    private readonly string? _apiKey;
    private readonly string _authHeader;
    private readonly string? _authScheme;
    private readonly string _defaultMimeType;
    private readonly string _defaultFilename;
    private readonly HttpClient _http;

    /// <summary>Creates a transcriber provider.</summary>
    public OpenAICompatibleTranscriber(
        string baseUrl = "https://api.openai.com/v1",
        string? apiKey = null,
        string model = "whisper-1",
        double timeout = 120.0,
        string authHeader = "Authorization",
        string? authScheme = "Bearer",
        string mimeType = "audio/webm",
        string filename = "audio.webm",
        int retryAttempts = 3,
        HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (timeout <= 0) throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        if (retryAttempts < 1) throw new ArgumentOutOfRangeException(nameof(retryAttempts), "retryAttempts must be at least 1");
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _authHeader = authHeader;
        _authScheme = authScheme;
        _defaultMimeType = mimeType;
        _defaultFilename = filename;
        _http = httpClient ?? ProviderSupport.CreateClient(TimeSpan.FromSeconds(timeout));
        Model = model;
        RetryAttempts = retryAttempts;
    }

    /// <summary>Default model.</summary>
    public string Model { get; }
    /// <summary>Base API URL.</summary>
    public string BaseUrl => _baseUrl;
    /// <summary>Maximum attempts.</summary>
    public int RetryAttempts { get; }

    /// <inheritdoc />
    public async ValueTask<string> TranscribeAsync(
        byte[] audio,
        string? filename = null,
        string? mimeType = null,
        string? model = null,
        string? language = null,
        string? prompt = null,
        string? responseFormat = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        Exception? lastError = null;
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/audio/transcriptions");
                var form = new MultipartFormDataContent();
                var fileContent = new ByteArrayContent(audio);
                fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse(mimeType ?? _defaultMimeType);
                form.Add(fileContent, "file", filename ?? _defaultFilename);
                form.Add(new StringContent(model ?? Model), "model");
                if (language is not null) form.Add(new StringContent(language), "language");
                if (prompt is not null) form.Add(new StringContent(prompt), "prompt");
                if (responseFormat is not null) form.Add(new StringContent(responseFormat), "response_format");
                request.Content = form;
                if (!string.IsNullOrEmpty(_apiKey))
                {
                    request.Headers.TryAddWithoutValidation(_authHeader,
                        string.IsNullOrEmpty(_authScheme) ? _apiKey : $"{_authScheme} {_apiKey}");
                }
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                    return document.RootElement.ValueKind == JsonValueKind.Object &&
                           document.RootElement.TryGetProperty("text", out var text)
                        ? text.ToString()
                        : document.RootElement.ToString();
                }
                if ((int)response.StatusCode is not (429 or >= 500))
                {
                    response.EnsureSuccessStatusCode();
                }
                lastError = new HttpRequestException($"transcriber returned {(int)response.StatusCode}");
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
        throw lastError ?? new HttpRequestException("transcription failed");
    }
}
