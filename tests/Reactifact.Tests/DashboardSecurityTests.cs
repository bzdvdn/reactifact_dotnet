using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reactifact;
using Reactifact.AspNetCore;

namespace Reactifact.Tests;

public class DashboardSecurityTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private static Flow BuildFlow(string flowName = "dashboard-security", string nodeName = "answer")
    {
        var flow = new Flow(flowName);
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            nodeName,
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        return flow;
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    private sealed class DenyAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed class CaptureLoggerProvider(List<string> messages) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(messages);

        public void Dispose()
        {
        }

        private sealed class CaptureLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (exception is null)
                {
                    messages.Add(formatter(state, exception));
                }
                else
                {
                    messages.Add(formatter(state, exception) + " " + exception);
                }
            }
        }
    }

    [Fact]
    public async Task Dashboard_Pages_And_Ui_Api_Require_Authorization_When_Services_Are_Registered()
    {
        var flow = BuildFlow();
        var app = flow.BuildApplication();
        var store = new InMemoryTraceStore();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, DenyAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        await using var web = builder.Build();
        web.MapReactifactDashboard(app, options => options.TraceStore = store);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        foreach (var path in new[] { "/traces", "/sessions", "/hitl", "/contracts", "/api/ui/traces", "/api/ui/tags", "/api/traces" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        }
    }

    [Fact]
    public async Task Dashboard_Responses_Set_Security_Headers()
    {
        var app = BuildFlow().BuildApplication();
        var store = new InMemoryTraceStore();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactTracePages(store, requireAuthorization: false);
        web.MapReactifactContractsPage(app, requireAuthorization: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        foreach (var path in new[] { "/traces", "/api/ui/traces", "/traces/assets/app.css", "/traces/assets/mermaid.min.js", "/contracts" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
            var csp = response.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("frame-ancestors 'none'", csp);
            Assert.DoesNotContain("cdn.jsdelivr.net", csp);
            Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", csp);
            Assert.Contains("script-src 'self' 'nonce-", csp);
            var nonceStart = csp.IndexOf("'nonce-", StringComparison.Ordinal);
            var nonceEnd = csp.IndexOf('\'', nonceStart + 7);
            var nonce = csp[(nonceStart + 7)..nonceEnd];
            if (path is "/traces" or "/contracts")
            {
                var html = await response.Content.ReadAsStringAsync();
                Assert.Contains($"nonce=\"{nonce}\"", html);
                Assert.DoesNotContain("onclick=", html);
                if (path == "/contracts")
                {
                    Assert.Contains("traces/assets/mermaid.min.js", html);
                }
                Assert.DoesNotContain("cdn.jsdelivr.net", html);
            }
        }
    }

    [Fact]
    public async Task Dashboard_Ui_Mutations_Reject_Oversized_Json_Bodies()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactTracePages(new InMemoryTraceStore(), requireAuthorization: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        client.DefaultRequestHeaders.ConnectionClose = true;

        var tooLarge = new string('x', 300 * 1024);
        using var response = await client.PostAsync("/api/ui/tags", Json($"{{\"name\":\"{tooLarge}\"}}"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        using var ok = await client.PostAsync("/api/ui/tags", Json("{\"name\":\"reviewed\"}"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Dashboard_Templates_Do_Not_Inject_User_Controlled_Dashboard_Id()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        const string payload = "</script><script>alert(1)</script>";
        web.MapReactifactTracePages(new InMemoryTraceStore(), dashboardId: payload, requireAuthorization: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var html = await client.GetStringAsync("/traces");
        Assert.DoesNotContain("</script><script>alert(1)</script>", html);
        Assert.Contains("alert(1)", html);
        Assert.Contains("\\u003C", html);
    }

    [Fact]
    public async Task Contracts_Page_Escapes_User_Controlled_Flow_And_Node_Names()
    {
        const string payload = "</script><script>alert(1)</script>";
        var app = BuildFlow("flow-" + payload, "node-" + payload).BuildApplication();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactContractsPage(app, requireAuthorization: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var html = await client.GetStringAsync("/contracts");
        Assert.DoesNotContain("</script><script>alert(1)</script>", html);
        Assert.Contains("&lt;/script&gt;", html);
    }

    [Fact]
    public async Task Anonymous_Dashboard_Mapping_Warns_Unless_Explicitly_Opted_Out()
    {
        var warnings = new List<string>();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new CaptureLoggerProvider(warnings));
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapReactifactTracePages(new InMemoryTraceStore());
        Assert.Contains(warnings, message => message.Contains("mapped anonymously", StringComparison.Ordinal));

        var explicitMessages = new List<string>();
        var builder2 = WebApplication.CreateBuilder();
        builder2.Logging.ClearProviders();
        builder2.Logging.AddProvider(new CaptureLoggerProvider(explicitMessages));
        builder2.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web2 = builder2.Build();
        web2.MapReactifactTracePages(new InMemoryTraceStore(), requireAuthorization: false);
        Assert.DoesNotContain(explicitMessages, message => message.Contains("mapped anonymously", StringComparison.Ordinal));
    }
}
