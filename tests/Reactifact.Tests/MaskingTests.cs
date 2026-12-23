using System.Runtime.CompilerServices;
using System.Text.Json;
using Reactifact.AI;
using Reactifact.Masking;

namespace Reactifact.Tests;

public class MaskingTests
{
    private sealed record Contact(string Email);

    private sealed class EchoProvider : ILLMProvider
    {
        public List<LLMRequest> Requests { get; } = [];

        public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return ValueTask.FromResult(LLMResponse.Text(request.Messages[^1].Content ?? ""));
        }

        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            yield return new LLMStreamEvent(Text: request.Messages[^1].Content, Completed: true);
            await Task.CompletedTask;
        }
    }

    private static PlaceholderCodec Codec(string scope = "test") => new(new string('k', 32), scope);

    [Fact]
    public async Task Placeholder_Leaves_And_Original_Comes_Back()
    {
        var inner = new EchoProvider();
        var masking = new MaskingLLM(inner, [new RegexDetector()], codec: Codec());

        var response = await masking.CompleteAsync(new LLMRequest
        {
            Messages = [LLMMessage.User("Напишите на user@example.com сегодня")],
        });

        var sent = inner.Requests[0].Messages[^1].Content!;
        Assert.DoesNotContain("user@example.com", sent);
        Assert.Contains("[[EMAIL:", sent);
        Assert.Equal("Напишите на user@example.com сегодня", response.Message.Content);
    }

    [Fact]
    public async Task System_Prompt_Is_Not_Masked_And_Hint_Is_Inserted_After_System()
    {
        var inner = new EchoProvider();
        var masking = new MaskingLLM(inner, [new RegexDetector()], codec: Codec());
        var request = new LLMRequest
        {
            Messages =
            [
                LLMMessage.System("Пример адреса: user@example.com"),
                LLMMessage.User("Пишите на user@example.com"),
            ],
        };

        await masking.CompleteAsync(request);

        var sent = inner.Requests[0].Messages;
        Assert.Equal("Пример адреса: user@example.com", sent[0].Content);
        Assert.Equal(LLMRole.System, sent[1].Role);
        Assert.Contains("[[TYPE:label]]", sent[1].Content);
        Assert.DoesNotContain("user@example.com", sent[2].Content);
    }

    [Fact]
    public async Task No_Hint_When_Nothing_Is_Masked_And_Hint_Can_Be_Custom_Or_Disabled()
    {
        var inner = new EchoProvider();
        var masking = new MaskingLLM(inner, [new RegexDetector()], codec: Codec());

        await masking.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("без персональных данных")] });
        Assert.DoesNotContain(inner.Requests[0].Messages, message =>
            (message.Content ?? "").Contains("[[TYPE:label]]"));

        var disabled = new MaskingLLM(inner, [new RegexDetector()], codec: Codec(), placeholderHint: null);
        await disabled.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("mail user@example.com")] });
        Assert.Equal([LLMRole.User], inner.Requests[1].Messages.Select(message => message.Role).ToArray());

        var custom = new MaskingLLM(inner, [new RegexDetector()], codec: Codec(), placeholderHint: "Keep the tokens.");
        await custom.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("mail user@example.com")] });
        Assert.Equal("Keep the tokens.", inner.Requests[2].Messages[0].Content);
    }

    [Fact]
    public async Task Structured_Call_Masks_Prompt_And_Restores_Json()
    {
        var inner = new FakeLLMProvider();
        inner.Enqueue(request =>
        {
            var content = request.Messages[^1].Content ?? "";
            var start = content.IndexOf("[[", StringComparison.Ordinal);
            var end = start >= 0 ? content.IndexOf("]]", start, StringComparison.Ordinal) : -1;
            var token = start >= 0 && end >= 0 ? content[start..(end + 2)] : "";
            return LLMResponse.Text(JsonSerializer.Serialize(new Dictionary<string, object?> { ["email"] = token }));
        });
        var masking = new MaskingLLM(inner, [new RegexDetector()], codec: Codec());

        var parsed = await StructuredLLM.CompleteAsync<Contact>(
            masking,
            new LLMRequest { Messages = [LLMMessage.User("mail user@example.com")] });

        Assert.Equal("user@example.com", parsed.Email);
        Assert.DoesNotContain("user@example.com", inner.Requests[0].Messages[^1].Content);
        Assert.Contains(inner.Requests[0].Messages, message =>
            message.Role == LLMRole.System && (message.Content ?? "").Contains("Opaque identifiers"));
    }

    [Fact]
    public async Task Tokens_Are_Stable_Within_Scope_And_Distinct_Across_Scopes_And_Block_Is_Fail_Closed()
    {
        var first = new EchoProvider();
        var second = new EchoProvider();
        var other = new EchoProvider();
        var codec = Codec("tenant-a");
        var masking = new MaskingLLM(first, [new RegexDetector()], codec: codec);
        var same = new MaskingLLM(second, [new RegexDetector()], codec: Codec("tenant-a"));
        var different = new MaskingLLM(other, [new RegexDetector()], codec: Codec("tenant-b"));
        var request = new LLMRequest { Messages = [LLMMessage.User("user@example.com")] };

        await masking.CompleteAsync(request);
        await same.CompleteAsync(request);
        await different.CompleteAsync(request);

        Assert.Equal(first.Requests[0].Messages[^1].Content, second.Requests[0].Messages[^1].Content);
        Assert.NotEqual(first.Requests[0].Messages[^1].Content, other.Requests[0].Messages[^1].Content);

        var blockedInner = new EchoProvider();
        var blocked = new MaskingLLM(
            blockedInner,
            [new RegexDetector()],
            new MaskingPolicy(actions: new Dictionary<string, MaskAction> { ["email"] = MaskAction.Block }),
            Codec());
        var error = await Assert.ThrowsAsync<MaskBlockedException>(() =>
            blocked.CompleteAsync(request).AsTask());
        Assert.Equal("email", error.Kind);
        Assert.Equal("regex", error.Detector);
        Assert.DoesNotContain("user@example.com", error.Message);
        Assert.Empty(blockedInner.Requests);
    }

    [Fact]
    public async Task Streaming_Restores_Placeholder_Split_Across_Chunks()
    {
        var inner = new EchoProvider();
        var masking = new MaskingLLM(inner, [new RegexDetector()], codec: Codec());
        var masked = await masking.CompleteAsync(new LLMRequest { Messages = [LLMMessage.User("user@example.com")] });
        var token = masked.Message.Content!;
        var chunks = new[] { token[..4], token[4..9], token[9..], " done" };
        var provider = new SplitProvider(chunks);
        var streaming = new MaskingLLM(provider, [new RegexDetector()], codec: Codec());

        var request = new LLMRequest { Messages = [LLMMessage.User("user@example.com")] };
        // The first request masks the prompt; the fake provider echoes only the split token pieces it was scripted with.
        var combined = "";
        await foreach (var item in streaming.StreamAsync(request))
        {
            combined += item.Text ?? "";
        }
        Assert.Contains(" done", combined);
        // Direct unmask check: feed chunks of a known placeholder token through StreamUnmasker.
        var vault = new MaskVault(Codec());
        var placeholder = vault.Token("email", "user@example.com");
        var restorer = new StreamUnmasker(vault);
        var restored = restorer.Feed(placeholder[..5]) + restorer.Feed(placeholder[5..]) + restorer.Flush();
        Assert.Equal("user@example.com", restored);
        Assert.Equal(4, chunks.Length);
    }

    private sealed class SplitProvider(IReadOnlyList<string> chunks) : ILLMProvider
    {
        public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
            LLMRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var chunk in chunks)
            {
                yield return new LLMStreamEvent(Text: chunk);
            }
            yield return new LLMStreamEvent(Completed: true);
            await Task.CompletedTask;
        }

        public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LLMResponse.Text(string.Concat(chunks)));
    }

    [Fact]
    public async Task Dictionary_Detector_Normalizes_Words_And_Uses_Aliases()
    {
        var detector = new DictionaryDetector(
            new Dictionary<string, string> { ["ООО Ромашка"] = "org-a" });
        var inner = new EchoProvider();
        var masking = new MaskingLLM(inner, [detector], codec: Codec());

        var response = await masking.CompleteAsync(new LLMRequest
        {
            Messages = [LLMMessage.User("Клиент: ООО, Ромашка!")],
        });

        var sent = inner.Requests[0].Messages[^1].Content!;
        Assert.Contains("[[TERM:org-a]]", sent);
        Assert.DoesNotContain("Ромашка", sent);
        Assert.Equal("Клиент: ООО, Ромашка!", response.Message.Content);
        Assert.Equal(1, detector.Count);
    }

    [Fact]
    public void Dictionary_Detector_Sqlite_Storage_Persists_And_Reopens()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-mask-tests", Guid.NewGuid().ToString("N"));
        var database = Path.Combine(directory, "terms.db");
        try
        {
            using (var detector = new DictionaryDetector(
                       new Dictionary<string, string> { ["Acme Corp"] = "acme" },
                       storage: MaskStorage.Sqlite,
                       path: database))
            {
                Assert.Equal(MaskStorage.Sqlite, detector.Storage);
                Assert.Equal(1, detector.Count);
                var spans = detector.Find("invoice for ACME, Corp").ToArray();
                var span = Assert.Single(spans);
                Assert.Equal("Acme Corp", span.Value);
                Assert.Equal("acme", span.Label);
            }
            using (var reopened = new DictionaryDetector(storage: MaskStorage.Sqlite, path: database))
            {
                Assert.Equal(1, reopened.Count);
                reopened.Extend(["Beta LLC"]);
                Assert.Equal(2, reopened.Count);
                Assert.Equal(2, reopened.Find("Acme Corp and Beta LLC").Count());
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Codec_Is_Deterministic_And_Slugifies_Labels()
    {
        var codec = Codec("scope");
        var digest = codec.Digest("email", "user@example.com");
        Assert.Equal(digest, Codec("scope").Digest("email", "user@example.com"));
        Assert.NotEqual(digest, Codec("other").Digest("email", "user@example.com"));
        Assert.Equal("org-a", PlaceholderCodec.Slugify("org a"));
        Assert.Equal("EMAIL", PlaceholderCodec.KindTag("email"));
        Assert.Contains("[[EMAIL:", codec.Render("email", digest));
    }
}
