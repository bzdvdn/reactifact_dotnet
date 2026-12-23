using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.Tests;

public class OwnProviderTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<HttpRequestMessage> Requests { get; } = [];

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
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    [Fact]
    public async Task OpenAICompatible_Provider_Sends_Tools_And_Parses_Tool_Calls_And_Usage()
    {
        var handler = new StubHandler((_, _) => JsonResponse(
            "{\"model\":\"server-model\",\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null," +
            "\"tool_calls\":[{\"id\":\"call-1\",\"type\":\"function\",\"function\":{\"name\":\"get_pods\",\"arguments\":\"{\\\"ns\\\":\\\"prod\\\"}\"}}]}," +
            "\"finish_reason\":\"tool_calls\"}],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":4," +
            "\"prompt_tokens_details\":{\"cached_tokens\":2}}}"));
        using var http = new HttpClient(handler);
        var provider = new OpenAICompatibleLLMProvider(http, "default-model", "https://llm.test/v1/", "secret");
        var tool = new LLMTool { Name = "get_pods", Description = "List pods", Handler = (_, _, _) => ValueTask.FromResult<object?>(null) };
        var request = new LLMRequest
        {
            Model = "req-model",
            SystemPrompt = "be brief",
            Temperature = 0.2,
            MaxOutputTokens = 99,
            Tools = [tool],
            Messages =
            [
                LLMMessage.User("restart api"),
                LLMMessage.Assistant(null, [new LLMToolCall("call-1", "get_pods", "{\"ns\":\"prod\"}")]),
                LLMMessage.ToolResult("call-1", "get_pods", "pods:api"),
            ],
        };

        var response = await provider.CompleteAsync(request);

        Assert.Equal("server-model", response.Model);
        Assert.Equal("tool_calls", response.FinishReason);
        Assert.Equal("call-1", Assert.Single(response.ToolCalls).Id);
        Assert.Equal("get_pods", response.ToolCalls[0].Name);
        Assert.Equal("{\"ns\":\"prod\"}", response.ToolCalls[0].ArgumentsJson);
        Assert.Equal(11, response.Usage!.PromptTokens);
        Assert.Equal(4, response.Usage.CompletionTokens);
        Assert.Equal(2, response.Usage.CachedTokens);
        var httpRequest = Assert.Single(handler.Requests);
        Assert.Equal("https://llm.test/v1/chat/completions", httpRequest.RequestUri!.ToString());
        Assert.Equal("Bearer", httpRequest.Headers.Authorization!.Scheme);
        Assert.Equal("secret", httpRequest.Headers.Authorization.Parameter);
        Assert.Equal("application/json", httpRequest.Content!.Headers.ContentType!.MediaType);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.Equal("req-model", body.RootElement.GetProperty("model").GetString());
        Assert.Equal("be brief", body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal("tool", body.RootElement.GetProperty("messages")[3].GetProperty("role").GetString());
        Assert.Equal("call-1", body.RootElement.GetProperty("messages")[3].GetProperty("tool_call_id").GetString());
        Assert.Equal("get_pods", body.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal(0.2, body.RootElement.GetProperty("temperature").GetDouble());
        Assert.Equal(99, body.RootElement.GetProperty("max_tokens").GetInt32());
    }

    [Fact]
    public async Task OpenAICompatible_Provider_Streams_Text_Tool_Call_Fragments_And_Usage()
    {
        const string sse =
            "data: {\"model\":\"stream-model\",\"choices\":[{\"delta\":{\"content\":\"hel\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"lo\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call-1\",\"function\":{\"name\":\"get_\",\"arguments\":\"{\\\"ns\\\":\"}}]}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"pods\",\"arguments\":\"\\\"prod\\\"}\"}}]}}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":8,\"completion_tokens\":3}}\n\n" +
            "data: [DONE]\n\n";
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
        });
        using var http = new HttpClient(handler);
        var provider = new OpenAICompatibleLLMProvider(http, "m", "https://llm.test/v1");

        var events = new List<LLMStreamEvent>();
        await foreach (var item in provider.StreamAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }))
        {
            events.Add(item);
        }

        Assert.Equal("hello", string.Concat(events.Where(e => e.Text is not null).Select(e => e.Text)));
        var call = Assert.Single(events, e => e.ToolCall is not null).ToolCall!;
        Assert.Equal("call-1", call.Id);
        Assert.Equal("get_pods", call.Name);
        Assert.Equal("{\"ns\":\"prod\"}", call.ArgumentsJson);
        var completed = Assert.Single(events, e => e.Completed);
        Assert.Equal(8, completed.Usage!.PromptTokens);
        Assert.Equal(3, completed.Usage.CompletionTokens);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
        Assert.True(body.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
    }

    [Fact]
    public async Task OpenAICompatible_Provider_Reports_Retryable_Status_Errors()
    {
        var handler = new StubHandler((_, _) => JsonResponse("upstream down", HttpStatusCode.InternalServerError));
        using var http = new HttpClient(handler);
        var provider = new OpenAICompatibleLLMProvider(http, "m", "https://llm.test/v1");

        var error = await Assert.ThrowsAsync<LLMProviderException>(() =>
            provider.CompleteAsync(new LLMRequest()).AsTask());

        Assert.Equal(500, error.StatusCode);
        Assert.True(error.Retryable);
        Assert.Equal("upstream down", error.ResponseBody);
        Assert.Contains("upstream down", error.Message);
    }

    [Fact]
    public async Task Anthropic_Provider_Maps_System_Tools_ToolUse_ToolResult_And_Usage()
    {
        var handler = new StubHandler((_, _) => JsonResponse(
            "{\"model\":\"claude-test\",\"content\":[{\"type\":\"text\",\"text\":\"checking\"}," +
            "{\"type\":\"tool_use\",\"id\":\"toolu-1\",\"name\":\"get_pods\",\"input\":{\"ns\":\"prod\"}}]," +
            "\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":12,\"output_tokens\":6,\"cache_read_input_tokens\":3}}"));
        using var http = new HttpClient(handler);
        var provider = new AnthropicLLMProvider(http, "claude-default", "https://api.anthropic.test", "ant-key");
        var tool = new LLMTool { Name = "get_pods", Handler = (_, _, _) => ValueTask.FromResult<object?>(null) };
        var request = new LLMRequest
        {
            SystemPrompt = "system",
            Tools = [tool],
            Messages =
            [
                LLMMessage.User("check"),
                LLMMessage.Assistant("checking", [new LLMToolCall("toolu-1", "get_pods", "{\"ns\":\"prod\"}")]),
                LLMMessage.ToolResult("toolu-1", "get_pods", "pods:api"),
            ],
        };

        var response = await provider.CompleteAsync(request);

        Assert.Equal("checking", response.Message.Content);
        Assert.Equal("claude-test", response.Model);
        Assert.Equal("tool_use", response.FinishReason);
        Assert.Equal("toolu-1", Assert.Single(response.ToolCalls).Id);
        Assert.Equal("{\"ns\":\"prod\"}", response.ToolCalls[0].ArgumentsJson);
        Assert.Equal(12, response.Usage!.PromptTokens);
        Assert.Equal(6, response.Usage.CompletionTokens);
        Assert.Equal(3, response.Usage.CachedTokens);
        var httpRequest = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.test/v1/messages", httpRequest.RequestUri!.ToString());
        Assert.Equal("ant-key", httpRequest.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", httpRequest.Headers.GetValues("anthropic-version").Single());
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.Equal("system", body.RootElement.GetProperty("system").GetString());
        Assert.Equal(1024, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal("get_pods", body.RootElement.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.Equal("tool_use", body.RootElement.GetProperty("messages")[1].GetProperty("content")[1].GetProperty("type").GetString());
        Assert.Equal("tool_result", body.RootElement.GetProperty("messages")[2].GetProperty("content")[0].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Anthropic_Provider_Streams_Text_Tool_Input_Fragments_And_Usage()
    {
        const string sse =
            "event: message_start\n" +
            "data: {\"type\":\"message_start\",\"message\":{\"model\":\"claude-stream\",\"usage\":{\"input_tokens\":5}}}\n\n" +
            "data: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu-9\",\"name\":\"restart\"}}\n\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"deployment\\\":\"}}\n\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"\\\"api\\\"}\"}}\n\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"working\"}}\n\n" +
            "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":7}}\n\n" +
            "data: {\"type\":\"message_stop\"}\n\n";
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
        });
        using var http = new HttpClient(handler);
        var provider = new AnthropicLLMProvider(http, "claude-default", "https://api.anthropic.test");

        var events = new List<LLMStreamEvent>();
        await foreach (var item in provider.StreamAsync(new LLMRequest { Messages = [LLMMessage.User("restart")] }))
        {
            events.Add(item);
        }

        Assert.Equal("working", string.Concat(events.Where(e => e.Text is not null).Select(e => e.Text)));
        var call = Assert.Single(events, e => e.ToolCall is not null).ToolCall!;
        Assert.Equal("toolu-9", call.Id);
        Assert.Equal("restart", call.Name);
        Assert.Equal("{\"deployment\":\"api\"}", call.ArgumentsJson);
        var completed = Assert.Single(events, e => e.Completed);
        Assert.Equal(5, completed.Usage!.PromptTokens);
        Assert.Equal(7, completed.Usage.CompletionTokens);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task Gemini_Provider_Calls_GenerateContent_And_Maps_Tools_And_Usage()
    {
        var handler = new StubHandler((_, _) => JsonResponse(
            "{\"modelVersion\":\"gemini-test\",\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"parts\":[" +
            "{\"text\":\"hello\"},{\"functionCall\":{\"name\":\"get_pods\",\"args\":{\"ns\":\"prod\"}}}]}}]," +
            "\"usageMetadata\":{\"promptTokenCount\":9,\"candidatesTokenCount\":4,\"cachedContentTokenCount\":1}}"));
        using var http = new HttpClient(handler);
        var provider = new GeminiLLMProvider(http, "gemini-default", "https://gemini.test", "g-key");
        var tool = new LLMTool { Name = "get_pods", Handler = (_, _, _) => ValueTask.FromResult<object?>(null) };
        var request = new LLMRequest
        {
            SystemPrompt = "system",
            Tools = [tool],
            Temperature = 0.1,
            MaxOutputTokens = 50,
            Messages =
            [
                LLMMessage.User("check"),
                LLMMessage.Assistant(null, [new LLMToolCall("g1", "get_pods", "{\"ns\":\"prod\"}")]),
                LLMMessage.ToolResult("g1", "get_pods", "{\"pods\":[\"api\"]}"),
            ],
        };

        var response = await provider.CompleteAsync(request);

        Assert.Equal("hello", response.Message.Content);
        Assert.Equal("gemini-test", response.Model);
        Assert.Equal("STOP", response.FinishReason);
        var call = Assert.Single(response.ToolCalls);
        Assert.Equal("get_pods", call.Name);
        Assert.Equal("{\"ns\":\"prod\"}", call.ArgumentsJson);
        Assert.Equal(9, response.Usage!.PromptTokens);
        Assert.Equal(4, response.Usage.CompletionTokens);
        Assert.Equal(1, response.Usage.CachedTokens);
        var httpRequest = Assert.Single(handler.Requests);
        Assert.Equal(
            "https://gemini.test/v1beta/models/gemini-default:generateContent?key=g-key",
            httpRequest.RequestUri!.ToString());
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.Equal("system", body.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("functionCall", body.RootElement.GetProperty("contents")[1].GetProperty("parts")[0].GetProperty("functionCall").ValueKind == JsonValueKind.Object
            ? "functionCall"
            : "missing");
        Assert.Equal("functionResponse", body.RootElement.GetProperty("contents")[2].GetProperty("parts")[0].GetProperty("functionResponse") is { } ? "functionResponse" : "missing");
        Assert.Equal("get_pods", body.RootElement.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("name").GetString());
        Assert.Equal(0.1, body.RootElement.GetProperty("generationConfig").GetProperty("temperature").GetDouble());
    }

    [Fact]
    public async Task Gemini_Provider_Streams_Text_FunctionCall_And_Usage()
    {
        const string sse =
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hel\"}]}}]}\n\n" +
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"lo\"},{\"functionCall\":{\"name\":\"get_pods\",\"args\":{\"ns\":\"prod\"}}}]}}]," +
            "\"usageMetadata\":{\"promptTokenCount\":4,\"candidatesTokenCount\":2}}\n\n";
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
        });
        using var http = new HttpClient(handler);
        var provider = new GeminiLLMProvider(http, "gemini-default", "https://gemini.test");

        var events = new List<LLMStreamEvent>();
        await foreach (var item in provider.StreamAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }))
        {
            events.Add(item);
        }

        Assert.Equal("hello", string.Concat(events.Where(e => e.Text is not null).Select(e => e.Text)));
        Assert.Equal("get_pods", Assert.Single(events, e => e.ToolCall is not null).ToolCall!.Name);
        var completed = Assert.Single(events, e => e.Completed);
        Assert.Equal(4, completed.Usage!.PromptTokens);
        Assert.Equal(2, completed.Usage.CompletionTokens);
        Assert.Contains(":streamGenerateContent?alt=sse", Assert.Single(handler.Requests).RequestUri!.ToString());
    }

    [Fact]
    public async Task Ollama_Provider_Maps_Chat_Tools_And_Usage()
    {
        var handler = new StubHandler((_, _) => JsonResponse(
            "{\"model\":\"llama-test\",\"message\":{\"role\":\"assistant\",\"content\":\"calling\",\"tool_calls\":[" +
            "{\"function\":{\"name\":\"get_pods\",\"arguments\":{\"ns\":\"prod\"}}}]},\"done\":true," +
            "\"done_reason\":\"stop\",\"prompt_eval_count\":6,\"eval_count\":3}"));
        using var http = new HttpClient(handler);
        var provider = new OllamaLLMProvider(http, "llama-default", "http://ollama.test:11434", "oltoken");
        var tool = new LLMTool { Name = "get_pods", Handler = (_, _, _) => ValueTask.FromResult<object?>(null) };
        var request = new LLMRequest
        {
            SystemPrompt = "system",
            Tools = [tool],
            Temperature = 0.3,
            MaxOutputTokens = 20,
            Messages = [LLMMessage.User("check"), LLMMessage.ToolResult("c1", "get_pods", "pods:api")],
        };

        var response = await provider.CompleteAsync(request);

        Assert.Equal("calling", response.Message.Content);
        Assert.Equal("llama-test", response.Model);
        Assert.Equal("stop", response.FinishReason);
        Assert.Equal("ollama-1", Assert.Single(response.ToolCalls).Id);
        Assert.Equal("get_pods", response.ToolCalls[0].Name);
        Assert.Equal("{\"ns\":\"prod\"}", response.ToolCalls[0].ArgumentsJson);
        Assert.Equal(6, response.Usage!.PromptTokens);
        Assert.Equal(3, response.Usage.CompletionTokens);
        var httpRequest = Assert.Single(handler.Requests);
        Assert.Equal("http://ollama.test:11434/api/chat", httpRequest.RequestUri!.ToString());
        Assert.Equal("Bearer", httpRequest.Headers.Authorization!.Scheme);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal("get_pods", body.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal(0.3, body.RootElement.GetProperty("options").GetProperty("temperature").GetDouble());
        Assert.Equal(20, body.RootElement.GetProperty("options").GetProperty("num_predict").GetInt32());
    }

    [Fact]
    public async Task Ollama_Provider_Streams_Ndjson_Text_ToolCalls_And_Usage()
    {
        const string ndjson =
            "{\"message\":{\"role\":\"assistant\",\"content\":\"hel\"},\"done\":false}\n" +
            "{\"message\":{\"role\":\"assistant\",\"content\":\"lo\"},\"done\":false}\n" +
            "{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"function\":{\"name\":\"restart\",\"arguments\":{\"deployment\":\"api\"}}}]},\"done\":false}\n" +
            "{\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":5,\"eval_count\":2}\n";
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ndjson, Encoding.UTF8, "application/x-ndjson"),
        });
        using var http = new HttpClient(handler);
        var provider = new OllamaLLMProvider(http, "llama-default", "http://ollama.test:11434");

        var events = new List<LLMStreamEvent>();
        await foreach (var item in provider.StreamAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }))
        {
            events.Add(item);
        }

        Assert.Equal("hello", string.Concat(events.Where(e => e.Text is not null).Select(e => e.Text)));
        var call = Assert.Single(events, e => e.ToolCall is not null).ToolCall!;
        Assert.Equal("ollama-1", call.Id);
        Assert.Equal("restart", call.Name);
        Assert.Equal("{\"deployment\":\"api\"}", call.ArgumentsJson);
        var completed = Assert.Single(events, e => e.Completed);
        Assert.Equal(5, completed.Usage!.PromptTokens);
        Assert.Equal(2, completed.Usage.CompletionTokens);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
    }
}
