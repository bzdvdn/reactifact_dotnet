using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.Cloud;

/// <summary>Fetches objects from one Google Cloud Storage bucket over the JSON API.</summary>
public sealed class GcsConnector : IListingConnector, IDisposable
{
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly string _baseUrl;
    private readonly string? _token;
    private readonly string[]? _extensions;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    /// <summary>Creates a GCS connector.</summary>
    public GcsConnector(
        string bucket,
        string prefix = "",
        string sourceId = "gcs",
        IEnumerable<string>? extensions = null,
        string? project = null,
        string? accessToken = null,
        string? accessTokenEnv = null,
        string baseUrl = "https://storage.googleapis.com",
        TimeSpan? timeout = null,
        HttpClient? client = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucket);
        if (accessToken is not null && accessTokenEnv is not null)
        {
            throw new ConfigException("provide either accessToken or accessTokenEnv, not both");
        }
        if (accessTokenEnv is not null)
        {
            accessToken = Environment.GetEnvironmentVariable(accessTokenEnv);
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                throw new ConfigException($"environment variable '{accessTokenEnv}' is not set");
            }
        }
        _bucket = bucket;
        _prefix = prefix;
        SourceId = sourceId;
        _extensions = extensions?.Select(extension => extension.ToLowerInvariant()).ToArray();
        _token = accessToken;
        _baseUrl = baseUrl.TrimEnd('/');
        _ = project;
        if (client is not null)
        {
            _client = client;
            _ownsClient = false;
        }
        else
        {
            _client = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
            _ownsClient = true;
        }
    }

    /// <inheritdoc />
    public string SourceId { get; }

    /// <summary>Disposes the owned HTTP client.</summary>
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<DocumentMeta>> ListDocumentsAsync(CancellationToken cancellationToken = default)
    {
        var documents = new List<DocumentMeta>();
        string? pageToken = null;
        do
        {
            var url = $"{_baseUrl}/storage/v1/b/{Uri.EscapeDataString(_bucket)}/o?prefix={Uri.EscapeDataString(_prefix)}";
            if (!string.IsNullOrEmpty(pageToken))
            {
                url += "&pageToken=" + Uri.EscapeDataString(pageToken);
            }
            using var response = await SendAsync(HttpMethod.Get, url, cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (document.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "";
                    if (name.Length == 0 || !Wanted(name))
                    {
                        continue;
                    }
                    var fingerprint = item.TryGetProperty("generation", out var generation) ? generation.GetString() ?? ""
                        : item.TryGetProperty("etag", out var etag) ? etag.GetString() ?? "" : "";
                    var contentType = item.TryGetProperty("contentType", out var type) && type.ValueKind == JsonValueKind.String
                        ? type.GetString()
                        : null;
                    documents.Add(new DocumentMeta
                    {
                        Uri = name,
                        StepId = name,
                        Fingerprint = fingerprint,
                        ContentType = string.IsNullOrWhiteSpace(contentType) ? CloudContentTypes.ForUri(name) : contentType,
                    });
                }
            }
            pageToken = document.RootElement.TryGetProperty("nextPageToken", out var next) && next.ValueKind == JsonValueKind.String
                ? next.GetString()
                : null;
        }
        while (!string.IsNullOrEmpty(pageToken));
        return documents.OrderBy(document => document.Uri, StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default) =>
        FetchAsync(null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RawDocument>> FetchAsync(IReadOnlySet<string>? uris, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> keys = uris is null
            ? (await ListDocumentsAsync(cancellationToken).ConfigureAwait(false)).Select(document => document.Uri).ToArray()
            : uris.OrderBy(uri => uri, StringComparer.Ordinal).ToArray();
        var result = new List<RawDocument>(keys.Count);
        foreach (var key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = $"{_baseUrl}/storage/v1/b/{Uri.EscapeDataString(_bucket)}/o/{Uri.EscapeDataString(key)}?alt=media";
            using var response = await SendAsync(HttpMethod.Get, url, cancellationToken).ConfigureAwait(false);
            var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType;
            result.Add(new RawDocument
            {
                StepId = key,
                Uri = key,
                ContentType = string.IsNullOrWhiteSpace(contentType) ? CloudContentTypes.ForUri(key) : contentType,
                Data = data,
                Metadata = new Dictionary<string, object?>
                {
                    ["sourceUrl"] = $"gs://{_bucket}/{key}",
                    ["title"] = Path.GetFileNameWithoutExtension(key),
                },
            });
        }
        return result;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.ParseAdd("reactifact-knowledge/0.2");
        if (!string.IsNullOrEmpty(_token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SourceException($"GCS {method} {url} failed: {ex.Message}", ex);
        }
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new SourceException($"GCS {method} {url} returned {status}");
        }
        return response;
    }

    private bool Wanted(string key) =>
        _extensions is not { Length: > 0 } ||
        _extensions.Any(extension => key.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
}
