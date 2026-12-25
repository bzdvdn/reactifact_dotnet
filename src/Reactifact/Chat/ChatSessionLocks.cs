using System.Collections.Concurrent;

namespace Reactifact;

/// <summary>
/// Per-session in-process async gates with reference-counted cleanup.
/// Serializes turns on one session id without leaking gate objects.
/// </summary>
internal sealed class ChatSessionLocks
{
    private readonly ConcurrentDictionary<string, SessionGate> _gates = new(StringComparer.Ordinal);

    public int Count => _gates.Count;

    public async ValueTask<IDisposable> AcquireAsync(string sessionId, CancellationToken cancellationToken)
    {
        while (true)
        {
            var gate = _gates.GetOrAdd(sessionId, static _ => new SessionGate());
            if (!gate.TryRetain())
            {
                continue;
            }
            try
            {
                await gate.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new SessionLease(this, sessionId, gate);
            }
            catch
            {
                ReleaseReference(sessionId, gate);
                throw;
            }
        }
    }

    private void ReleaseReference(string sessionId, SessionGate gate)
    {
        if (gate.ReleaseReference())
        {
            _gates.TryRemove(new KeyValuePair<string, SessionGate>(sessionId, gate));
        }
    }

    private sealed class SessionGate
    {
        private readonly object _sync = new();
        private int _references;
        private bool _removed;

        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public bool TryRetain()
        {
            lock (_sync)
            {
                if (_removed)
                {
                    return false;
                }
                _references++;
                return true;
            }
        }

        public bool ReleaseReference()
        {
            lock (_sync)
            {
                _references--;
                if (_references == 0)
                {
                    _removed = true;
                    return true;
                }
                return false;
            }
        }
    }

    private sealed class SessionLease(ChatSessionLocks owner, string sessionId, SessionGate gate) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            gate.Semaphore.Release();
            owner.ReleaseReference(sessionId, gate);
        }
    }
}
