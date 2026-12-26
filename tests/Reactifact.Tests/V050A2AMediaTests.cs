using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.A2A;
using Reactifact.AI;

namespace Reactifact.Tests;

[Collection("GlobalState")]
public class V050A2AMediaTests
{
    private sealed class CaptureHandler(Func<HttpRequestMessage, byte[], HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(string Method, string Url, Dictionary<string, string> Headers, string ContentType, byte[] Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var headers = request.Headers.ToDictionary(pair => pair.Key.ToLowerInvariant(), pair => string.Join(",", pair.Value), StringComparer.Ordinal);
            Requests.Add((request.Method.Method, request.RequestUri!.ToString(), headers,
                request.Content?.Headers.ContentType?.ToString() ?? "", body));
            return responder(request, body);
        }
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Image_Provider_Sends_Defaults_Overrides_And_Decodes_B64()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var handler = new CaptureHandler((_, _) => JsonResponse(JsonSerializer.Serialize(new
        {
            data = new[] { new { b64_json = Convert.ToBase64String(png) } },
        })));
        var http = new HttpClient(handler);
        var provider = new OpenAICompatibleImageProvider(
            apiKey: "img-key", size: "1024x1024", quality: "standard", httpClient: http);
        Assert.Equal(png, await provider.GenerateAsync("a cat"));
        var first = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post.Method, first.Method);
        Assert.EndsWith("/images", first.Url, StringComparison.Ordinal);
        Assert.Equal("Bearer img-key", first.Headers["authorization"]);
        using (var document = JsonDocument.Parse(first.Body))
        {
            var root = document.RootElement;
            Assert.Equal("gpt-image-1", root.GetProperty("model").GetString());
            Assert.Equal(1, root.GetProperty("n").GetInt32());
            Assert.Equal("1024x1024", root.GetProperty("size").GetString());
            Assert.Equal("standard", root.GetProperty("quality").GetString());
        }

        handler.Requests.Clear();
        await provider.GenerateAsync("a dog", size: "512x512", n: 2, style: "vivid", aspectRatio: "16:9", outputFormat: "png");
        using (var document = JsonDocument.Parse(Assert.Single(handler.Requests).Body))
        {
            var root = document.RootElement;
            Assert.Equal("512x512", root.GetProperty("size").GetString());
            Assert.Equal(2, root.GetProperty("n").GetInt32());
            Assert.Equal("vivid", root.GetProperty("style").GetString());
            Assert.Equal("16:9", root.GetProperty("aspect_ratio").GetString());
            Assert.Equal("png", root.GetProperty("output_format").GetString());
        }

        handler.Requests.Clear();
        var noDefaults = new OpenAICompatibleImageProvider(apiKey: "k", httpClient: http, retryAttempts: 2);
        Assert.Equal(png, await noDefaults.GenerateAsync("a cat"));
        using (var document = JsonDocument.Parse(Assert.Single(handler.Requests).Body))
        {
            Assert.False(document.RootElement.TryGetProperty("size", out _));
            Assert.False(document.RootElement.TryGetProperty("quality", out _));
        }

        var urlHandler = new CaptureHandler((request, _) => request.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) }
            : JsonResponse("""{"data":[{"url":"https://cdn.example/x.png"}]}"""));
        var urlProvider = new OpenAICompatibleImageProvider(apiKey: "k", httpClient: new HttpClient(urlHandler));
        Assert.Equal(png, await urlProvider.GenerateAsync("cat"));
        Assert.Equal(2, urlHandler.Requests.Count);
        Assert.Equal("https://cdn.example/x.png", urlHandler.Requests[1].Url);
        Assert.DoesNotContain("authorization", urlHandler.Requests[1].Headers.Keys);

        var empty = new OpenAICompatibleImageProvider(apiKey: "k", httpClient: new HttpClient(new CaptureHandler((_, _) => JsonResponse("""{"data":[]}"""))));
        Assert.Null(await empty.GenerateAsync("cat"));
    }

    [Fact]
    public async Task Image_Provider_Does_Not_Fetch_Private_Urls_Or_Oversized_Bodies()
    {
        var privateHandler = new CaptureHandler((request, _) => request.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) }
            : JsonResponse("""{"data":[{"url":"http://127.0.0.1/x.png"}]}"""));
        var privateProvider = new OpenAICompatibleImageProvider(
            apiKey: "secret", httpClient: new HttpClient(privateHandler));
        await Assert.ThrowsAsync<ArgumentException>(async () => await privateProvider.GenerateAsync("cat"));
        Assert.Single(privateHandler.Requests);

        var oversizedHandler = new CaptureHandler((request, _) =>
        {
            if (request.Method != HttpMethod.Get)
            {
                return JsonResponse("""{"data":[{"url":"https://cdn.example/big.png"}]}""");
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
            response.Content.Headers.ContentLength = 64L * 1024 * 1024 + 1;
            return response;
        });
        var oversizedProvider = new OpenAICompatibleImageProvider(
            apiKey: "secret", httpClient: new HttpClient(oversizedHandler));
        await Assert.ThrowsAsync<HttpRequestException>(async () => await oversizedProvider.GenerateAsync("cat"));
    }

    [Fact]
    public async Task Speech_And_Transcriber_Providers_Send_Expected_Requests_And_Env_Factories_Work()
    {
        var speechHandler = new CaptureHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([0xFF, 0xF3, 1, 2]),
        });
        var speech = new OpenAICompatibleSpeechProvider(apiKey: "sk-tts", httpClient: new HttpClient(speechHandler));
        var audio = await speech.SynthesizeAsync("hello, agent", speed: 1.1);
        Assert.Equal(new byte[] { 0xFF, 0xF3, 1, 2 }, audio);
        var speechRequest = Assert.Single(speechHandler.Requests);
        Assert.EndsWith("/audio/speech", speechRequest.Url, StringComparison.Ordinal);
        Assert.Equal("Bearer sk-tts", speechRequest.Headers["authorization"]);
        using (var document = JsonDocument.Parse(speechRequest.Body))
        {
            Assert.Equal("hello, agent", document.RootElement.GetProperty("input").GetString());
            Assert.Equal("alloy", document.RootElement.GetProperty("voice").GetString());
            Assert.Equal(1.1, document.RootElement.GetProperty("speed").GetDouble());
        }
        var voiceProvider = new OpenAICompatibleSpeechProvider(apiKey: "k", voice: "nova", httpClient: new HttpClient(speechHandler));
        Assert.Equal("nova", voiceProvider.Voice);

        var transcribeHandler = new CaptureHandler((_, _) => JsonResponse("""{"text":"hello world"}"""));
        var transcriber = new OpenAICompatibleTranscriber(apiKey: "sk-stt", httpClient: new HttpClient(transcribeHandler));
        Assert.Equal("hello world", await transcriber.TranscribeAsync(new byte[] { 0, 1, 2 }, language: "en"));
        var transcribeRequest = Assert.Single(transcribeHandler.Requests);
        Assert.EndsWith("/audio/transcriptions", transcribeRequest.Url, StringComparison.Ordinal);
        Assert.Equal("Bearer sk-stt", transcribeRequest.Headers["authorization"]);
        Assert.Contains("multipart/form-data", transcribeRequest.ContentType);
        var bodyText = Encoding.UTF8.GetString(transcribeRequest.Body);
        Assert.Contains("name=file", bodyText);
        Assert.Contains("model", bodyText);
        Assert.Contains("whisper-1", bodyText);
        Assert.Contains("language", bodyText);
        Assert.Contains("en", bodyText);

        var saved = new[] { "SPEECH_API_KEY", "SPEECH_MODEL", "SPEECH_VOICE", "TRANSCRIBER_API_KEY", "TRANSCRIBER_BASE_URL", "TRANSCRIBER_MODEL", "IMAGE_API_KEY", "IMAGE_MODEL" }
            .ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable("SPEECH_API_KEY", "k1");
            Environment.SetEnvironmentVariable("SPEECH_MODEL", "gpt-4o-mini-tts");
            Environment.SetEnvironmentVariable("SPEECH_VOICE", "ash");
            var fromEnv = MediaProviders.SpeechFromEnvironment();
            Assert.NotNull(fromEnv);
            Assert.Equal("ash", fromEnv!.Voice);
            Assert.Equal("gpt-4o-mini-tts", fromEnv.Model);
            var groq = MediaProviders.TranscriberFromEnvironment(apiKey: "grok", baseUrl: "https://api.groq.com/openai/v1", model: "whisper-large-v3-turbo");
            Assert.Equal("https://api.groq.com/openai/v1", groq!.BaseUrl);
            Assert.Equal("whisper-large-v3-turbo", groq.Model);
            Environment.SetEnvironmentVariable("TRANSCRIBER_API_KEY", "stt");
            Environment.SetEnvironmentVariable("TRANSCRIBER_BASE_URL", "https://api.groq.com/openai/v1");
            Environment.SetEnvironmentVariable("TRANSCRIBER_MODEL", "whisper-large-v3-turbo");
            Assert.Equal("whisper-large-v3-turbo", MediaProviders.TranscriberFromEnvironment()!.Model);
            Environment.SetEnvironmentVariable("IMAGE_API_KEY", "img");
            Environment.SetEnvironmentVariable("IMAGE_MODEL", "image-model");
            Assert.Equal("image-model", MediaProviders.ImageFromEnvironment()!.Model);
        }
        finally
        {
            foreach (var pair in saved) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }

    private sealed record Answer(string Text);
    private sealed record RemoteAsk(string Text);

    private static WebApplication EchoServer(bool hitl = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var flow = new Flow("echo");
        var message = flow.Input<A2AUserMessage>();
        if (!hitl)
        {
            var answer = flow.Node<Answer>("echo", ctx => new Answer(ctx.Get<A2AUserMessage>("msg").Data.Text.ToUpperInvariant()),
                Inputs.Of(("msg", message)));
            flow.Output(answer);
        }
        else
        {
            var ask = flow.Node<Answer>("ask", ctx => ctx.Ask<string>("What value?", QuestionKind.Clarify,
                id: "a2a:ask"), Inputs.Of(("msg", message)));
            var finish = flow.Node<Answer>("finish",
                ctx => new Answer("resolved: " + ctx.Get<string>("answer").Data),
                Inputs.Of(("answer", flow.Watch<string>())));
            flow.Output(finish);
            _ = ask;
        }
        var app = flow.BuildApplication(new RunConfig { Resources = new RuntimeResources(), Traces = false });
        var web = builder.Build();
        web.MapA2A(app, options => { options.Name = "echo-app"; options.MaxIterations = 20; });
        return web;
    }

    [Fact]
    public async Task A2A_Server_Client_Tool_And_Stream_Work()
    {
        await using var web = EchoServer();
        await web.StartAsync();
        var url = web.Urls.First();
        var client = new A2AClient(url);
        var card = await client.FetchAgentCardAsync();
        Assert.Equal("echo-app", card.Name);
        Assert.True(card.Capabilities.Streaming);
        Assert.Equal("echo", Assert.Single(card.Skills).Id);

        var task = Assert.IsType<A2ATask>(await client.SendAsync("hi"));
        Assert.Equal("completed", task.Status.State);
        Assert.Equal("HI", task.Status.Message!.Text);
        Assert.Equal("HI", Assert.Single(task.Artifacts).Parts[0].Text);
        var fetched = await client.GetTaskAsync(task.Id);
        Assert.Equal(task.Id, fetched.Id);
        var missing = await Assert.ThrowsAsync<A2AError>(() => client.GetTaskAsync("nope"));
        Assert.Equal(A2AErrorCode.TaskNotFound, missing.Code);
        var cancelled = await client.CancelTaskAsync(task.Id);
        Assert.Equal("completed", cancelled.Status.State);

        var streamEvents = new List<JsonElement>();
        await foreach (var item in client.StreamAsync("yo"))
        {
            streamEvents.Add(item);
        }
        Assert.True(streamEvents.Count >= 2);
        var streamed = streamEvents[^1].Deserialize<A2ATask>(new JsonSerializerOptions(JsonDefaults.Options))!;
        Assert.Equal("completed", streamed.Status.State);
        Assert.Equal("YO", Assert.Single(streamed.Artifacts).Parts[0].Text);

        var tool = new A2AAgentTool(client: client, name: "remote");
        Assert.Equal("HI", await tool.ExecuteAsync("hi"));
        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.WithToolCalls([new LLMToolCall("c1", "remote", "{\"message\":\"hi\"}")], model: "fake"));
        provider.Enqueue(LLMResponse.Text("done", "fake"));
        var loop = await ToolLoop.RunAsync(provider, [LLMMessage.User("go")], [tool.ToLLMTool()], new ToolLoopOptions());
        Assert.Equal(ToolLoopStatus.Completed, loop.Status);
        Assert.Equal("done", loop.FinalText);
    }

    [Fact]
    public async Task A2A_Hitl_InputRequired_And_Remote_Agent_Node_Resume()
    {
        await using var server = EchoServer(hitl: true);
        await server.StartAsync();
        var remoteClient = new A2AClient(server.Urls.First());

        var localFlow = new Flow("local-remote");
        var question = localFlow.Input<RemoteAsk>();
        var remote = localFlow.AddRemoteAgent<RemoteAsk, Answer>("remote", question, remoteClient,
            messageOf: value => value.Text);
        localFlow.Output(remote);
        var localApp = localFlow.BuildApplication();

        var first = await localApp.RunAsync(new RemoteAsk("start"));
        var pending = Assert.Single(first.Context.PendingQuestions());
        Assert.Equal(QuestionKind.Clarify, pending.Data.Kind);
        Assert.Equal("What value?", pending.Data.Question);
        Assert.Equal("remote", pending.Data.Notes!["a2a_agent"]);
        Assert.NotEmpty(pending.Data.Notes!["a2a_task_id"]!.ToString()!);
        first.Context.ResolveQuestion(pending.Id, "yes");
        var second = await localApp.RunAsync(first.Context);
        Assert.Equal("resolved: yes", second.Require<Answer>().Data.Text);
        Assert.Empty(second.Context.PendingQuestions());
    }
}
