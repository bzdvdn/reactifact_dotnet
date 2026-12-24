using System.Net;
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
            _client = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(15) };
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
                using var response = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException($"HTTP GET {url} returned {(int)response.StatusCode}");
                }
                html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                raw = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                contentType = response.Content.Headers.ContentType?.MediaType ?? "";
                revision = response.Headers.ETag?.ToString()
                           ?? response.Content.Headers.LastModified?.ToString("R")
                           ?? "";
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
