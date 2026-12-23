using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.Tests;

public class ProviderParityTests
{
    private sealed record Result(string Value);

    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            return respond(request, body);
        }
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task OpenAI_Provider_Reads_Reasoning_And_Forwards_Response_Format()
    {
        var handler = new StubHandler((_, _) => JsonResponse(
            "{\"model\":\"m\",\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"answer\"," +
            "\"reasoning_content\":\"thought\"},\"finish_reason\":\"stop\"}]}"));
        using var http = new HttpClient(handler);
        var provider = new OpenAICompatibleLLMProvider(http, "m", "https://llm.test/v1");
        var schema = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["type"] = "json_object",
        });

        var response = await provider.CompleteAsync(new LLMRequest
        {
            Messages = [LLMMessage.User("hi")],
            ResponseFormat = schema,
        });

        Assert.Equal("answer", response.Message.Content);
        Assert.Equal("thought", response.Reasoning);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.Equal("json_object", body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Anthropic_Provider_Parses_Thinking_And_Maps_Structured_Output()
    {
        var handler = new StubHandler((_, _) => JsonResponse(
            "{\"model\":\"claude\",\"content\":[{\"type\":\"thinking\",\"thinking\":\"plan\"}," +
            "{\"type\":\"text\",\"text\":\"ignored\"}," +
            "{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"structured_response\",\"input\":{\"value\":\"ok\"}}]," +
            "\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":2,\"output_tokens\":3}}"));
        using var http = new HttpClient(handler);
        var provider = new AnthropicLLMProvider(http, "claude", "https://api.anthropic.test");
        var responseFormat = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["type"] = "json_schema",
            ["json_schema"] = new Dictionary<string, object?>
            {
                ["name"] = "structured_response",
                ["schema"] = new Dictionary<string, object?>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object?> { ["value"] = new Dictionary<string, object?> { ["type"] = "string" } },
                },
            },
        });

        var response = await provider.CompleteAsync(new LLMRequest
        {
            Messages = [LLMMessage.User("hi")],
            ResponseFormat = responseFormat,
        });

        Assert.Equal("plan", response.Reasoning);
        Assert.Equal("{\"value\":\"ok\"}", response.Message.Content);
        Assert.Empty(response.ToolCalls);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        Assert.Equal("structured_response", body.RootElement.GetProperty("tool_choice").GetProperty("name").GetString());
        Assert.Equal("structured_response", body.RootElement.GetProperty("tools")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Gemini_Provider_Parses_Thought_Parts_And_Maps_Response_Schema()
    {
        var handler = new StubHandler((_, _) => JsonResponse(
            "{\"modelVersion\":\"gemini-test\",\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"hidden thought\",\"thought\":true},{\"text\":\"visible\"}]},\"finishReason\":\"STOP\"}]," +
            "\"usageMetadata\":{\"promptTokenCount\":1,\"candidatesTokenCount\":1}}"));
        using var http = new HttpClient(handler);
        var provider = new GeminiLLMProvider(http, "gemini-test", "https://gemini.test");
        var responseFormat = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["type"] = "json_schema",
            ["json_schema"] = new Dictionary<string, object?>
            {
                ["schema"] = new Dictionary<string, object?>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object?> { ["value"] = new Dictionary<string, object?> { ["type"] = "string" } },
                },
            },
        });

        var response = await provider.CompleteAsync(new LLMRequest
        {
            Messages = [LLMMessage.User("hi")],
            ResponseFormat = responseFormat,
        });

        Assert.Equal("visible", response.Message.Content);
        Assert.Equal("hidden thought", response.Reasoning);
        using var body = JsonDocument.Parse(Assert.Single(handler.Bodies));
        var config = body.RootElement.GetProperty("generationConfig");
        Assert.Equal("application/json", config.GetProperty("response_mime_type").GetString());
        Assert.Equal("object", config.GetProperty("responseSchema").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Structured_LLM_Requests_Native_Json_Schema_Response_Format()
    {
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("{\"value\":\"ok\"}"));

        var result = await StructuredLLM.CompleteAsync<Result>(
            provider,
            new LLMRequest { Messages = [LLMMessage.User("hi")] });

        Assert.Equal("ok", result.Value);
        var request = Assert.Single(provider.Requests);
        Assert.NotNull(request.ResponseFormat);
        var format = request.ResponseFormat!.Value;
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Equal("Result", format.GetProperty("json_schema").GetProperty("name").GetString());
        Assert.Equal("object", format.GetProperty("json_schema").GetProperty("schema").GetProperty("type").GetString());
    }
}
