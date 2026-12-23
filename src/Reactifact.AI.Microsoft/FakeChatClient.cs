using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>
/// Deterministic in-memory <see cref="IChatClient"/> for tests and local runs
/// without an API key. Responses are dequeued in the order they were enqueued;
/// every request is captured in <see cref="Requests"/>.
/// </summary>
public sealed class FakeChatClient : IChatClient
{
    private readonly ConcurrentQueue<Func<FakeChatRequest, ChatResponse>> _responders = new();
    private readonly object _gate = new();
    private readonly List<FakeChatRequest> _requests = [];

    /// <summary>Creates a fake client scripted with assistant text replies.</summary>
    public FakeChatClient(params string[] replies)
    {
        ArgumentNullException.ThrowIfNull(replies);
        foreach (var reply in replies)
        {
            Enqueue(reply);
        }
    }

    /// <summary>Captured requests in call order.</summary>
    public IReadOnlyList<FakeChatRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToArray();
            }
        }
    }

    /// <summary>Enqueues an assistant text reply.</summary>
    public void Enqueue(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        _responders.Enqueue(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
    }

    /// <summary>Enqueues a prepared response.</summary>
    public void Enqueue(ChatResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        _responders.Enqueue(_ => response);
    }

    /// <summary>Enqueues a responder that can inspect the request and build a response.</summary>
    public void Enqueue(Func<FakeChatRequest, ChatResponse> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        _responders.Enqueue(responder);
    }

    /// <inheritdoc />
    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();
        var request = new FakeChatRequest(messages.ToArray(), options);
        lock (_gate)
        {
            _requests.Add(request);
        }
        if (!_responders.TryDequeue(out var responder))
        {
            throw new InvalidOperationException("FakeChatClient has no scripted response left");
        }
        return Task.FromResult(responder(request));
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (var update in response.ToChatResponseUpdates())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return update;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(IChatClient) ? this : null;

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
