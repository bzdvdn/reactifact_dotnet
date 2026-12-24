using Microsoft.Extensions.Logging;
using System.Xml.Linq;

namespace Reactifact.Knowledge;

/// <summary>Fetches documents from explicit URLs or a sitemap with conditional listing.</summary>
public sealed class HttpConnector : IListingConnector, IDisposable
{
    private readonly List<string> _urls;
    private readonly string? _sitemap;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly int _maxConcurrency;
    private readonly OutboundHttpPolicy _httpPolicy;
    private List<string>? _resolved;

    /// <summary>Creates an HTTP connector.</summary>
    public HttpConnector(
        IEnumerable<string>? urls = null,
        string? sitemap = null,
        string sourceId = "http",
        IReadOnlyDictionary<string, string>? headers = null,
        TimeSpan? timeout = null,
        int maxConcurrency = 8,
        HttpClient? client = null,
        OutboundHttpPolicy? httpPolicy = null)
    {
        _httpPolicy = httpPolicy ?? OutboundHttpPolicy.Default;
        _urls = urls?.Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.Ordinal).ToList() ?? [];
        foreach (var url in _urls)
        {
            OutboundHttpGuard.ValidateUri(url, _httpPolicy, nameof(urls));
        }
        if (!string.IsNullOrWhiteSpace(sitemap))
        {
            OutboundHttpGuard.ValidateUri(sitemap, _httpPolicy, nameof(sitemap));
        }
        if (_urls.Count == 0 && string.IsNullOrWhiteSpace(sitemap))
        {
            throw new ConfigException("HttpConnector needs urls or sitemap");
        }
        _sitemap = sitemap;
        SourceId = sourceId;
        _maxConcurrency = Math.Max(1, maxConcurrency);
        if (client is not null)
        {
            _client = client;
            _ownsClient = false;
        }
        else
        {
            _client = OutboundHttpGuard.CreateClient(timeout ?? TimeSpan.FromSeconds(30), _httpPolicy);
            _ownsClient = true;
        }
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("reactifact-knowledge/0.2");
        if (headers is not null)
        {
            foreach (var pair in headers)
            {
                _client.DefaultRequestHeaders.TryAddWithoutValidation(pair.Key, pair.Value);
            }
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
        var urls = await ResolveUrlsAsync(cancellationToken).ConfigureAwait(false);
        return await GatherAsync(urls, DocumentMetaAsync, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default) =>
        FetchAsync(null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RawDocument>> FetchAsync(
        IReadOnlySet<string>? uris,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> urls = uris is null
            ? await ResolveUrlsAsync(cancellationToken).ConfigureAwait(false)
            : uris.OrderBy(url => url, StringComparer.Ordinal).ToArray();
        return await GatherAsync(urls, DocumentAsync, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<T>> GatherAsync<T>(IReadOnlyList<string> urls, Func<string, CancellationToken, Task<T>> fetchOne,
        CancellationToken cancellationToken)
    {
        using var semaphore = new SemaphoreSlim(_maxConcurrency);
        var tasks = urls.Select(async url =>
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await fetchOne(url, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                semaphore.Release();
            }
        }).ToArray();
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();
    }

    private async Task<DocumentMeta> DocumentMetaAsync(string url, CancellationToken cancellationToken)
    {
        OutboundHttpGuard.ValidateUri(url, _httpPolicy);
        using var head = new HttpRequestMessage(HttpMethod.Head, url);
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(head, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SourceException($"HTTP HEAD {url} failed: {ex.Message}", ex);
        }
        using (response)
        {
            if ((int)response.StatusCode is 405 or 501)
            {
                using var get = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (!get.IsSuccessStatusCode)
                {
                    throw new SourceException($"HTTP GET {url} returned {(int)get.StatusCode}");
                }
                var bytes = await get.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                return new DocumentMeta
                {
                    Uri = url,
                    StepId = url,
                    Fingerprint = ContentHash.Sha256(bytes),
                    ContentType = ContentTypeOf(get),
                };
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new SourceException($"HTTP HEAD {url} returned {(int)response.StatusCode}");
            }
            var fingerprint = response.Headers.ETag?.ToString()
                              ?? response.Content.Headers.LastModified?.ToString("O")
                              ?? "";
            return new DocumentMeta
            {
                Uri = url,
                StepId = url,
                Fingerprint = fingerprint,
                ContentType = ContentTypeOf(response),
            };
        }
    }

    private async Task<RawDocument> DocumentAsync(string url, CancellationToken cancellationToken)
    {
        OutboundHttpGuard.ValidateUri(url, _httpPolicy);
        ReactifactLog.CreateLogger("Reactifact.Knowledge.Http").LogDebug("http fetch url={Url}", url);
        HttpResponseMessage response;
        try
        {
            response = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SourceException($"HTTP GET {url} failed: {ex.Message}", ex);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new SourceException($"HTTP GET {url} returned {(int)response.StatusCode}");
            }
            var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var path = Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : url;
            var title = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(title))
            {
                title = url;
            }
            return new RawDocument
            {
                StepId = url,
                Uri = url,
                ContentType = ContentTypeOf(response) ?? "text/plain",
                Data = data,
                Metadata = new Dictionary<string, object?>
                {
                    ["sourceUrl"] = url,
                    ["title"] = title,
                },
            };
        }
    }

    private async Task<List<string>> ResolveUrlsAsync(CancellationToken cancellationToken)
    {
        if (_resolved is not null)
        {
            return _resolved;
        }
        var urls = new List<string>(_urls);
        if (!string.IsNullOrWhiteSpace(_sitemap))
        {
            urls.AddRange(await SitemapUrlsAsync(_sitemap, 0, cancellationToken).ConfigureAwait(false));
        }
        _resolved = urls.Distinct(StringComparer.Ordinal).ToList();
        return _resolved;
    }

    private async Task<List<string>> SitemapUrlsAsync(string url, int depth, CancellationToken cancellationToken)
    {
        OutboundHttpGuard.ValidateUri(url, _httpPolicy);
        using var response = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new SourceException($"HTTP GET {url} returned {(int)response.StatusCode}");
        }
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        XDocument document;
        try
        {
            using var stream = new MemoryStream(bytes);
            document = XDocument.Load(stream);
        }
        catch (Exception ex)
        {
            throw new SourceException($"invalid sitemap '{url}': {ex.Message}", ex);
        }
        var root = document.Root ?? throw new SourceException($"invalid sitemap '{url}': no root");
        var locations = root.Descendants()
            .Where(element => element.Name.LocalName == "loc")
            .Select(element => element.Value.Trim())
            .Where(location => location.Length > 0)
            .ToList();
        if (root.Name.LocalName == "sitemapindex" && depth < 1)
        {
            var nested = new List<string>();
            foreach (var location in locations)
            {
                nested.AddRange(await SitemapUrlsAsync(location, depth + 1, cancellationToken).ConfigureAwait(false));
            }
            return nested;
        }
        return locations;
    }

    private static string? ContentTypeOf(HttpResponseMessage response)
    {
        var value = response.Content.Headers.ContentType?.MediaType;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
