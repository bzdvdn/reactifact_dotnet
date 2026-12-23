using System.Net;
using System.Text;
using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class KnowledgeConnectorsTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request));
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK, string? next = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (next is not null)
        {
            response.Headers.TryAddWithoutValidation("x-next-page", next);
        }
        return response;
    }

    [Fact]
    public async Task GitLab_Connector_Lists_Tree_Globs_Fetches_Raw_And_Sends_Token()
    {
        var requests = new List<(string Url, string? Token)>();
        var handler = new StubHandler(request =>
        {
            requests.Add((request.RequestUri!.ToString(), request.Headers.TryGetValues("PRIVATE-TOKEN", out var values) ? values.FirstOrDefault() : null));
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("/repository/tree", StringComparison.Ordinal))
            {
                return Json("""
                    [{"path":"docs/a.md","type":"blob","id":"sha-a"},
                     {"path":"docs/skip.md","type":"blob","id":"sha-skip"},
                     {"path":"src/code.cs","type":"blob","id":"sha-c"},
                     {"path":"docs","type":"tree","id":"tree"}]
                    """);
            }
            if (path.EndsWith("/files/docs%2Fa.md/raw", StringComparison.Ordinal) ||
                path.EndsWith("/files/docs/a.md/raw", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("# A\n\nhello", Encoding.UTF8) };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var connector = new GitLabConnector(
            project: "team/repo",
            apiBase: "https://gitlab.test/api/v4",
            token: "secret",
            globs: ["**/*.md"],
            excludeGlobs: ["**/skip.md"],
            client: client);
        var metas = await connector.ListDocumentsAsync();
        var meta = Assert.Single(metas);
        Assert.Equal("https://gitlab.test/team/repo/-/blob/main/docs/a.md", meta.Uri);
        Assert.Equal("sha-a", meta.Fingerprint);
        Assert.Equal("text/markdown", meta.ContentType);
        Assert.Equal("team/repo::docs/a.md", meta.StepId);
        Assert.All(requests, request => Assert.Equal("secret", request.Token));

        var fetched = await connector.FetchAsync(new HashSet<string> { meta.Uri });
        var document = Assert.Single(fetched);
        Assert.Contains("# A", Encoding.UTF8.GetString(document.Data));
        Assert.Equal("team/repo", document.Metadata["project"]);
        Assert.Equal("a", document.Metadata["title"]);
        Assert.Contains("?ref=main", requests[^1].Url);

        using var throwing = new GitLabConnector(
            project: "team/repo",
            client: new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError))));
        await Assert.ThrowsAsync<SourceException>(() => throwing.ListDocumentsAsync().AsTask());
        Assert.Throws<ConfigException>(() => new GitLabConnector());
    }

    [Fact]
    public async Task GitLab_Group_Connector_Follows_Next_Page_And_Project_Globs()
    {
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("/groups/team/projects", StringComparison.Ordinal))
            {
                if (url.Contains("&page=1", StringComparison.Ordinal))
                {
                    return Json("""
                        [{"path_with_namespace":"team/docs"},{"path_with_namespace":"team/ignore"}]
                        """, next: "2");
                }
                return Json("""
                    [{"path_with_namespace":"team/api"}]
                    """);
            }
            if (url.Contains("/repository/tree", StringComparison.Ordinal))
            {
                return Json("""
                    [{"path":"README.md","type":"blob","id":"r1"}]
                    """);
            }
            if (url.Contains("/repository/files/README.md/raw", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("# Readme", Encoding.UTF8) };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var connector = new GitLabConnector(
            group: "team",
            projectIncludeGlobs: ["team/*"],
            projectExcludeGlobs: ["team/ignore"],
            client: client);
        var metas = await connector.ListDocumentsAsync();
        Assert.Equal(2, metas.Count);
        Assert.Equal(["team/api::README.md", "team/docs::README.md"],
            metas.Select(meta => meta.StepId).OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Confluence_Connector_Builds_Card_And_Full_Pages_With_Children()
    {
        var storage = """
            <h1>Deploy</h1><p>Release steps &amp; notes.</p>
            <ac:structured-macro ac:name="children"/>
            """;
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("/rest/api/content?", StringComparison.Ordinal))
            {
                return Json("""
                    {"results":[{"id":"42","title":"Deploy","version":{"number":3},"space":{"key":"ENG","name":"Engineering"}}]}
                    """);
            }
            if (url.Contains("/rest/api/content/42?", StringComparison.Ordinal))
            {
                return Json(new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = "42",
                    ["title"] = "Deploy",
                    ["version"] = new System.Text.Json.Nodes.JsonObject { ["number"] = 3 },
                    ["space"] = new System.Text.Json.Nodes.JsonObject { ["key"] = "ENG", ["name"] = "Engineering" },
                    ["body"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["storage"] = new System.Text.Json.Nodes.JsonObject { ["value"] = storage },
                    },
                }.ToJsonString());
            }
            if (url.Contains("/rest/api/content/42/child/page", StringComparison.Ordinal))
            {
                return Json("""
                    {"results":[{"id":"43","title":"Child page"}]}
                    """);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var connector = new ConfluenceConnector(
            "https://wiki.test",
            token: "tok",
            spaces: ["ENG"],
            includeChildren: ConfluenceChildrenMode.Auto,
            client: client);
        var metas = await connector.ListDocumentsAsync();
        var meta = Assert.Single(metas);
        Assert.Equal("confluence://42", meta.Uri);
        Assert.Equal("3", meta.Fingerprint);
        Assert.Equal("text/markdown", meta.ContentType);
        var fetched = await connector.FetchAsync();
        var document = Assert.Single(fetched);
        var markdown = Encoding.UTF8.GetString(document.Data);
        Assert.StartsWith("# Deploy", markdown);
        Assert.Contains("- Space: Engineering", markdown);
        Assert.Contains("- Source: https://wiki.test/pages/viewpage.action?pageId=42", markdown);
        Assert.Contains("- Deploy", markdown);
        Assert.Contains("## Excerpt", markdown);
        Assert.Contains("Release steps & notes.", markdown);
        Assert.Contains("## Child pages", markdown);
        Assert.Contains("- Child page", markdown);
        Assert.Equal("Deploy", document.Metadata["title"]);

        using var full = new ConfluenceConnector(
            "https://wiki.test",
            pageIds: ["42"],
            mode: "full",
            includeChildren: ConfluenceChildrenMode.Always,
            client: client);
        var fullDocument = Assert.Single(await full.FetchAsync());
        Assert.Equal("text/html", fullDocument.ContentType);
        var html = Encoding.UTF8.GetString(fullDocument.Data);
        Assert.Contains("<h1>Deploy</h1>", html);
        Assert.Contains("<h2>Child pages</h2>", html);
        Assert.Contains("Child page (43)", html);

        using var missing = new ConfluenceConnector(
            "https://wiki.test",
            pageIds: ["999"],
            client: client);
        Assert.Empty(await missing.FetchAsync(new HashSet<string> { "confluence://999" }));
        Assert.Throws<ConfigException>(() => new ConfluenceConnector("https://wiki.test"));
        Assert.Throws<ConfigException>(() => new ConfluenceConnector("https://wiki.test", spaces: ["ENG"], mode: "bad"));
    }
}
