using System.Net;
using System.Text;
using Reactifact.AI;

namespace Reactifact.Tests;

public class ProviderFixtureTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Response(string body, string mediaType, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    [Fact]
    public async Task Anthropic_Provider_Streams_Thinking_And_Reports_Retryable_Rate_Limit()
    {
        const string sse =
            "event: message_start\n" +
            "data: {\"type\":\"message_start\",\"message\":{\"model\":\"claude-fixture\",\"usage\":{\"input_tokens\":4}}}\n\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"plan \"}}\n\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"answer\"}}\n\n" +
            "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":2}}\n\n" +
            "data: {\"type\":\"message_stop\"}\n\n";
        var streamHandler = new StubHandler((_, _) =>
            Response(sse, "text/event-stream"));
        using var streamHttp = new HttpClient(streamHandler);
        var provider = new AnthropicLLMProvider(streamHttp, "claude-default", "https://api.anthropic.test");
        var events = new List<LLMStreamEvent>();
        await foreach (var item in provider.StreamAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }))
        {
            events.Add(item);
        }

        Assert.Equal("plan ", string.Concat(events.Where(e => e.Reasoning is not null).Select(e => e.Reasoning)));
        Assert.Equal("answer", string.Concat(events.Where(e => e.Text is not null).Select(e => e.Text)));
        var completed = Assert.Single(events, e => e.Completed);
        Assert.Equal("claude-fixture", completed.Model);
        Assert.Equal(4, completed.Usage!.PromptTokens);
        Assert.Equal(2, completed.Usage.CompletionTokens);

        var errorHandler = new StubHandler((_, _) => Response(
            "{\"type\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"message\":\"slow down\"}}",
            "application/json",
            HttpStatusCode.TooManyRequests));
        using var errorHttp = new HttpClient(errorHandler);
        var failing = new AnthropicLLMProvider(errorHttp, "claude-default", "https://api.anthropic.test");
        var error = await Assert.ThrowsAsync<LLMProviderException>(() =>
            failing.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }).AsTask());
        Assert.Equal(429, error.StatusCode);
        Assert.True(error.Retryable);
        Assert.Contains("slow down", error.Message);
    }

    [Fact]
    public async Task Gemini_Provider_Streams_Thought_Parts_And_Reports_Retryable_Error()
    {
        const string sse =
            "data: {\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"thinking\",\"thought\":true},{\"text\":\"answer\"}]}}]}\n\n" +
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"!\"}]}}]," +
            "\"usageMetadata\":{\"promptTokenCount\":3,\"candidatesTokenCount\":2}}\n\n";
        var streamHandler = new StubHandler((_, _) =>
            Response(sse, "text/event-stream"));
        using var streamHttp = new HttpClient(streamHandler);
        var provider = new GeminiLLMProvider(streamHttp, "gemini-fixture", "https://gemini.test");
        var events = new List<LLMStreamEvent>();
        await foreach (var item in provider.StreamAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }))
        {
            events.Add(item);
        }

        Assert.Equal("thinking", string.Concat(events.Where(e => e.Reasoning is not null).Select(e => e.Reasoning)));
        Assert.Equal("answer!", string.Concat(events.Where(e => e.Text is not null).Select(e => e.Text)));
        var completed = Assert.Single(events, e => e.Completed);
        Assert.Equal(3, completed.Usage!.PromptTokens);
        Assert.Equal(2, completed.Usage.CompletionTokens);

        var errorHandler = new StubHandler((_, _) => Response(
            "{\"error\":{\"code\":503,\"message\":\"overloaded\"}}",
            "application/json",
            HttpStatusCode.ServiceUnavailable));
        using var errorHttp = new HttpClient(errorHandler);
        var failing = new GeminiLLMProvider(errorHttp, "gemini-fixture", "https://gemini.test");
        var error = await Assert.ThrowsAsync<LLMProviderException>(() =>
            failing.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }).AsTask());
        Assert.Equal(503, error.StatusCode);
        Assert.True(error.Retryable);
        Assert.Contains("overloaded", error.ResponseBody);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    public async Task Ollama_Provider_Maps_Error_Status_And_Retryability(
        HttpStatusCode status,
        bool retryable)
    {
        var handler = new StubHandler((_, _) => Response("{\"error\":\"fixture failure\"}", "application/json", status));
        using var http = new HttpClient(handler);
        var provider = new OllamaLLMProvider(http, "llama-fixture", "http://ollama.test:11434");
        var error = await Assert.ThrowsAsync<LLMProviderException>(() =>
            provider.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("hi")] }).AsTask());
        Assert.Equal((int)status, error.StatusCode);
        Assert.Equal(retryable, error.Retryable);
        Assert.Contains("fixture failure", error.ResponseBody);
    }
}
