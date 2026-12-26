using System.Net;
using System.Text;
using Reactifact;
using Reactifact.WorkspacesExample;
using Workspaces = Reactifact.WorkspacesExample.WorkspacesExample;

namespace Reactifact.Tests;

public class WorkspacesAdminTests
{
    [Fact]
    public async Task Workspaces_Admin_Route_Requires_Basic_Auth_And_Sees_All_Scopes()
    {
        var shared = new InMemoryTraceStore();
        shared.Save(new RunTrace { Id = "run:r1", Flow = "research", Scope = "research", SessionId = "r" });
        shared.Save(new RunTrace { Id = "run:o1", Flow = "devops", Scope = "ops", SessionId = "o" });
        await using var web = Workspaces.BuildWebApplication(
            url: "http://127.0.0.1:0",
            provider: null,
            detectEnvironment: false,
            sharedTraceStore: shared,
            adminUser: "admin",
            adminPassword: "secret");
        await web.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        Assert.Contains("/admin/traces", await http.GetStringAsync("/"));
        var denied = await http.GetAsync("/admin/api/traces");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Contains("Basic", denied.Headers.WwwAuthenticate.ToString());

        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/api/traces");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:secret")));
        var allowed = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        using (var document = System.Text.Json.JsonDocument.Parse(await allowed.Content.ReadAsStringAsync()))
        {
            Assert.Equal(2, document.RootElement.GetArrayLength());
        }

        using var uiRequest = new HttpRequestMessage(HttpMethod.Get, "/admin/traces");
        uiRequest.Headers.Authorization = request.Headers.Authorization;
        using var ui = await http.SendAsync(uiRequest);
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
        Assert.Contains("/admin/api/ui/traces", await ui.Content.ReadAsStringAsync());

        using var wrongRequest = new HttpRequestMessage(HttpMethod.Get, "/admin/api/traces");
        wrongRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:wrong")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(wrongRequest)).StatusCode);
    }

    [Fact]
    public async Task Workspaces_Admin_Route_Is_Absent_Without_Credentials()
    {
        await using var web = Workspaces.BuildWebApplication(
            url: "http://127.0.0.1:0",
            provider: null,
            detectEnvironment: false,
            sharedTraceStore: new InMemoryTraceStore(),
            adminUser: "",
            adminPassword: "");
        await web.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/admin/api/traces")).StatusCode);
        Assert.DoesNotContain("/admin/traces", await http.GetStringAsync("/"));
    }

    [Fact]
    public void Workspaces_Admin_Normalizes_Postgres_Uris_And_Connection_Strings()
    {
        var fromUri = WorkspacesAdmin.NormalizePostgresConnectionString(
            "postgresql://alice:p%40ss@db.example:5544/reactifact_traces");
        Assert.Contains("Host=db.example", fromUri);
        Assert.Contains("Port=5544", fromUri);
        Assert.Contains("Username=alice", fromUri);
        Assert.Contains("Password=p@ss", fromUri);
        Assert.Contains("Database=reactifact_traces", fromUri);
        var raw = "Host=localhost;Port=5432;Username=postgres;Database=test";
        Assert.Equal(raw, WorkspacesAdmin.NormalizePostgresConnectionString(raw));
    }
}
