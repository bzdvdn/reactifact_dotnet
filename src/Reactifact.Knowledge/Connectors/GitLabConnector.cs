using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reactifact.Knowledge;

/// <summary>
/// Listing connector over one GitLab project or a whole group subtree.
/// Uses the GitLab REST API with blob SHAs as incremental fingerprints and
/// reads raw file content at the configured ref without a local mirror.
/// </summary>
public sealed partial class GitLabConnector : IListingConnector, IDisposable
{
    private const int PageSize = 100;
    private sealed record Entry(string Project, string Path, string Uri, string Fingerprint, DateTimeOffset? UpdatedAt);
    private readonly string? _project;
    private readonly string? _group;
    private readonly string _apiBase;
    private readonly string _ref;
    private readonly string _path;
    private readonly string _webUrl;
    private readonly string? _token;
    private readonly IReadOnlyList<string> _extensions;
    private readonly bool _includeLastCommit;
    private readonly IReadOnlyList<string>? _globs;
    private readonly IReadOnlyList<string>? _excludeGlobs;
    private readonly IReadOnlyList<string>? _projectIncludeGlobs;
    private readonly IReadOnlyList<string>? _projectExcludeGlobs;
    private readonly HashSet<string> _excludeNames;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly int _maxConcurrency;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly OutboundHttpPolicy _httpPolicy;
    private IReadOnlyList<DocumentMeta>? _listed;
    private Dictionary<string, Entry> _entriesByUri = new(StringComparer.Ordinal);

    /// <summary>Creates a GitLab connector.</summary>
    public GitLabConnector(
        string? project = null,
        string? group = null,
        string apiBase = "https://gitlab.com/api/v4",
        string @ref = "main",
        string path = "",
        string? token = null,
        string? sourceId = null,
        IEnumerable<string>? extensions = null,
        bool includeLastCommit = false,
        IEnumerable<string>? globs = null,
        IEnumerable<string>? excludeGlobs = null,
        IEnumerable<string>? projectIncludeGlobs = null,
        IEnumerable<string>? projectExcludeGlobs = null,
        IEnumerable<string>? excludeNames = null,
        IReadOnlyDictionary<string, string>? headers = null,
        TimeSpan? timeout = null,
        int maxConcurrency = 8,
        HttpClient? client = null,
        string? webUrl = null,
        OutboundHttpPolicy? httpPolicy = null)
    {
        _httpPolicy = httpPolicy ?? OutboundHttpPolicy.Default;
        if (string.IsNullOrWhiteSpace(project) && string.IsNullOrWhiteSpace(group))
        {
            throw new ConfigException("GitLabConnector needs project or group");
        }
        _project = string.IsNullOrWhiteSpace(project) ? null : project.Trim();
        _group = string.IsNullOrWhiteSpace(group) ? null : group.Trim('/');
        _apiBase = apiBase.TrimEnd('/');
        OutboundHttpGuard.ValidateUri(_apiBase, _httpPolicy, nameof(apiBase));
        _ref = @ref;
        _path = path.Trim('/');
        SourceId = string.IsNullOrWhiteSpace(sourceId) ? $"gitlab:{_project ?? _group}" : sourceId;
        _token = token;
        _extensions = (extensions ?? [".md", ".txt"]).Select(extension => extension.ToLowerInvariant()).ToArray();
        _includeLastCommit = includeLastCommit;
        _globs = globs?.ToArray();
        _excludeGlobs = excludeGlobs?.ToArray();
        _projectIncludeGlobs = projectIncludeGlobs?.ToArray();
        _projectExcludeGlobs = projectExcludeGlobs?.ToArray();
        _excludeNames = new HashSet<string>((excludeNames ?? []).Select(name => name.ToLowerInvariant()), StringComparer.Ordinal);
        _headers = headers is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(headers, StringComparer.Ordinal);
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _webUrl = (webUrl ?? WebRoot(_apiBase)).TrimEnd('/');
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
        if (_listed is not null)
        {
            return _listed;
        }
        var entries = await EntriesAsync(cancellationToken).ConfigureAwait(false);
        _entriesByUri = entries.ToDictionary(entry => entry.Uri, StringComparer.Ordinal);
        _listed = entries.Select(entry => new DocumentMeta
        {
            Uri = entry.Uri,
            StepId = $"{entry.Project}::{entry.Path}",
            Fingerprint = entry.Fingerprint,
            ContentType = ContentTypes.ForUri(entry.Path),
            UpdatedAt = entry.UpdatedAt,
        }).ToArray();
        return _listed;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default) =>
        FetchAsync(null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RawDocument>> FetchAsync(IReadOnlySet<string>? uris, CancellationToken cancellationToken = default)
    {
        if (_listed is null)
        {
            await ListDocumentsAsync(cancellationToken).ConfigureAwait(false);
        }
        var selected = uris is null
            ? _entriesByUri.Values.ToArray()
            : uris.OrderBy(uri => uri, StringComparer.Ordinal)
                .Where(_entriesByUri.ContainsKey)
                .Select(uri => _entriesByUri[uri])
                .ToArray();
        using var semaphore = new SemaphoreSlim(_maxConcurrency, _maxConcurrency);
        var tasks = selected.Select(async entry =>
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await FetchFileAsync(entry, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                semaphore.Release();
            }
        }).ToArray();
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<List<string>> ProjectsAsync(CancellationToken cancellationToken)
    {
        if (_project is not null)
        {
            return [_project];
        }
        var projects = new List<string>();
        var page = 1;
        while (true)
        {
            using var response = await RequestAsync(HttpMethod.Get,
                $"{_apiBase}/groups/{Segment(_group!)}/projects?per_page={PageSize}&page={page}",
                cancellationToken).ConfigureAwait(false);
            var payload = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            if (payload.ValueKind != JsonValueKind.Array)
            {
                throw new SourceException("GitLab group projects response is not a JSON array");
            }
            var batch = payload.EnumerateArray()
                .Select(item => item.ValueKind == JsonValueKind.Object &&
                                item.TryGetProperty("path_with_namespace", out var value) &&
                                value.ValueKind == JsonValueKind.String ? value.GetString() : null)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!)
                .ToArray();
            projects.AddRange(batch.Where(ProjectWanted));
            if (TryNextPage(response, payload.GetArrayLength(), out page))
            {
                continue;
            }
            break;
        }
        return projects;
    }

    private async Task<List<Entry>> EntriesAsync(CancellationToken cancellationToken)
    {
        var entries = new List<Entry>();
        foreach (var project in await ProjectsAsync(cancellationToken).ConfigureAwait(false))
        {
            var tree = _includeLastCommit
                ? await TreeWithLastCommitAsync(project, cancellationToken).ConfigureAwait(false)
                : (await TreeAsync(project, cancellationToken).ConfigureAwait(false))
                    .Select(item => (Item: item, UpdatedAt: (DateTimeOffset?)null)).ToList();
            foreach (var (item, updatedAt) in tree)
            {
                if (!item.TryGetProperty("path", out var pathElement) || pathElement.GetString() is not { Length: > 0 } path)
                {
                    continue;
                }
                var fingerprint = item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    ? id.GetString() ?? path
                    : item.TryGetProperty("checksum", out var checksum) && checksum.ValueKind == JsonValueKind.String
                        ? checksum.GetString() ?? path
                        : path;
                entries.Add(new Entry(project, path, UriFor(project, path), fingerprint, updatedAt));
            }
        }
        return entries.OrderBy(entry => entry.Uri, StringComparer.Ordinal).ToList();
    }

    private async Task<List<JsonElement>> TreeAsync(string project, CancellationToken cancellationToken)
    {
        var items = new List<JsonElement>();
        var page = 1;
        while (true)
        {
            var query = $"ref={Uri.EscapeDataString(_ref)}&recursive=true&per_page={PageSize}&page={page}";
            if (_path.Length > 0)
            {
                query += "&path=" + Uri.EscapeDataString(_path);
            }
            using var response = await RequestAsync(HttpMethod.Get,
                $"{_apiBase}/projects/{Segment(project)}/repository/tree?{query}", cancellationToken).ConfigureAwait(false);
            var payload = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            if (payload.ValueKind != JsonValueKind.Array)
            {
                throw new SourceException("GitLab tree response is not a JSON array");
            }
            foreach (var item in payload.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("type", out var type) && type.GetString() == "blob" &&
                    item.TryGetProperty("path", out var path) && path.GetString() is { } value &&
                    Wanted(value))
                {
                    items.Add(item.Clone());
                }
            }
            if (!TryNextPage(response, payload.GetArrayLength(), out page))
            {
                break;
            }
        }
        return items;
    }

    private async Task<List<(JsonElement Item, DateTimeOffset? UpdatedAt)>> TreeWithLastCommitAsync(
        string project, CancellationToken cancellationToken)
    {
        var found = new List<(JsonElement, DateTimeOffset?)>();
        var queue = new Queue<string>();
        queue.Enqueue(_path);
        while (queue.Count > 0)
        {
            var directory = queue.Dequeue();
            var page = 1;
            while (true)
            {
                var query = $"ref={Uri.EscapeDataString(_ref)}&per_page={PageSize}&page={page}&with_last_commit=true";
                if (directory.Length > 0)
                {
                    query += "&path=" + Uri.EscapeDataString(directory);
                }
                using var response = await RequestAsync(HttpMethod.Get,
                    $"{_apiBase}/projects/{Segment(project)}/repository/tree?{query}", cancellationToken).ConfigureAwait(false);
                var payload = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
                if (payload.ValueKind != JsonValueKind.Array)
                {
                    throw new SourceException("GitLab tree response is not a JSON array");
                }
                foreach (var item in payload.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    var path = item.TryGetProperty("path", out var pathValue) ? pathValue.GetString() ?? "" : "";
                    var type = item.TryGetProperty("type", out var typeValue) ? typeValue.GetString() : "";
                    if (type == "tree")
                    {
                        queue.Enqueue(path);
                    }
                    else if (type == "blob" && Wanted(path))
                    {
                        found.Add((item.Clone(), ParseLastCommit(item)));
                    }
                }
                if (!TryNextPage(response, payload.GetArrayLength(), out page))
                {
                    break;
                }
            }
        }
        return found;
    }

    private async Task<RawDocument> FetchFileAsync(Entry entry, CancellationToken cancellationToken)
    {
        using var response = await RequestAsync(HttpMethod.Get,
            $"{_apiBase}/projects/{Segment(entry.Project)}/repository/files/{Uri.EscapeDataString(entry.Path)}/raw?ref={Uri.EscapeDataString(_ref)}",
            cancellationToken).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var metadata = new Dictionary<string, object?>
        {
            ["sourceUrl"] = entry.Uri,
            ["project"] = entry.Project,
            ["path"] = entry.Path,
            ["title"] = Path.GetFileNameWithoutExtension(entry.Path),
        };
        if (entry.UpdatedAt is { } updated)
        {
            metadata["updated_at"] = updated.ToString("O", CultureInfo.InvariantCulture);
            metadata["last_commit_date"] = updated.ToString("O", CultureInfo.InvariantCulture);
        }
        return new RawDocument
        {
            StepId = $"{entry.Project}::{entry.Path}",
            Uri = entry.Uri,
            ContentType = ContentTypes.ForUri(entry.Path),
            Data = data,
            Metadata = metadata,
        };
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
            request.Headers.TryAddWithoutValidation("PRIVATE-TOKEN", _token);
        }
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SourceException($"GitLab {method} {url} failed: {ex.Message}", ex);
        }
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new SourceException($"GitLab {method} {url} returned {status}");
        }
        return response;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    private static bool TryNextPage(HttpResponseMessage response, int count, out int nextPage)
    {
        nextPage = 0;
        if (response.Headers.TryGetValues("x-next-page", out var values))
        {
            var raw = values.FirstOrDefault()?.Trim();
            if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            {
                nextPage = parsed;
                return true;
            }
        }
        nextPage = 0;
        _ = count;
        return false;
    }

    private static DateTimeOffset? ParseLastCommit(JsonElement item)
    {
        if (!item.TryGetProperty("last_commit", out var commit) || commit.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        foreach (var key in new[] { "committed_date", "created_at" })
        {
            if (commit.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private bool ProjectWanted(string project)
    {
        if (_projectIncludeGlobs is { Count: > 0 } && !MatchesAny(project, _projectIncludeGlobs))
        {
            return false;
        }
        return _projectExcludeGlobs is not { Count: > 0 } || !MatchesAny(project, _projectExcludeGlobs);
    }

    private bool Wanted(string path)
    {
        if (_excludeNames.Count > 0 && _excludeNames.Contains(Path.GetFileName(path).ToLowerInvariant()))
        {
            return false;
        }
        if (_globs is { Count: > 0 })
        {
            return MatchesAny(path, _globs) &&
                   !(_excludeGlobs is { Count: > 0 } && MatchesAny(path, _excludeGlobs));
        }
        if (_excludeGlobs is { Count: > 0 } && MatchesAny(path, _excludeGlobs))
        {
            return false;
        }
        return _extensions.Count == 0 || _extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesAny(string path, IReadOnlyList<string> globs)
    {
        foreach (var glob in globs)
        {
            var pattern = "^" + Regex.Escape(glob)
                .Replace("\\*\\*", ".*", StringComparison.Ordinal)
                .Replace("\\*", ".*", StringComparison.Ordinal)
                .Replace("\\?", ".", StringComparison.Ordinal) + "$";
            if (Regex.IsMatch(path, pattern, RegexOptions.CultureInvariant) ||
                Regex.IsMatch("/" + path, pattern, RegexOptions.CultureInvariant))
            {
                return true;
            }
        }
        return false;
    }

    private string UriFor(string project, string path) => $"{_webUrl}/{project}/-/blob/{_ref}/{path}";

    private static string Segment(string value) => Uri.EscapeDataString(value);

    private static string WebRoot(string apiBase)
    {
        if (Uri.TryCreate(apiBase, UriKind.Absolute, out var parsed) &&
            !string.IsNullOrEmpty(parsed.Scheme) && !string.IsNullOrEmpty(parsed.Authority))
        {
            return $"{parsed.Scheme}://{parsed.Authority}";
        }
        return "https://gitlab.com";
    }
}
