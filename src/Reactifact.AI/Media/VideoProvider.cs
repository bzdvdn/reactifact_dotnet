using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Base contract for async video generation (submit → poll → download), with
/// shared OpenAI-compatible HTTP auth, retries and best-effort polling.
/// </summary>
public abstract class VideoProvider
{
    private const int MaxMediaBytes = 256 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly HttpClient _downloadHttp;
    private readonly string? _apiKey;
    private readonly string _authHeader;
    private readonly string? _authScheme;
    private readonly IReadOnlyDictionary<string, string> _extraHeaders;
    private readonly double _timeout;

    /// <summary>Creates a video provider.</summary>
    protected VideoProvider(
        string baseUrl,
        string? apiKey = null,
        string? model = null,
        double timeout = 300.0,
        string authHeader = "Authorization",
        string? authScheme = "Bearer",
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        int retryAttempts = 3,
        HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        if (timeout <= 0) throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        if (retryAttempts < 1) throw new ArgumentOutOfRangeException(nameof(retryAttempts), "retryAttempts must be at least 1");
        BaseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _authHeader = authHeader;
        _authScheme = authScheme;
        _extraHeaders = extraHeaders ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _timeout = timeout;
        RetryAttempts = retryAttempts;
        Model = model;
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

    /// <summary>Base API URL.</summary>
    public string BaseUrl { get; }
    /// <summary>Default model id, when any.</summary>
    public string? Model { get; }
    /// <summary>Maximum attempts for transient HTTP failures.</summary>
    public int RetryAttempts { get; }
    /// <summary>Configured timeout in seconds.</summary>
    public double Timeout => _timeout;
    /// <summary>Underlying HTTP client.</summary>
    protected HttpClient Http => _http;

    /// <summary>Submits a generation request and returns its task id.</summary>
    public abstract ValueTask<string> GenerateAsync(
        string prompt,
        string? size = null,
        double? duration = null,
        string? quality = null,
        string? image = null,
        string? ratio = null,
        int? height = null,
        int? width = null,
        string? negativePrompt = null,
        double? guidanceScale = null,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches the current state of a task.</summary>
    public abstract ValueTask<VideoResult> FetchAsync(string taskId, CancellationToken cancellationToken = default);

    /// <summary>Polls until completed/failed or timeout; transient fetch errors are retried on the next interval.</summary>
    public async Task<VideoResult> PollAsync(
        string taskId,
        TimeSpan? timeout = null,
        TimeSpan? interval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        var limit = timeout ?? TimeSpan.FromSeconds(600);
        var delay = interval ?? TimeSpan.FromSeconds(5);
        var started = DateTimeOffset.UtcNow;
        VideoResult? lastResult = null;
        string? lastError = null;
        while (true)
        {
            try
            {
                lastResult = await FetchAsync(taskId, cancellationToken).ConfigureAwait(false);
                lastError = null;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                lastError = ex.Message;
            }
            if (lastError is null && lastResult is not null && lastResult.Status is "completed" or "failed")
            {
                return lastResult;
            }
            if (DateTimeOffset.UtcNow - started >= limit)
            {
                return lastError is null && lastResult is not null
                    ? lastResult
                    : new VideoResult { Id = taskId, Status = "failed", Error = $"polling timed out after repeated fetch failures: {lastError}" };
            }
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Task.Yield();
            }
        }
    }

    /// <summary>Returns finished video bytes from embedded data or a completed task URL.</summary>
    public async ValueTask<byte[]?> DownloadAsync(VideoResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Data is not null) return result.Data;
        if (string.IsNullOrWhiteSpace(result.Url)) return null;
        OutboundHttpGuard.ValidateUri(result.Url, paramName: "url");
        return await SendBytesWithRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Get, result.Url!),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Maps provider-specific status strings to pending/processing/completed/failed.</summary>
    protected static string MapStatus(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "queued" or "queued_processing" or "in_progress" or "processing" or "running" or "dreaming" => raw!.Trim().Equals("queued", StringComparison.OrdinalIgnoreCase) ? "pending" : "processing",
        "completed" or "succeeded" or "success" => "completed",
        "failed" or "error" => "failed",
        _ => "pending",
    };

    /// <summary>Creates an authenticated request with configured extra headers.</summary>
    protected HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(_apiKey))
        {
            request.Headers.TryAddWithoutValidation(_authHeader,
                string.IsNullOrEmpty(_authScheme) ? _apiKey : $"{_authScheme} {_apiKey}");
        }
        foreach (var pair in _extraHeaders)
        {
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
        return request;
    }

    /// <summary>Sends a JSON request with retries for 429/5xx/transient network errors and returns the raw JSON body.</summary>
    protected async Task<JsonDocument> SendJsonWithRetryAsync(string method, string url, object? payload, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            try
            {
                using var request = CreateRequest(new HttpMethod(method), url);
                if (payload is not null)
                {
                    request.Content = new StringContent(JsonSerializer.Serialize(payload, JsonDefaults.Options), Encoding.UTF8, "application/json");
                }
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                if ((int)response.StatusCode is not (429 or >= 500))
                {
                    response.EnsureSuccessStatusCode();
                }
                lastError = new HttpRequestException($"video provider returned {(int)response.StatusCode}");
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
        throw lastError ?? new HttpRequestException("video provider request failed");
    }

    private async Task<byte[]> SendBytesWithRetryAsync(Func<HttpRequestMessage> factory, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= RetryAttempts; attempt++)
        {
            try
            {
                using var request = factory();
                using var response = await _downloadHttp.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return await ProviderSupport.ReadBytesLimitedAsync(
                        response.Content, MaxMediaBytes, cancellationToken).ConfigureAwait(false);
                }
                if ((int)response.StatusCode is not (429 or >= 500))
                {
                    response.EnsureSuccessStatusCode();
                }
                lastError = new HttpRequestException($"video download returned {(int)response.StatusCode}");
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
        throw lastError ?? new HttpRequestException("video download failed");
    }

    /// <summary>Extracts a string property from a JSON object.</summary>
    protected static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
