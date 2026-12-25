using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reactifact;
using Reactifact.AspNetCore;
using Reactifact.Sqlite;

namespace Reactifact.Tests;

public class OwnershipTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = Request.Headers["X-Test-User"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(user))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private static Flow BuildFlow()
    {
        var flow = new Flow("ownership");
        var seed = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(seed).Text.ToUpperInvariant()),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    private static Application BuildApp(ITraceStore? traceStore = null) =>
        BuildFlow().BuildApplication(new RunConfig
        {
            Traces = traceStore is not null,
            TraceStore = traceStore,
        });

    [Fact]
    public async Task Chat_Enforces_Owner_And_Claims_Legacy_Sessions()
    {
        var chat = new Chat(BuildApp(), new ChatConfig
        {
            Store = new InMemorySessionStore(),
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });

        var first = await chat.InvokeAsync("hello", "s1", "alice");
        Assert.Equal("HELLO", first.Reply);
        await Assert.ThrowsAsync<SessionAccessDeniedException>(() =>
            chat.InvokeAsync("hijack", "s1", "bob"));
        await Assert.ThrowsAsync<SessionAccessDeniedException>(() =>
            chat.HistoryAsync("s1", "bob"));
        await Assert.ThrowsAsync<SessionAccessDeniedException>(() =>
            chat.DeleteSessionAsync("s1", "bob"));
        Assert.NotNull(await chat.HistoryAsync("s1", "alice"));

        var legacy = await chat.InvokeAsync("legacy", "legacy-1");
        Assert.Equal("LEGACY", legacy.Reply);
        var claimed = await chat.InvokeAsync("follow", "legacy-1", "alice");
        Assert.Equal("FOLLOW", claimed.Reply);
        await Assert.ThrowsAsync<SessionAccessDeniedException>(() =>
            chat.HistoryAsync("legacy-1"));
        await chat.HistoryAsync("legacy-1", "alice");
        Assert.True(await chat.DeleteSessionAsync("s1", "alice"));
    }

    [Fact]
    public async Task Chat_Propagates_Owner_To_Run_Trace()
    {
        var traces = new InMemoryTraceStore();
        var chat = new Chat(BuildApp(traces), new ChatConfig
        {
            Store = new InMemorySessionStore(),
            SeedFactory = (message, _) => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });

        await chat.InvokeAsync("hello", "owned-trace", "alice");

        var trace = Assert.Single(traces.List());
        Assert.Equal("alice", trace.OwnerId);
        Assert.Equal("owned-trace", trace.SessionId);
    }

    [Fact]
    public async Task Store_Ownership_Is_Persisted_For_Builtins()
    {
        var (context, _) = (new Context(), 0);
        context.Create(new Prompt("owner"), "seed");

        var memory = new InMemorySessionStore();
        var (saved, _) = await memory.TrySaveAsync("m", context, null);
        Assert.True(saved);
        Assert.True(await memory.TryClaimOwnerAsync("m", "alice"));
        Assert.Equal("alice", await memory.GetOwnerAsync("m"));
        Assert.False(await memory.TryClaimOwnerAsync("m", "bob"));
        Assert.True(await memory.TryClaimOwnerAsync("m", "alice"));

        var directory = Path.Combine(Path.GetTempPath(), "reactifact-owner-file-" + Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "sessions.db");
        try
        {
            var files = new FileSessionStore(directory);
            await files.SaveAsync("f", context);
            Assert.True(await files.TryClaimOwnerAsync("f", "alice"));
            Assert.Equal("alice", await files.GetOwnerAsync("f"));
            Assert.False(await files.TryClaimOwnerAsync("f", "bob"));
            await files.DeleteAsync("f");
            Assert.Null(await files.GetOwnerAsync("f"));

            var sqlite = new SqliteSessionStore(database);
            Assert.True((await sqlite.TrySaveAsync("s", context, null)).Saved);
            Assert.True(await sqlite.TryClaimOwnerAsync("s", "alice"));
            Assert.Equal("alice", await sqlite.GetOwnerAsync("s"));
            Assert.False(await sqlite.TryClaimOwnerAsync("s", "bob"));
            await sqlite.DeleteAsync("s");
            Assert.Null(await sqlite.GetOwnerAsync("s"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Http_Chat_Is_Isolated_Per_Authenticated_Owner()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        await using var web = builder.Build();
        web.MapReactifactChat(BuildApp(), new ReactifactChatOptions
        {
            Store = new InMemorySessionStore(),
            SeedFactory = message => new Prompt(message),
            ReplyFactory = result => result.Require<Answer>().Data.Text,
        });
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        using var anonymous = new HttpRequestMessage(HttpMethod.Post, "/chat")
        {
            Content = Json("{\"sessionId\":\"s1\",\"message\":\"hi\"}"),
        };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(anonymous)).StatusCode);

        using var aliceRequest = new HttpRequestMessage(HttpMethod.Post, "/chat")
        {
            Content = Json("{\"sessionId\":\"s1\",\"message\":\"hi\"}"),
        };
        aliceRequest.Headers.Add("X-Test-User", "alice");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(aliceRequest)).StatusCode);

        using var bobRequest = new HttpRequestMessage(HttpMethod.Post, "/chat")
        {
            Content = Json("{\"sessionId\":\"s1\",\"message\":\"hijack\"}"),
        };
        bobRequest.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bobRequest)).StatusCode);

        using var bobHistory = new HttpRequestMessage(HttpMethod.Get, "/api/runs/s1");
        bobHistory.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bobHistory)).StatusCode);

        using var bobDelete = new HttpRequestMessage(HttpMethod.Delete, "/api/runs/s1");
        bobDelete.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bobDelete)).StatusCode);

        using var bobStream = new HttpRequestMessage(HttpMethod.Post, "/api/chat/stream")
        {
            Content = Json("{\"session_id\":\"s1\",\"message\":\"hijack\"}"),
        };
        bobStream.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bobStream)).StatusCode);

        using var aliceHistory = new HttpRequestMessage(HttpMethod.Get, "/api/runs/s1");
        aliceHistory.Headers.Add("X-Test-User", "alice");
        var history = await client.SendAsync(aliceHistory);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        Assert.Contains("HI", await history.Content.ReadAsStringAsync());
    }


    [Fact]
    public async Task Http_Trace_Tags_Are_Scoped_Per_Authenticated_Owner()
    {
        var store = new InMemoryTraceStore();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        await using var web = builder.Build();
        web.MapReactifactDashboard(BuildApp(store), options => options.TraceStore = store);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        async Task<string> RunAsync(string user, string text)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/run")
            {
                Content = Json($"{{\"text\":\"{text}\"}}"),
            };
            request.Headers.Add("X-Test-User", user);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(user, store.Latest()!.OwnerId);
            return store.Latest()!.Id;
        }

        async Task TagAsync(string user, string traceId)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ui/traces/{traceId}/tags")
            {
                Content = Json("{\"tag\":\"review\",\"note\":\"mine\"}"),
            };
            request.Headers.Add("X-Test-User", user);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        async Task<int> TagCountAsync(string user)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/ui/tags");
            request.Headers.Add("X-Test-User", user);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var items = document.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.All(items, item => Assert.Equal("review", item.GetProperty("name").GetString()));
            return items.Sum(item => item.GetProperty("count").GetInt32());
        }

        var aliceTrace = await RunAsync("alice", "hello");
        var bobTrace = await RunAsync("bob", "world");
        await TagAsync("alice", aliceTrace);
        await TagAsync("bob", bobTrace);
        Assert.Equal(1, await TagCountAsync("alice"));
        Assert.Equal(1, await TagCountAsync("bob"));

        using var bobTagAlice = new HttpRequestMessage(HttpMethod.Post, $"/api/ui/traces/{aliceTrace}/tags")
        {
            Content = Json("{\"tag\":\"hack\"}"),
        };
        bobTagAlice.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(bobTagAlice)).StatusCode);
    }

    [Fact]
    public async Task Http_Traces_Are_Isolated_Per_Authenticated_Owner()
    {
        var store = new InMemoryTraceStore();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        await using var web = builder.Build();
        web.MapReactifactDashboard(BuildApp(store), options => options.TraceStore = store);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        using var aliceRun = new HttpRequestMessage(HttpMethod.Post, "/run")
        {
            Content = Json("{\"text\":\"hello\"}"),
        };
        aliceRun.Headers.Add("X-Test-User", "alice");
        var runResponse = await client.SendAsync(aliceRun);
        Assert.Equal(HttpStatusCode.OK, runResponse.StatusCode);
        var trace = Assert.Single(store.List());
        Assert.Equal("alice", trace.OwnerId);

        using var bobList = new HttpRequestMessage(HttpMethod.Get, "/api/ui/traces");
        bobList.Headers.Add("X-Test-User", "bob");
        using (var document = JsonDocument.Parse(await (await client.SendAsync(bobList)).Content.ReadAsStringAsync()))
        {
            Assert.Equal(0, document.RootElement.GetProperty("total").GetInt32());
        }

        using var bobTrace = new HttpRequestMessage(HttpMethod.Get, "/api/ui/traces/" + trace.Id);
        bobTrace.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(bobTrace)).StatusCode);

        using var bobDelete = new HttpRequestMessage(HttpMethod.Delete, "/api/ui/traces/" + trace.Id);
        bobDelete.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(bobDelete)).StatusCode);

        using var aliceList = new HttpRequestMessage(HttpMethod.Get, "/api/ui/traces");
        aliceList.Headers.Add("X-Test-User", "alice");
        using (var document = JsonDocument.Parse(await (await client.SendAsync(aliceList)).Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, document.RootElement.GetProperty("total").GetInt32());
        }

        using var aliceDelete = new HttpRequestMessage(HttpMethod.Delete, "/api/ui/traces/" + trace.Id);
        aliceDelete.Headers.Add("X-Test-User", "alice");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(aliceDelete)).StatusCode);
    }
}
