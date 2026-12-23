using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.Cloud;

/// <summary>Fetches blobs from one Azure Blob Storage container using REST with SAS, bearer token or account key.</summary>
public sealed partial class AzureBlobConnector : IListingConnector, IDisposable
{
    private readonly string _container;
    private readonly string _prefix;
    private readonly string _baseUrl;
    private readonly string? _sasToken;
    private readonly string? _bearerToken;
    private readonly string? _accountName;
    private readonly string? _accountKey;
    private readonly string[]? _extensions;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    /// <summary>Creates an Azure Blob Storage connector.</summary>
    public AzureBlobConnector(
        string container,
        string prefix = "",
        string sourceId = "azure",
        IEnumerable<string>? extensions = null,
        string? connectionString = null,
        string? accountUrl = null,
        string? sasToken = null,
        string? bearerToken = null,
        TimeSpan? timeout = null,
        HttpClient? client = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        _container = container;
        _prefix = prefix;
        SourceId = sourceId;
        _extensions = extensions?.Select(extension => extension.ToLowerInvariant()).ToArray();
        _sasToken = string.IsNullOrWhiteSpace(sasToken) ? null : sasToken.TrimStart('?');
        _bearerToken = bearerToken;
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var settings = ParseConnectionString(connectionString);
            if (settings.TryGetValue("AccountName", out var name))
            {
                _accountName = name;
            }
            if (settings.TryGetValue("AccountKey", out var key))
            {
                _accountKey = key;
            }
            if (settings.TryGetValue("SharedAccessSignature", out var sharedSas))
            {
                _sasToken = sharedSas.TrimStart('?');
            }
            var endpoint = settings.TryGetValue("BlobEndpoint", out var blobEndpoint)
                ? blobEndpoint
                : _accountName is null
                    ? null
                    : $"https://{_accountName}.blob.core.windows.net";
            _baseUrl = endpoint?.TrimEnd('/') ?? "https://blob.core.windows.net";
        }
        else if (!string.IsNullOrWhiteSpace(accountUrl))
        {
            _baseUrl = accountUrl.TrimEnd('/');
        }
        else
        {
            throw new ConfigException("AzureBlobConnector needs connectionString, accountUrl or client");
        }
        _baseUrl += "/" + Uri.EscapeDataString(container);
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
        string? marker = null;
        do
        {
            var query = $"restype=container&comp=list&prefix={Uri.EscapeDataString(_prefix)}";
            if (!string.IsNullOrEmpty(marker))
            {
                query += "&marker=" + Uri.EscapeDataString(marker);
            }
            using var response = await SendAsync(HttpMethod.Get, query, null, cancellationToken).ConfigureAwait(false);
            var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var root = XDocument.Parse(xml).Root ?? throw new SourceException("Azure list response has no root element");
            foreach (var blob in root.Descendants().Where(element => element.Name.LocalName == "Blob"))
            {
                var name = ChildValue(blob, "Name");
                if (name.Length == 0 || !Wanted(name))
                {
                    continue;
                }
                var properties = blob.Descendants().FirstOrDefault(element => element.Name.LocalName == "Properties");
                var etag = properties is null ? "" : ChildValue(properties, "Etag").Trim('"');
                var contentType = properties is null ? "" : ChildValue(properties, "Content-Type");
                documents.Add(new DocumentMeta
                {
                    Uri = name,
                    StepId = name,
                    Fingerprint = etag,
                    ContentType = string.IsNullOrWhiteSpace(contentType) ? CloudContentTypes.ForUri(name) : contentType,
                });
            }
            marker = root.Descendants().FirstOrDefault(element => element.Name.LocalName == "NextMarker")?.Value;
        }
        while (!string.IsNullOrEmpty(marker));
        return documents.OrderBy(document => document.Uri, StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RawDocument>> FetchAsync(CancellationToken cancellationToken = default) =>
        FetchAsync(null, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RawDocument>> FetchAsync(IReadOnlySet<string>? uris, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> names = uris is null
            ? (await ListDocumentsAsync(cancellationToken).ConfigureAwait(false)).Select(document => document.Uri).ToArray()
            : uris.OrderBy(uri => uri, StringComparer.Ordinal).ToArray();
        var result = new List<RawDocument>(names.Count);
        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var response = await SendAsync(HttpMethod.Get, null, name, cancellationToken).ConfigureAwait(false);
            var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType?.MediaType;
            result.Add(new RawDocument
            {
                StepId = name,
                Uri = name,
                ContentType = string.IsNullOrWhiteSpace(contentType) ? CloudContentTypes.ForUri(name) : contentType,
                Data = data,
                Metadata = new Dictionary<string, object?>
                {
                    ["sourceUrl"] = $"azure://{_container}/{name}",
                    ["title"] = Path.GetFileNameWithoutExtension(name),
                },
            });
        }
        return result;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string? query, string? blobName, CancellationToken cancellationToken)
    {
        var url = _baseUrl;
        var resourcePath = $"/{_container}";
        if (!string.IsNullOrEmpty(blobName))
        {
            var encoded = string.Join("/", blobName.Split('/').Select(Uri.EscapeDataString));
            url += "/" + encoded;
            resourcePath += "/" + encoded;
        }
        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(query))
        {
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=');
                var key = separator >= 0 ? pair[..separator] : pair;
                var value = separator >= 0 ? pair[(separator + 1)..] : "";
                parameters[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
            }
        }
        if (_sasToken is not null)
        {
            foreach (var pair in _sasToken.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=');
                var key = separator >= 0 ? pair[..separator] : pair;
                var value = separator >= 0 ? pair[(separator + 1)..] : "";
                parameters[key] = value;
            }
        }
        if (parameters.Count > 0)
        {
            url += "?" + string.Join("&", parameters.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        }
        using var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.ParseAdd("reactifact-knowledge/0.2");
        var now = DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture);
        request.Headers.TryAddWithoutValidation("x-ms-date", now);
        request.Headers.TryAddWithoutValidation("x-ms-version", "2021-12-02");
        if (!string.IsNullOrEmpty(_bearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bearerToken);
        }
        else if (!string.IsNullOrEmpty(_accountKey) && !string.IsNullOrEmpty(_accountName))
        {
            var stringToSign = BuildStringToSign(method.Method, resourcePath, parameters, now);
            using var hmac = new HMACSHA256(Convert.FromBase64String(_accountKey));
            var signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));
            request.Headers.TryAddWithoutValidation("Authorization", $"SharedKey {_accountName}:{signature}");
        }
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SourceException($"Azure {method} {url} failed: {ex.Message}", ex);
        }
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new SourceException($"Azure {method} {url} returned {status}");
        }
        return response;
    }

    private string BuildStringToSign(string method, string resourcePath, SortedDictionary<string, string> parameters, string now)
    {
        var builder = new StringBuilder();
        builder.Append(method).Append('\n');
        builder.Append('\n').Append('\n').Append('\n').Append('\n').Append('\n');
        builder.Append('\n').Append('\n').Append('\n').Append('\n').Append('\n').Append('\n');
        builder.Append("x-ms-date:").Append(now).Append('\n');
        builder.Append("x-ms-version:").Append("2021-12-02").Append('\n');
        builder.Append('/').Append(_accountName).Append(resourcePath);
        foreach (var pair in parameters)
        {
            builder.Append('\n').Append(pair.Key.ToLowerInvariant()).Append(':').Append(pair.Value);
        }
        return builder.ToString();
    }

    private static Dictionary<string, string> ParseConnectionString(string connectionString)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator > 0)
            {
                values[part[..separator].Trim()] = part[(separator + 1)..].Trim();
            }
        }
        return values;
    }

    private static string ChildValue(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value ?? "";

    private bool Wanted(string key) =>
        _extensions is not { Length: > 0 } ||
        _extensions.Any(extension => key.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
}
