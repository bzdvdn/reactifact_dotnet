using Amazon;
using Amazon.S3;
using Amazon.S3.Model;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.Cloud;

/// <summary>Fetches objects from one S3 bucket, using ETags as incremental fingerprints.</summary>
public sealed class S3Connector : IListingConnector, IDisposable
{
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly string[]? _extensions;
    private readonly IAmazonS3 _client;
    private readonly bool _ownsClient;

    /// <summary>Creates an S3 connector over an existing AWS SDK client.</summary>
    public S3Connector(
        string bucket,
        IAmazonS3 client,
        string prefix = "",
        string sourceId = "s3",
        IEnumerable<string>? extensions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucket);
        ArgumentNullException.ThrowIfNull(client);
        _bucket = bucket;
        _client = client;
        _ownsClient = false;
        _prefix = prefix;
        SourceId = sourceId;
        _extensions = extensions?.Select(extension => extension.ToLowerInvariant()).ToArray();
    }

    /// <summary>Creates an S3 connector with its own AWS SDK client.</summary>
    public S3Connector(
        string bucket,
        string prefix = "",
        string sourceId = "s3",
        IEnumerable<string>? extensions = null,
        string? regionName = null,
        string? endpointUrl = null,
        string? accessKey = null,
        string? secretKey = null,
        string? sessionToken = null)
        : this(bucket, CreateClient(regionName, endpointUrl, accessKey, secretKey, sessionToken), prefix, sourceId, extensions)
    {
        _ownsClient = true;
    }

    /// <inheritdoc />
    public string SourceId { get; }

    /// <summary>Disposes the owned AWS SDK client.</summary>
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
        try
        {
            var documents = new List<DocumentMeta>();
            string? continuation = null;
            do
            {
                var request = new ListObjectsV2Request
                {
                    BucketName = _bucket,
                    Prefix = _prefix,
                    ContinuationToken = continuation,
                };
                var response = await _client.ListObjectsV2Async(request, cancellationToken).ConfigureAwait(false);
                foreach (var item in response.S3Objects)
                {
                    if (!Wanted(item.Key))
                    {
                        continue;
                    }
                    var contentType = CloudContentTypes.ForUri(item.Key);
                    documents.Add(new DocumentMeta
                    {
                        Uri = item.Key,
                        StepId = item.Key,
                        Fingerprint = (item.ETag ?? "").Trim('"'),
                        ContentType = contentType,
                    });
                }
                continuation = response.IsTruncated == true ? response.NextContinuationToken : null;
            }
            while (!string.IsNullOrEmpty(continuation));
            return documents.OrderBy(document => document.Uri, StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is AmazonS3Exception or HttpRequestException or IOException)
        {
            throw new SourceException($"S3 listing failed for '{_bucket}': {ex.Message}", ex);
        }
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
            try
            {
                using var response = await _client.GetObjectAsync(new GetObjectRequest
                {
                    BucketName = _bucket,
                    Key = key,
                }, cancellationToken).ConfigureAwait(false);
                using var memory = new MemoryStream();
                await response.ResponseStream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
                result.Add(new RawDocument
                {
                    StepId = key,
                    Uri = key,
                    ContentType = string.IsNullOrWhiteSpace(response.Headers.ContentType)
                        ? CloudContentTypes.ForUri(key)
                        : response.Headers.ContentType,
                    Data = memory.ToArray(),
                    Metadata = new Dictionary<string, object?>
                    {
                        ["sourceUrl"] = $"s3://{_bucket}/{key}",
                        ["title"] = Path.GetFileNameWithoutExtension(key),
                    },
                });
            }
            catch (Exception ex) when (ex is AmazonS3Exception or HttpRequestException or IOException)
            {
                throw new SourceException($"S3 get_object failed for '{_bucket}'/'{key}': {ex.Message}", ex);
            }
        }
        return result;
    }

    private bool Wanted(string key) =>
        _extensions is not { Length: > 0 } ||
        _extensions.Any(extension => key.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    private static IAmazonS3 CreateClient(
        string? regionName,
        string? endpointUrl,
        string? accessKey,
        string? secretKey,
        string? sessionToken)
    {
        var config = new AmazonS3Config();
        if (!string.IsNullOrWhiteSpace(regionName))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(regionName);
        }
        if (!string.IsNullOrWhiteSpace(endpointUrl))
        {
            config.ServiceURL = endpointUrl;
            config.ForcePathStyle = true;
        }
        if (!string.IsNullOrWhiteSpace(accessKey) && !string.IsNullOrWhiteSpace(secretKey))
        {
            return new AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(accessKey, secretKey, sessionToken), config);
        }
        return new AmazonS3Client(config);
    }
}
