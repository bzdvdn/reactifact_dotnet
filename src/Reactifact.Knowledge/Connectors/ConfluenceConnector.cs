using System.Net;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reactifact.Knowledge;

/// <summary>Listing connector over Confluence spaces and/or explicit page ids.</summary>
public sealed partial class ConfluenceConnector : IListingConnector, IDisposable
{
    private const int PageSize = 100;
    private sealed record PageMeta(string Id, string Title, string Version, string SpaceKey, string SpaceName);

    private readonly string _baseUrl;
    private readonly string? _token;
    private readonly string[] _spaces;
    private readonly string[] _pageIds;
    private readonly string[] _allowedSpaces;
    private readonly string _mode;
    private readonly int _maxPages;
    private readonly ConfluenceChildrenMode _includeChildren;
    private readonly bool _strict;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly int _maxConcurrency;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly OutboundHttpPolicy _httpPolicy;

    /// <summary>Creates a Confluence connector.</summary>
    public ConfluenceConnector(
        string baseUrl,
        string? token = null,
        IEnumerable<string>? spaces = null,
        IEnumerable<string>? pageIds = null,
        IEnumerable<string>? allowedSpaces = null,
        string mode = "card",
        int maxPages = 1000,
        ConfluenceChildrenMode includeChildren = ConfluenceChildrenMode.Never,
        string sourceId = "confluence",
        IReadOnlyDictionary<string, string>? headers = null,
        TimeSpan? timeout = null,
        int maxConcurrency = 4,
        bool strict = true,
        HttpClient? client = null,
        OutboundHttpPolicy? httpPolicy = null)
    {
        _httpPolicy = httpPolicy ?? OutboundHttpPolicy.Default;
        _baseUrl = baseUrl.TrimEnd('/');
        OutboundHttpGuard.ValidateUri(_baseUrl, _httpPolicy, nameof(baseUrl));
        _spaces = (spaces ?? []).Where(space => !string.IsNullOrWhiteSpace(space)).ToArray();
        _pageIds = (pageIds ?? []).Select(id => id.Trim()).Where(id => id.Length > 0).ToArray();
        if (_spaces.Length == 0 && _pageIds.Length == 0)
        {
            throw new ConfigException("ConfluenceConnector needs spaces, pageIds, or both");
        }
        if (mode is not ("card" or "full"))
        {
            throw new ConfigException("mode must be 'card' or 'full'");
        }
        _allowedSpaces = allowedSpaces is null
            ? _spaces
            : allowedSpaces.Where(space => !string.IsNullOrWhiteSpace(space)).ToArray();
        _mode = mode;
        _maxPages = Math.Max(1, maxPages);
        _includeChildren = includeChildren;
        SourceId = sourceId;
        _strict = strict;
        _token = token;
        _headers = headers is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(headers, StringComparer.Ordinal);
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
        var pages = await PagesAsync(cancellationToken).ConfigureAwait(false);
        return pages.Select(page => new DocumentMeta
        {
            Uri = $"confluence://{page.Id}",
            StepId = page.Id,
            Fingerprint = page.Version,
            ContentType = _mode == "full" ? "text/html" : "text/markdown",
        }).OrderBy(document => document.Uri, StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default) =>
        FetchAsync(null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RawDocument>> FetchAsync(IReadOnlySet<string>? uris, CancellationToken cancellationToken = default)
    {
        if (uris is null)
        {
            uris = (await ListDocumentsAsync(cancellationToken).ConfigureAwait(false)).Select(document => document.Uri)
                .ToHashSet(StringComparer.Ordinal);
        }
        using var semaphore = new SemaphoreSlim(_maxConcurrency, _maxConcurrency);
        var tasks = uris.OrderBy(uri => uri, StringComparer.Ordinal).Select(async uri =>
        {
            var pageId = PageIdOf(uri);
            if (pageId is null)
            {
                return null;
            }
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await ReadPageAsync(pageId, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                semaphore.Release();
            }
        }).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(document => document is not null).Select(document => document!).ToArray();
    }

    private async Task<List<PageMeta>> PagesAsync(CancellationToken cancellationToken)
    {
        var pages = new Dictionary<string, PageMeta>(StringComparer.Ordinal);
        if (_spaces.Length > 0)
        {
            foreach (var page in await SpacePagesAsync(cancellationToken).ConfigureAwait(false))
            {
                if (AllowedSpace(page))
                {
                    pages[page.Id] = page;
                }
            }
        }
        foreach (var pageId in _pageIds)
        {
            var meta = await PageMetaAsync(pageId, cancellationToken).ConfigureAwait(false);
            if (meta is not null && AllowedSpace(meta))
            {
                pages[meta.Id] = meta;
            }
        }
        return pages.Values.OrderBy(page => page.Id, StringComparer.Ordinal).Take(_maxPages).ToList();
    }

    private async Task<List<PageMeta>> SpacePagesAsync(CancellationToken cancellationToken)
    {
        var pages = new List<PageMeta>();
        foreach (var space in _spaces)
        {
            var start = 0;
            while (pages.Count < _maxPages)
            {
                var limit = Math.Min(PageSize, _maxPages - pages.Count);
                try
                {
                    using var response = await RequestAsync(HttpMethod.Get,
                        $"{_baseUrl}/rest/api/content?spaceKey={Uri.EscapeDataString(space)}&type=page&status=current&start={start}&limit={limit}&expand=version,space",
                        cancellationToken).ConfigureAwait(false);
                    using var document = await JsonDocument.ParseAsync(
                        await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    var results = document.RootElement.ValueKind == JsonValueKind.Object &&
                                  document.RootElement.TryGetProperty("results", out var array) &&
                                  array.ValueKind == JsonValueKind.Array
                        ? array.EnumerateArray().ToArray()
                        : [];
                    foreach (var page in results)
                    {
                        if (page.ValueKind == JsonValueKind.Object)
                        {
                            var meta = ToPageMeta(page);
                            if (meta.Id.Length > 0)
                            {
                                pages.Add(meta);
                            }
                        }
                    }
                    if (results.Length < limit)
                    {
                        break;
                    }
                    start += results.Length;
                }
                catch (SourceException ex)
                {
                    if (_strict)
                    {
                        throw;
                    }
                    ReactifactLog.CreateLogger("Reactifact.Knowledge.Confluence")
                        .LogWarning(ex, "confluence listing failed for {Space}", space);
                    break;
                }
            }
        }
        return pages;
    }

    private async Task<PageMeta?> PageMetaAsync(string pageId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await RequestAsync(HttpMethod.Get,
                $"{_baseUrl}/rest/api/content/{Uri.EscapeDataString(pageId)}?expand=version,space",
                cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return document.RootElement.ValueKind == JsonValueKind.Object ? ToPageMeta(document.RootElement) : null;
        }
        catch (SourceException ex) when (!_strict || ex.Message.Contains("404", StringComparison.Ordinal))
        {
            if (ex.Message.Contains("404", StringComparison.Ordinal))
            {
                return null;
            }
            ReactifactLog.CreateLogger("Reactifact.Knowledge.Confluence")
                .LogWarning(ex, "confluence page metadata failed for {PageId}", pageId);
            return null;
        }
    }

    private async Task<RawDocument?> ReadPageAsync(string pageId, CancellationToken cancellationToken)
    {
        JsonElement root;
        try
        {
            using var response = await RequestAsync(HttpMethod.Get,
                $"{_baseUrl}/rest/api/content/{Uri.EscapeDataString(pageId)}?expand=body.storage,version,space",
                cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            root = document.RootElement.Clone();
        }
        catch (SourceException ex) when (ex.Message.Contains("404", StringComparison.Ordinal) || !_strict)
        {
            if (!ex.Message.Contains("404", StringComparison.Ordinal))
            {
                ReactifactLog.CreateLogger("Reactifact.Knowledge.Confluence")
                    .LogWarning(ex, "confluence page read failed for {PageId}", pageId);
            }
            return null;
        }
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var meta = ToPageMeta(root);
        if (!AllowedSpace(meta))
        {
            return null;
        }
        var storage = "";
        if (root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object &&
            body.TryGetProperty("storage", out var storageElement) && storageElement.ValueKind == JsonValueKind.Object &&
            storageElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
        {
            storage = value.GetString() ?? "";
        }
        var sourceUrl = $"{_baseUrl}/pages/viewpage.action?pageId={pageId}";
        var title = meta.Title.Length > 0 ? meta.Title : $"Confluence page {pageId}";
        var children = WantChildren(storage)
            ? await ChildrenAsync(pageId, cancellationToken).ConfigureAwait(false)
            : [];
        string content;
        string contentType;
        if (_mode == "full")
        {
            content = storage;
            if (children.Count > 0)
            {
                var items = string.Concat(children.Select(child =>
                    $"<li>{WebUtility.HtmlEncode(child.Title)} ({WebUtility.HtmlEncode(child.Id)})</li>"));
                content += $"<h2>Child pages</h2><ul>{items}</ul>";
            }
            contentType = "text/html";
        }
        else
        {
            content = Card(title, meta.SpaceName, storage, sourceUrl, children);
            contentType = "text/markdown";
        }
        return new RawDocument
        {
            StepId = pageId,
            Uri = $"confluence://{pageId}",
            ContentType = contentType,
            Data = Encoding.UTF8.GetBytes(content),
            Metadata = new Dictionary<string, object?>
            {
                ["id"] = meta.Id,
                ["title"] = title,
                ["version"] = meta.Version,
                ["spaceKey"] = meta.SpaceKey,
                ["spaceName"] = meta.SpaceName,
                ["documentId"] = $"confluence://{pageId}",
                ["sourceUrl"] = sourceUrl,
            },
        };
    }

    private async Task<List<PageMeta>> ChildrenAsync(string pageId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await RequestAsync(HttpMethod.Get,
                $"{_baseUrl}/rest/api/content/{Uri.EscapeDataString(pageId)}/child/page?limit=100&expand=version",
                cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("results", out var results) ||
                results.ValueKind != JsonValueKind.Array)
            {
                return [];
            }
            return results.EnumerateArray()
                .Where(page => page.ValueKind == JsonValueKind.Object)
                .Select(ToPageMeta)
                .Where(page => page.Id.Length > 0)
                .ToList();
        }
        catch (SourceException)
        {
            if (_strict)
            {
                throw;
            }
            return [];
        }
    }

    private bool WantChildren(string storage) => _includeChildren switch
    {
        ConfluenceChildrenMode.Always => true,
        ConfluenceChildrenMode.Never => false,
        _ => ChildrenMacro().IsMatch(storage),
    };

    private bool AllowedSpace(PageMeta page)
    {
        if (_allowedSpaces.Length == 0)
        {
            return true;
        }
        return _allowedSpaces.Any(space =>
            string.Equals(space, page.SpaceKey, StringComparison.Ordinal) ||
            string.Equals(space, page.SpaceName, StringComparison.Ordinal));
    }

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string url, CancellationToken cancellationToken)
    {
        OutboundHttpGuard.ValidateUri(url, _httpPolicy);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.ParseAdd("reactifact-knowledge/0.2");
        foreach (var pair in _headers)
        {
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
        if (!string.IsNullOrEmpty(_token))
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _token);
        }
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SourceException($"Confluence {method} {url} failed: {ex.Message}", ex);
        }
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new SourceException($"Confluence {method} {url} returned {status}");
        }
        return response;
    }

    private static PageMeta ToPageMeta(JsonElement page)
    {
        var id = page.TryGetProperty("id", out var idElement) ? idElement.ToString() : "";
        var title = page.TryGetProperty("title", out var titleElement) && titleElement.ValueKind == JsonValueKind.String
            ? titleElement.GetString() ?? ""
            : "";
        var version = "";
        if (page.TryGetProperty("version", out var versionElement) && versionElement.ValueKind == JsonValueKind.Object &&
            versionElement.TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number)
        {
            version = number.GetRawText();
        }
        var spaceKey = "";
        var spaceName = "";
        if (page.TryGetProperty("space", out var space) && space.ValueKind == JsonValueKind.Object)
        {
            if (space.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String)
            {
                spaceKey = key.GetString() ?? "";
            }
            if (space.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            {
                spaceName = name.GetString() ?? "";
            }
        }
        return new PageMeta(id, title, version, spaceKey, spaceName);
    }

    private static string? PageIdOf(string uri)
    {
        var value = uri.Trim();
        if (value.StartsWith("confluence://", StringComparison.OrdinalIgnoreCase))
        {
            value = value["confluence://".Length..].Trim('/');
        }
        else if (value.Contains("pageId=", StringComparison.Ordinal))
        {
            var match = NumericPageId().Match(value);
            if (!match.Success)
            {
                return null;
            }
            value = match.Groups[1].Value;
        }
        return NumericPageId().IsMatch(value) ? value : null;
    }

    private static string Card(string title, string spaceName, string rawHtml, string sourceUrl, IReadOnlyList<PageMeta> children)
    {
        var lines = new List<string> { $"# {title}", "" };
        if (spaceName.Length > 0)
        {
            lines.Add($"- Space: {spaceName}");
        }
        lines.Add($"- Source: {sourceUrl}");
        var headings = new List<string>();
        foreach (Match match in HeadingRegex().Matches(rawHtml))
        {
            var value = VisibleText(match.Groups[2].Value);
            if (value.Length > 0)
            {
                headings.Add(value);
            }
        }
        if (headings.Count > 0)
        {
            lines.Add("");
            lines.Add("## Sections");
            lines.AddRange(headings.Select(heading => $"- {heading}"));
        }
        var excerpt = VisibleText(rawHtml);
        if (excerpt.Length > 0)
        {
            lines.Add("");
            lines.Add("## Excerpt");
            lines.Add(excerpt.Length > 1600 ? excerpt[..1600] : excerpt);
        }
        if (children.Count > 0)
        {
            lines.Add("");
            lines.Add("## Child pages");
            lines.AddRange(children.Select(child => $"- {child.Title}"));
        }
        return string.Join("\n", lines).Trim();
    }

    private static string VisibleText(string rawHtml)
    {
        var withoutTags = TagRegex().Replace(NonContentRegex().Replace(rawHtml, " "), " ");
        return WhitespaceRegex().Replace(WebUtility.HtmlDecode(withoutTags), " ").Trim();
    }

    [GeneratedRegex(@"ac:name\s*=\s*[""'](?:children|pagetree)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChildrenMacro();

    [GeneratedRegex(@"^\d{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericPageId();

    [GeneratedRegex(@"<(script|style|noscript)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex NonContentRegex();

    [GeneratedRegex(@"<h([1-6])\b[^>]*>(.*?)</h\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
