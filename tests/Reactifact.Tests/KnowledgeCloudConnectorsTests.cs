using System.Net;
using System.Text;
using Reactifact.Knowledge;
using Reactifact.Knowledge.Cloud;

namespace Reactifact.Tests;

public class KnowledgeCloudConnectorsTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request));
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Text(string text, string type = "text/plain") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, type),
    };

    [Fact]
    public async Task Gcs_Connector_Pages_Lists_And_Downloads_Objects()
    {
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("pageToken=p2", StringComparison.Ordinal))
            {
                return Json("""
                    {"items":[{"name":"b.md","generation":"2","contentType":"text/markdown"}]}
                    """);
            }
            if (url.Contains("/storage/v1/b/bucket/o?", StringComparison.Ordinal))
            {
                Assert.Equal("Bearer token-1", request.Headers.Authorization!.ToString());
                return Json("""
                    {"items":[{"name":"a.md","generation":"1","contentType":"text/markdown"}],"nextPageToken":"p2"}
                    """);
            }
            if (url.Contains("/storage/v1/b/bucket/o/a.md?alt=media", StringComparison.Ordinal))
            {
                return Text("# A", "text/markdown");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var connector = new GcsConnector("bucket", prefix: "docs/", accessToken: "token-1", client: client);
        var metas = await connector.ListDocumentsAsync();
        Assert.Equal(["a.md", "b.md"], metas.Select(meta => meta.Uri).ToArray());
        Assert.Equal("1", metas[0].Fingerprint);
        var fetched = await connector.FetchAsync(new HashSet<string> { "a.md" });
        var document = Assert.Single(fetched);
        Assert.Equal("# A", Encoding.UTF8.GetString(document.Data));
        Assert.Equal("gs://bucket/a.md", document.Metadata["sourceUrl"]);
        Assert.Throws<ConfigException>(() => new GcsConnector("bucket", accessToken: "a", accessTokenEnv: "B"));
    }

    [Fact]
    public async Task Azure_Connector_Lists_Downloads_And_Signs_Requests()
    {
        var requests = new List<(string Url, string? Auth)>();
        var handler = new StubHandler(request =>
        {
            requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
            var url = request.RequestUri.ToString();
            if (url.Contains("restype=container", StringComparison.Ordinal) && url.Contains("comp=list", StringComparison.Ordinal))
            {
                return Text("""
                    <?xml version="1.0" encoding="utf-8"?>
                    <EnumerationResults>
                      <Blobs>
                        <Blob>
                          <Name>docs/a.md</Name>
                          <Properties><Content-Type>text/markdown</Content-Type><Etag>"etag-1"</Etag></Properties>
                        </Blob>
                        <Blob>
                          <Name>docs/ignore.bin</Name>
                          <Properties><Etag>"etag-2"</Etag></Properties>
                        </Blob>
                      </Blobs>
                      <NextMarker />
                    </EnumerationResults>
                    """, "application/xml");
            }
            if (url.Contains("/docs/a.md?", StringComparison.Ordinal))
            {
                return Text("# A", "text/markdown");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var connector = new AzureBlobConnector(
            "docs", prefix: "docs/", extensions: [".md"],
            accountUrl: "https://acct.blob.core.windows.net", sasToken: "sv=2021&sig=abc",
            client: client);
        var metas = await connector.ListDocumentsAsync();
        var meta = Assert.Single(metas);
        Assert.Equal("docs/a.md", meta.Uri);
        Assert.Equal("etag-1", meta.Fingerprint);
        Assert.Contains("sig=abc", requests[0].Url);
        var document = Assert.Single(await connector.FetchAsync(new HashSet<string> { "docs/a.md" }));
        Assert.Equal("# A", Encoding.UTF8.GetString(document.Data));
        Assert.Equal("azure://docs/docs/a.md", document.Metadata["sourceUrl"]);

        using var signed = new AzureBlobConnector(
            "docs",
            connectionString: "AccountName=acct;AccountKey=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("secret")) + ";BlobEndpoint=https://acct.blob.core.windows.net",
            client: client);
        await signed.ListDocumentsAsync();
        Assert.StartsWith("SharedKey acct:", requests[^1].Auth);
        Assert.Throws<ConfigException>(() => new AzureBlobConnector("docs"));
    }

    [Fact]
    public async Task S3_Connector_Lists_And_Fetches_Against_Local_Endpoint()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var prefix = $"http://127.0.0.1:{port}/";
        using var server = new HttpListener();
        server.Prefixes.Add(prefix);
        server.Start();
        var loop = Task.Run(async () =>
        {
            for (var count = 0; count < 2; count++)
            {
                var context = await server.GetContextAsync();
                var path = context.Request.Url!.AbsolutePath;
                if (context.Request.QueryString["list-type"] == "2")
                {
                    var xml = """
                        <?xml version="1.0" encoding="UTF-8"?>
                        <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">
                          <Name>bucket</Name><Prefix></Prefix><KeyCount>2</KeyCount><MaxKeys>1000</MaxKeys><IsTruncated>false</IsTruncated>
                          <Contents><Key>docs/a.md</Key><LastModified>2026-01-01T00:00:00.000Z</LastModified><ETag>"etag-a"</ETag><Size>3</Size><StorageClass>STANDARD</StorageClass></Contents>
                          <Contents><Key>docs/ignore.bin</Key><LastModified>2026-01-01T00:00:00.000Z</LastModified><ETag>"etag-b"</ETag><Size>3</Size><StorageClass>STANDARD</StorageClass></Contents>
                        </ListBucketResult>
                        """;
                    var bytes = Encoding.UTF8.GetBytes(xml);
                    context.Response.ContentType = "application/xml";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                }
                else if (path.EndsWith("/docs/a.md", StringComparison.Ordinal))
                {
                    var bytes = Encoding.UTF8.GetBytes("# A");
                    context.Response.ContentType = "text/markdown";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                }
                else
                {
                    context.Response.StatusCode = 404;
                }
                context.Response.Close();
            }
        });
        using var connector = new S3Connector(
            "bucket", prefix: "docs/", extensions: [".md"],
            regionName: "us-east-1", endpointUrl: prefix,
            accessKey: "test", secretKey: "test-secret");
        var metas = await connector.ListDocumentsAsync();
        var meta = Assert.Single(metas);
        Assert.Equal("docs/a.md", meta.Uri);
        Assert.Equal("etag-a", meta.Fingerprint);
        var document = Assert.Single(await connector.FetchAsync(new HashSet<string> { "docs/a.md" }));
        Assert.Equal("# A", Encoding.UTF8.GetString(document.Data));
        Assert.Equal("s3://bucket/docs/a.md", document.Metadata["sourceUrl"]);
        await loop.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
