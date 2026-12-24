namespace Reactifact.AspNetCore;

/// <summary>
/// Async-local trace visibility scope set by an endpoint filter. Trace reads
/// are restricted to the current owner when an owner id is present.
/// </summary>
internal static class TraceAccessScope
{
    private sealed record Access(string OwnerId, bool AllowUnowned);

    private static readonly AsyncLocal<Access?> Current = new();

    public static string? OwnerId => Current.Value?.OwnerId;

    public static IDisposable Enter(string? ownerId, bool allowUnowned)
    {
        var previous = Current.Value;
        Current.Value = string.IsNullOrWhiteSpace(ownerId)
            ? null
            : new Access(ownerId, allowUnowned);
        return new Scope(previous);
    }

    public static bool CanSee(RunTrace trace)
    {
        var access = Current.Value;
        if (access is null)
        {
            return true;
        }
        if (string.Equals(trace.OwnerId, access.OwnerId, StringComparison.Ordinal))
        {
            return true;
        }
        return access.AllowUnowned && string.IsNullOrEmpty(trace.OwnerId);
    }

    private sealed class Scope(Access? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Current.Value = previous;
        }
    }
}
