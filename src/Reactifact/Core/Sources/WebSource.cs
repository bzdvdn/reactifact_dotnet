using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Reactifact;

/// <summary>
/// HTTP page source with lazy fetching and caching. Registered URLs are not
/// fetched until a search or resolve needs them; pages are ranked by keyword overlap.
/// </summary>
public sealed partial class WebSource : ISource, IDisposable
{
    private readonly List<(string Url, string Title)> _urls = [];
    private readonly Dictionary<string, CachedWebPage> _cache = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _slots;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    /// <summary>Creates a web source over optional URLs.</summary>
    public WebSource(
        IEnumerable<string>? urls = null,
        string sourceId = "web",
        TimeSpan? timeout = null,
        string userAgent = "reactifact-agent (+https://github.com/bzdvdn/reactifact)",
        int maxConcurrency = 8,
        HttpClient? client = null)
    {
        if (maxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "maxConcurrency must be >= 1");
        }
        SourceId = sourceId;
        _slots = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        if (client is not null)
        {
            _client = client;
            _ownsClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = ConnectValidatedAsync,
            };
            _client = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(15) };
            _ownsClient = true;
        }
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        _client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        _client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        if (urls is not null)
        {
            foreach (var url in urls)
            {
                AddUrl(url);
            }
        }
    }

    /// <inheritdoc />
    public string SourceId { get; }

    /// <inheritdoc />
    public bool Preferred => false;

    /// <summary>Registered (url, title) pairs — listing them never fetches pages.</summary>
    public IReadOnlyList<(string Url, string Title)> Urls
    {
        get
        {
            lock (_gate)
            {
                return _urls.ToArray();
            }
        }
    }

    /// <summary>Registers a URL to consider; duplicates are ignored.</summary>
    public void AddUrl(string url, string title = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            throw new ArgumentException("web source URL must be an absolute http(s) URI", nameof(url));
        }
        ValidateUri(parsed, nameof(url));
        lock (_gate)
        {
            if (!_urls.Any(item => string.Equals(item.Url, url, StringComparison.Ordinal)))
            {
                _urls.Add((url, title ?? ""));
            }
        }
    }

    /// <summary>Disposes the owned HTTP client.</summary>
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
        _slots.Dispose();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SourceRef>> SearchAsync(
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        await EnsureAllAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<SourceRef>();
        foreach (var (url, registeredTitle) in Urls)
        {
            CachedWebPage? entry = null;
            lock (_gate)
            {
                _cache.TryGetValue(url, out entry);
            }
            if (entry is null)
            {
                continue;
            }
            var score = TokenScorer.Score(entry.Text, query);
            if (score <= 0)
            {
                continue;
            }
            results.Add(new SourceRef
            {
                SourceId = SourceId,
                Locator = url,
                Score = Math.Round(score, 3),
                Title = entry.Title.Length > 0 ? entry.Title : registeredTitle,
                Excerpt = entry.Text.Length > 220 ? entry.Text[..220] : entry.Text,
            });
        }
        return results.OrderByDescending(item => item.Score ?? 0.0).Take(Math.Max(0, limit)).ToArray();
    }

    /// <inheritdoc />
    public async ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var entry = await EnsureAsync(reference.Locator, reference.Title, cancellationToken).ConfigureAwait(false);
        return entry.Text;
    }

    /// <summary>Returns cleaned text plus raw response bytes/revision for capture.</summary>
    public async ValueTask<ResolvedSource> ResolveCapturedAsync(
        SourceRef reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var page = await EnsureAsync(reference.Locator, reference.Title, cancellationToken).ConfigureAwait(false);
        return new ResolvedSource
        {
            Content = page.Text,
            Raw = page.Raw,
            ContentType = page.ContentType,
            SourceRevision = page.SourceRevision,
            Complete = true,
        };
    }

    private async Task EnsureAllAsync(CancellationToken cancellationToken)
    {
        var urls = Urls;
        if (urls.Count == 0)
        {
            return;
        }
        await Task.WhenAll(urls.Select(item => EnsureAsync(item.Url, item.Title, cancellationToken))).ConfigureAwait(false);
    }

    private async Task<CachedWebPage> EnsureAsync(string url, string title, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(url, out var cached))
            {
                return cached;
            }
        }
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(url, out var cached))
                {
                    return cached;
                }
            }
            string html;
            byte[] raw;
            string contentType;
            string revision;
            try
            {
                (html, raw, contentType, revision) = await FetchAsync(url, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new HttpRequestException($"HTTP GET {url} failed: {ex.Message}", ex);
            }
            var pageTitle = title;
            if (string.IsNullOrWhiteSpace(pageTitle))
            {
                var match = TitleRegex().Match(html);
                pageTitle = match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value).Trim() : url;
            }
            var entry = new CachedWebPage(pageTitle, ToText(html), raw, contentType, revision);
            lock (_gate)
            {
                _cache[url] = entry;
            }
            return entry;
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<(string Html, byte[] Raw, string ContentType, string Revision)> FetchAsync(
        string url, CancellationToken cancellationToken)
    {
        var current = new Uri(url, UriKind.Absolute);
        for (var hop = 0; hop <= 5; hop++)
        {
            await EnsureAllowedAsync(current, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            using var response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is { } location)
            {
                if (hop == 5)
                {
                    throw new HttpRequestException($"too many redirects fetching {url}");
                }
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP GET {current} returned {(int)response.StatusCode}");
            }
            var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var raw = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            var revision = response.Headers.ETag?.ToString()
                           ?? response.Content.Headers.LastModified?.ToString("R")
                           ?? "";
            return (html, raw, contentType, revision);
        }
        throw new HttpRequestException($"too many redirects fetching {url}");
    }

    private async Task EnsureAllowedAsync(Uri uri, CancellationToken cancellationToken)
    {
        ValidateUri(uri, nameof(uri));
        if (!_ownsClient)
        {
            return;
        }
        var addresses = await Dns.GetHostAddressesAsync(uri.DnsSafeHost, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"URL host could not be resolved: {uri.Host}");
        }
        if (addresses.Any(IsBlockedAddress))
        {
            throw new HttpRequestException($"URL host resolves to a blocked address: {uri.Host}");
        }
    }

    private static async ValueTask<Stream> ConnectValidatedAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(IsBlockedAddress))
        {
            throw new HttpRequestException($"URL host is not allowed or resolves to a blocked address: {host}");
        }
        Exception? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                socket.Dispose();
            }
        }
        throw new HttpRequestException($"could not connect to {host}: {lastError?.Message}", lastError);
    }

    private static void ValidateUri(Uri uri, string paramName)
    {
        if (!uri.IsAbsoluteUri ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("web source URL must use http or https", paramName);
        }
        if (uri.UserInfo.Length > 0)
        {
            throw new ArgumentException("web source URL must not contain user information", paramName);
        }
        var host = uri.IdnHost.TrimEnd('.');
        if (host.Length == 0 ||
            string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"web source host is not allowed: {uri.Host}", paramName);
        }
        if (IPAddress.TryParse(host, out var address) && IsBlockedAddress(address))
        {
            throw new ArgumentException($"web source address is not allowed: {uri.Host}", paramName);
        }
    }

    private static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 ||
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||
                   b[0] == 0 ||
                   b[0] >= 224;
        }
        var bytes = address.GetAddressBytes();
        return address.IsIPv6LinkLocal ||
               address.IsIPv6SiteLocal ||
               (bytes.Length >= 2 && (bytes[0] & 0xFE) == 0xFC) ||
               address.IsIPv6Multicast;
    }

    private sealed record CachedWebPage(
        string Title,
        string Text,
        byte[] Raw,
        string ContentType,
        string SourceRevision);

    private static string ToText(string html)
    {
        var text = CommentRegex().Replace(html, " ");
        text = BoilerplateRegex().Replace(text, " ");
        text = TagRegex().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join("\n", lines).Trim();
    }

    [GeneratedRegex(@"(?is)<title[^>]*>(.*?)</title>")]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"(?s)<!--.*?-->")]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"(?is)<(script|style|noscript|nav|header|footer|aside)[^>]*>.*?</\1>")]
    private static partial Regex BoilerplateRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
}
