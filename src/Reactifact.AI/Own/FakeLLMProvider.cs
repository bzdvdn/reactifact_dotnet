using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Reactifact.AI;

/// <summary>Deterministic in-memory <see cref="ILLMProvider"/> for tests and local runs.</summary>
public sealed class FakeLLMProvider : ILLMProvider
{
    private readonly ConcurrentQueue<Func<LLMRequest, LLMResponse>> _script = new();
    private readonly object _gate = new();
    private readonly List<LLMRequest> _requests = [];

    /// <summary>Creates a provider scripted with plain text replies.</summary>
    public FakeLLMProvider(params string[] replies)
    {
        ArgumentNullException.ThrowIfNull(replies);
        foreach (var reply in replies)
        {
            Enqueue(reply);
        }
    }

    /// <summary>Requests received in call order.</summary>
    public IReadOnlyList<LLMRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToArray();
            }
        }
    }

    /// <summary>Enqueues a plain text reply.</summary>
    public void Enqueue(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        _script.Enqueue(_ => LLMResponse.Text(reply));
    }

    /// <summary>Enqueues a prepared response.</summary>
    public void Enqueue(LLMResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        _script.Enqueue(_ => response);
    }

    /// <summary>Enqueues a responder that can inspect the request.</summary>
    public void Enqueue(Func<LLMRequest, LLMResponse> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        _script.Enqueue(responder);
    }

    /// <inheritdoc />
    public ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _requests.Add(request);
        }
        if (!_script.TryDequeue(out var responder))
        {
            throw new InvalidOperationException("FakeLLMProvider has no scripted response left");
        }
        return ValueTask.FromResult(responder(request));
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(response.Reasoning))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new LLMStreamEvent(Reasoning: response.Reasoning);
        }
        foreach (var call in response.ToolCalls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new LLMStreamEvent(ToolCall: call);
        }
        if (!string.IsNullOrEmpty(response.Message.Content))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new LLMStreamEvent(Text: response.Message.Content);
        }
        yield return new LLMStreamEvent(Usage: response.Usage, Completed: true);
    }
}
