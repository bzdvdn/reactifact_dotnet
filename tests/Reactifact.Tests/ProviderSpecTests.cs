using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.Tests;

[Collection("GlobalState")]
public class ProviderSpecTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(request);
            Bodies.Add(body);
            return respond(request, body);
        }
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public void LLMSpec_FromMapping_Reads_Aliases_Prefix_And_Extra_Maps()
    {
        var values = new Dictionary<string, object?>
        {
            ["llm_provider"] = "openrouter",
            ["llm_model_name"] = "model-x",
            ["llm_base_url"] = "https://example.test/v1",
            ["llm_api_token"] = "secret",
            ["llm_temperature"] = 0.4,
            ["llm_max_tokens"] = 128,
            ["llm_timeout_seconds"] = 12.5,
            ["llm_retry_attempts"] = 4,
            ["llm_retry_off"] = "ignored",
            ["llm_retry_backoff"] = 0.25,
            ["llm_min_interval"] = 0.1,
            ["llm_raw_key"] = true,
            ["llm_allow_anonymous"] = true,
            ["llm_stream_usage"] = false,
            ["llm_extra_headers"] = "{\"X-Test\":\"yes\"}",
            ["llm_extra_body"] = "{\"reasoning\":{\"enabled\":false},\"seed\":7}",
        };

        var spec = LLMSpec.FromMapping(values, prefix: "llm_");

        Assert.NotNull(spec);
        Assert.Equal("openrouter", spec!.Provider);
        Assert.Equal("model-x", spec.Model);
        Assert.Equal("https://example.test/v1", spec.BaseUrl);
        Assert.Equal("secret", spec.ApiKey);
        Assert.Equal(0.4, spec.Temperature);
        Assert.Equal(128, spec.MaxTokens);
        Assert.Equal(TimeSpan.FromSeconds(12.5), spec.Timeout);
        Assert.Equal(4, spec.RetryAttempts);
        Assert.Equal(TimeSpan.FromSeconds(0.25), spec.RetryBackoff);
        Assert.Equal(TimeSpan.FromSeconds(0.1), spec.MinInterval);
        Assert.True(spec.RawKey);
        Assert.True(spec.AllowAnonymous);
        Assert.False(spec.StreamUsage);
        Assert.Equal("yes", spec.ExtraHeaders["X-Test"]);
        Assert.Equal(false, ((Dictionary<string, object?>)spec.ExtraBody["reasoning"]!)["enabled"]);
        Assert.Equal(7L, spec.ExtraBody["seed"]);
        Assert.True(spec.IsConfigured);
    }

    [Fact]
    public void LLMSpec_FromMapping_Returns_Null_For_Empty_Profile_And_Validates()
    {
        Assert.Null(LLMSpec.FromMapping(new Dictionary<string, object?> { ["api_key"] = "x" }));
        var spec = new LLMSpec { Provider = " ", Model = "m" };
        Assert.Throws<ArgumentException>(() => spec.Build());
        Assert.Throws<ArgumentOutOfRangeException>(() => new LLMSpec { Model = "m", Timeout = TimeSpan.Zero }.Build());
        Assert.Throws<ArgumentOutOfRangeException>(() => new LLMSpec { Model = "m", RetryAttempts = 0 }.Build());
    }

    [Fact]
    public void LLMSpec_FromEnvironment_Uses_Prefixed_Variables()
    {
        var env = new Dictionary<string, string?>
        {
            ["REACTIFACT_LLM_PROVIDER"] = "deepseek",
            ["REACTIFACT_LLM_MODEL"] = "deepseek-reasoner",
            ["REACTIFACT_LLM_API_KEY"] = "k",
        };

        var spec = LLMSpec.FromEnvironment(getEnvironment: name => env.GetValueOrDefault(name));

        Assert.NotNull(spec);
        Assert.Equal("deepseek", spec!.Provider);
        Assert.Equal("deepseek-reasoner", spec.Model);
        var described = spec.Describe(name => env.GetValueOrDefault(name));
        Assert.Equal("deepseek", described.Provider);
        Assert.True(described.HasApiKey);
        Assert.True(described.Configured);
    }

    [Fact]
    public void LLMSpec_DetectEnvironment_Prefers_OpenRouter_Then_OpenAI_Then_AI()
    {
        var env = new Dictionary<string, string?>
        {
            ["OPENROUTER_API_KEY"] = "or-key",
            ["OPENROUTER_MODEL"] = "or-model",
            ["OPENAI_API_KEY"] = "oa-key",
            ["AI_API_KEY"] = "ai-key",
        };

        var spec = LLMSpec.DetectEnvironment(name => env.GetValueOrDefault(name));
        Assert.NotNull(spec);
        Assert.Equal("openrouter", spec!.Provider);
        Assert.Equal("or-model", spec.Model);
        Assert.Equal("or-key", spec.ApiKey);

        env.Remove("OPENROUTER_API_KEY");
        var openAi = LLMSpec.DetectEnvironment(name => env.GetValueOrDefault(name));
        Assert.Equal("openai", openAi!.Provider);
        Assert.Equal("oa-key", openAi.ApiKey);

        env.Remove("OPENAI_API_KEY");
        var ai = LLMSpec.DetectEnvironment(name => env.GetValueOrDefault(name));
        Assert.Equal("openai-compatible", ai!.Provider);
        Assert.Equal("https://api.openai.com/v1", ai.BaseUrl);
        Assert.False(ai.AllowAnonymous);

        Assert.Null(LLMSpec.DetectEnvironment(_ => null));
    }

    [Fact]
    public async Task LLMSpec_Build_OpenRouter_Applies_Defaults_ExtraBody_Headers_And_Resilience()
    {
        var calls = 0;
        var handler = new StubHandler((request, body) =>
        {
            calls++;
            if (calls == 1)
            {
                return JsonResponse("temporary", HttpStatusCode.InternalServerError);
            }
            Assert.Equal("https://example.test/v1/chat/completions", request.RequestUri!.ToString());
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("or-key", request.Headers.Authorization.Parameter);
            Assert.Equal("yes", request.Headers.GetValues("X-Test").Single());
            using var parsed = JsonDocument.Parse(body);
            Assert.Equal("or-model", parsed.RootElement.GetProperty("model").GetString());
            Assert.Equal(0.25, parsed.RootElement.GetProperty("temperature").GetDouble());
            Assert.Equal(77, parsed.RootElement.GetProperty("max_tokens").GetInt32());
            Assert.False(parsed.RootElement.GetProperty("reasoning").GetProperty("enabled").GetBoolean());
            Assert.Equal(5, parsed.RootElement.GetProperty("seed").GetInt32());
            return JsonResponse("{\"model\":\"or-model\",\"choices\":[{\"message\":{\"content\":\"ok\"}}]}");
        });
        using var http = new HttpClient(handler);
        var spec = new LLMSpec
        {
            Provider = "openrouter",
            Model = "or-model",
            BaseUrl = "https://example.test/v1",
            ApiKey = "or-key",
            Temperature = 0.25,
            MaxTokens = 77,
            RetryAttempts = 2,
            RetryBackoff = TimeSpan.Zero,
            ExtraHeaders = new Dictionary<string, string> { ["X-Test"] = "yes" },
            ExtraBody = new Dictionary<string, object?> { ["seed"] = 5 },
        };

        var provider = spec.Build(http);
        Assert.NotNull(provider);
        Assert.IsType<ResilientLLMProvider>(provider);
        var response = await provider!.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] });

        Assert.Equal("ok", response.Message.Content);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void LLMSpec_Build_Reports_Missing_Key_Unknown_Provider_And_Compatible_BaseUrl()
    {
        var errors = new List<string>();
        var spec = new LLMSpec
        {
            Provider = "openai",
            ApiKeyEnv = "MISSING_KEY_VAR",
        };
        Assert.Null(spec.Build(onError: error => errors.Add(error.Reason), getEnvironment: _ => null));
        Assert.Equal([ProviderErrorReasons.MissingKey], errors);
        var exception = Assert.Throws<ProviderConfigException>(() =>
            spec.BuildRequired(getEnvironment: _ => null));
        Assert.Equal(ProviderErrorReasons.MissingKey, exception.Reason);
        Assert.Equal("openai", exception.Provider);

        errors.Clear();
        Assert.Null(new LLMSpec { Provider = "does-not-exist" }
            .Build(onError: error => errors.Add(error.Reason)));
        Assert.Equal([ProviderErrorReasons.UnknownProvider], errors);

        errors.Clear();
        Assert.Null(new LLMSpec { Provider = "openai-compatible", Model = "m" }
            .Build(onError: error => errors.Add(error.Reason)));
        Assert.Equal([ProviderErrorReasons.MissingBaseUrl], errors);

        using var http = new HttpClient(new StubHandler((_, _) => JsonResponse("{}")));
        var ollama = new LLMSpec { Provider = "ollama", BaseUrl = "http://localhost:11434" }.Build(http);
        Assert.NotNull(ollama);
    }

    [Fact]
    public async Task ResilientLLMProvider_Honors_Timeout_And_Pacing()
    {
        var calls = 0;
        var slow = new DelegateProvider(async (_, token) =>
        {
            calls++;
            await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            return LLMResponse.Text("late");
        });
        var timed = new ResilientLLMProvider(slow, TimeSpan.FromMilliseconds(30), retryAttempts: 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            timed.CompleteAsync(new LLMRequest()).AsTask());
        Assert.Equal(1, calls);

        var starts = new List<DateTimeOffset>();
        var fast = new DelegateProvider((_, _) =>
        {
            starts.Add(DateTimeOffset.UtcNow);
            return ValueTask.FromResult(LLMResponse.Text("ok"));
        });
        var paced = new ResilientLLMProvider(fast, TimeSpan.FromSeconds(5), minInterval: TimeSpan.FromMilliseconds(60));
        await paced.CompleteAsync(new LLMRequest());
        await paced.CompleteAsync(new LLMRequest());
        Assert.True(starts[1] - starts[0] >= TimeSpan.FromMilliseconds(45));
    }

    [Fact]
    public void LLMSpec_Describe_Reports_Provider_Without_Secret()
    {
        var spec = new LLMSpec
        {
            Provider = "anthropic",
            Model = "claude-test",
            ApiKey = "super-secret",
            ApiKeyEnv = "ANTHROPIC_API_KEY",
        };

        var description = spec.Describe(_ => null);

        Assert.Equal("anthropic", description.Provider);
        Assert.Equal("claude-test", description.Model);
        Assert.True(description.HasApiKey);
        Assert.Equal("ANTHROPIC_API_KEY", description.ApiKeyEnv);
        Assert.DoesNotContain("super-secret", description.ToString());
    }

    [Fact]
    public void EmbeddingSpec_FromMapping_FromEnvironment_And_Describe()
    {
        var values = new Dictionary<string, object?>
        {
            ["provider"] = "openrouter",
            ["model"] = "emb-model",
            ["api_key_env"] = "EMB_KEY",
            ["timeout_seconds"] = 5,
            ["retry_attempts"] = 2,
        };

        var spec = EmbeddingSpec.FromMapping(values);
        Assert.NotNull(spec);
        Assert.Equal("openrouter", spec!.Provider);
        Assert.Equal("emb-model", spec.Model);
        Assert.Equal(TimeSpan.FromSeconds(5), spec.Timeout);
        var description = spec.Describe(name => name == "EMB_KEY" ? "k" : null);
        Assert.True(description.HasApiKey);
        Assert.Equal("openrouter", description.Provider);

        var env = new Dictionary<string, string?>
        {
            ["REACTIFACT_EMBEDDING_PROVIDER"] = "mistral",
            ["REACTIFACT_EMBEDDING_MODEL"] = "mistral-embed",
        };
        var fromEnv = EmbeddingSpec.FromEnvironment(getEnvironment: name => env.GetValueOrDefault(name));
        Assert.Equal("mistral", fromEnv!.Provider);
        Assert.Equal("mistral-embed", fromEnv.Model);
        Assert.Null(EmbeddingSpec.FromMapping(new Dictionary<string, object?> { ["model"] = null }));
    }

    [Fact]
    public async Task EmbeddingSpec_Build_Calls_Embeddings_Sorts_By_Index_And_Retries()
    {
        var calls = 0;
        var handler = new StubHandler((request, body) =>
        {
            calls++;
            if (calls == 1)
            {
                return JsonResponse("temporary", HttpStatusCode.ServiceUnavailable);
            }
            Assert.Equal("https://api.openai.test/v1/embeddings", request.RequestUri!.ToString());
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            using var parsed = JsonDocument.Parse(body);
            Assert.Equal("text-embedding-3-small", parsed.RootElement.GetProperty("model").GetString());
            Assert.Equal("a", parsed.RootElement.GetProperty("input")[0].GetString());
            Assert.Equal("b", parsed.RootElement.GetProperty("input")[1].GetString());
            return JsonResponse(
                "{\"model\":\"text-embedding-3-small\",\"data\":[" +
                "{\"index\":1,\"embedding\":[0.3,0.4]},{\"index\":0,\"embedding\":[0.1,0.2]}]," +
                "\"usage\":{\"prompt_tokens\":5,\"total_tokens\":5}}");
        });
        using var http = new HttpClient(handler);
        var spec = new EmbeddingSpec
        {
            Provider = "openai",
            BaseUrl = "https://api.openai.test/v1",
            ApiKey = "oa-key",
            RetryAttempts = 2,
            RetryBackoff = TimeSpan.Zero,
        };

        var embedder = spec.Build(http);

        Assert.IsType<ResilientEmbedder>(embedder);
        var response = await embedder!.EmbedAsync(new EmbeddingRequest { Inputs = ["a", "b"] });
        Assert.Equal(2, calls);
        Assert.Equal([0.1f, 0.2f], response.Vectors[0]);
        Assert.Equal([0.3f, 0.4f], response.Vectors[1]);
        Assert.Equal(5, response.Usage!.PromptTokens);
        Assert.Equal(5, response.Usage.TotalTokens);
        Assert.Equal("text-embedding-3-small", response.Model);
    }

    [Fact]
    public void EmbeddingSpec_Reports_Missing_Key_Unknown_Provider_And_Compatible_BaseUrl()
    {
        var errors = new List<string>();
        Assert.Null(new EmbeddingSpec { Provider = "openai", ApiKey = "" }
            .Build(onError: error => errors.Add(error.Reason), getEnvironment: _ => null));
        Assert.Equal([ProviderErrorReasons.MissingKey], errors);

        errors.Clear();
        Assert.Null(new EmbeddingSpec { Provider = "unknown" }
            .Build(onError: error => errors.Add(error.Reason)));
        Assert.Equal([ProviderErrorReasons.UnknownProvider], errors);

        errors.Clear();
        Assert.Null(new EmbeddingSpec { Provider = "custom", Model = "m" }
            .Build(onError: error => errors.Add(error.Reason)));
        Assert.Equal([ProviderErrorReasons.MissingBaseUrl], errors);

        var exception = Assert.Throws<ProviderConfigException>(() =>
            new EmbeddingSpec { Provider = "openai", ApiKey = "" }.BuildRequired(getEnvironment: _ => null));
        Assert.Equal(ProviderErrorReasons.MissingKey, exception.Reason);
    }

    [Fact]
    public void DotEnv_Parse_And_Load_Respect_Quoting_Comments_And_Existing_Environment()
    {
        var parsed = DotEnv.Parse(
            "\uFEFF# comment\n" +
            "A=plain\n" +
            "export B = \"hello world\"\n" +
            "C='single # kept'\n" +
            "D=value # inline comment\n" +
            "E=\"line\\nnext\"\n" +
            "EMPTY=\n");
        Assert.Equal("plain", parsed["A"]);
        Assert.Equal("hello world", parsed["B"]);
        Assert.Equal("single # kept", parsed["C"]);
        Assert.Equal("value", parsed["D"]);
        Assert.Equal("line\nnext", parsed["E"]);
        Assert.Equal("", parsed["EMPTY"]);

        var path = Path.Combine(Path.GetTempPath(), "reactifact-dotenv-" + Guid.NewGuid().ToString("N") + ".env");
        var key = "REACTIFACT_DOTENV_TEST_" + Guid.NewGuid().ToString("N");
        var existing = "REACTIFACT_DOTENV_KEEP_" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(path, $"{key}=from-file\n{existing}=new-value\n");
            Environment.SetEnvironmentVariable(existing, "original");
            var loaded = DotEnv.Load(path);
            Assert.Equal("from-file", Environment.GetEnvironmentVariable(key));
            Assert.Equal("original", Environment.GetEnvironmentVariable(existing));
            Assert.Equal("new-value", loaded[existing]);
            DotEnv.Load(path, overrideExisting: true);
            Assert.Equal("new-value", Environment.GetEnvironmentVariable(existing));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
            Environment.SetEnvironmentVariable(existing, null);
            File.Delete(path);
        }
    }

    private sealed class DelegateProvider(
        Func<LLMRequest, CancellationToken, ValueTask<LLMResponse>> complete) : ILLMProvider
    {
        public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default) =>
            complete(request, cancellationToken);

        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield break;
        }
    }
}
