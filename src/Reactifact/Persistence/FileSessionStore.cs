using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Reactifact;

/// <summary>
/// Session store that keeps one JSON snapshot file per session in a directory.
/// Writes are atomic (temp file + move), session ids are encoded so any string
/// is a safe file name, and optimistic revisions detect concurrent writers.
/// </summary>
public sealed class FileSessionStore : IAsyncConcurrentSessionStore, ISessionOwnerStore, ISessionLockProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _directory;

    /// <summary>Creates a store in the given directory, creating it when missing.</summary>
    public FileSessionStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The directory that holds session files.</summary>
    public string DirectoryPath => _directory;

    /// <inheritdoc />
    public void Save(string sessionId, Context context) =>
        SaveAsync(sessionId, context).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask SaveAsync(string sessionId, Context context,
        CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var fileLock = await AcquireLockFileAsync(sessionId, cancellationToken).ConfigureAwait(false);
            await WriteAtomicAsync(PathFor(sessionId), json, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public Context? Load(string sessionId) => LoadVersioned(sessionId, out _);

    /// <inheritdoc />
    public Context? LoadVersioned(string sessionId, out long revision)
    {
        var (context, loadedRevision) = LoadVersionedAsync(sessionId).AsTask().GetAwaiter().GetResult();
        revision = loadedRevision;
        return context;
    }

    /// <inheritdoc />
    public async ValueTask<Context?> LoadAsync(string sessionId,
        CancellationToken cancellationToken = default) =>
        (await LoadVersionedAsync(sessionId, cancellationToken).ConfigureAwait(false)).Context;

    /// <inheritdoc />
    public async ValueTask<(Context? Context, long Revision)> LoadVersionedAsync(
        string sessionId, CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = PathFor(sessionId);
            if (!File.Exists(path))
            {
                return (null, 0);
            }
            var json = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            return (ContextSerializer.FromJson(json), RevisionOf(json));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public bool TrySave(string sessionId, Context context, long? expectedRevision, out long revision)
    {
        var (saved, savedRevision) = TrySaveAsync(sessionId, context, expectedRevision)
            .AsTask().GetAwaiter().GetResult();
        revision = savedRevision;
        return saved;
    }

    /// <inheritdoc />
    public async ValueTask<(bool Saved, long Revision)> TrySaveAsync(
        string sessionId,
        Context context,
        long? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        ArgumentNullException.ThrowIfNull(context);
        var json = ContextSerializer.ToJson(context);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var fileLock = await AcquireLockFileAsync(sessionId, cancellationToken).ConfigureAwait(false);
            var path = PathFor(sessionId);
            var exists = File.Exists(path);
            if (expectedRevision is null)
            {
                if (exists)
                {
                    return (false, 0);
                }
            }
            else
            {
                if (!exists)
                {
                    return (false, 0);
                }
                var existing = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken)
                    .ConfigureAwait(false);
                if (RevisionOf(existing) != expectedRevision.Value)
                {
                    return (false, 0);
                }
            }
            await WriteAtomicAsync(path, json, cancellationToken).ConfigureAwait(false);
            return (true, RevisionOf(json));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public bool Delete(string sessionId) =>
        DeleteAsync(sessionId).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask<bool> DeleteAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = PathFor(sessionId);
            var ownerPath = OwnerPathFor(sessionId);
            if (File.Exists(ownerPath))
            {
                File.Delete(ownerPath);
            }
            if (!File.Exists(path))
            {
                return false;
            }
            File.Delete(path);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List() => ListAsync().AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = new List<string>();
            foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (TryDecode(name, out var sessionId))
                {
                    result.Add(sessionId);
                }
            }
            result.Sort(StringComparer.Ordinal);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IAsyncDisposable> AcquireLockAsync(string sessionId,
        CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        var path = Path.Combine(_directory, Encode(sessionId) + ".turn.lock");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            try
            {
                var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new FileTurnLock(stream);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class FileTurnLock(FileStream stream) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            stream.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private string PathFor(string sessionId) => Path.Combine(_directory, Encode(sessionId) + ".json");

    private string OwnerPathFor(string sessionId) => Path.Combine(_directory, Encode(sessionId) + ".owner");

    /// <inheritdoc />
    public async ValueTask<string?> GetOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = OwnerPathFor(sessionId);
            return File.Exists(path)
                ? (await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken).ConfigureAwait(false)).Trim()
                : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryClaimOwnerAsync(string sessionId, string ownerId,
        CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var fileLock = await AcquireLockFileAsync(sessionId, cancellationToken).ConfigureAwait(false);
            if (!File.Exists(PathFor(sessionId)))
            {
                return false;
            }
            var ownerPath = OwnerPathFor(sessionId);
            if (File.Exists(ownerPath))
            {
                var existing = (await File.ReadAllTextAsync(ownerPath, Encoding.UTF8, cancellationToken)
                    .ConfigureAwait(false)).Trim();
                return string.Equals(existing, ownerId, StringComparison.Ordinal);
            }
            await WriteAtomicAsync(ownerPath, ownerId, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask RemoveOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        ValidateSessionId(sessionId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = OwnerPathFor(sessionId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<FileStream> AcquireLockFileAsync(string sessionId, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_directory, Encode(sessionId) + ".lock");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async ValueTask WriteAtomicAsync(string path, string json, CancellationToken cancellationToken)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static long RevisionOf(string json)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        var value = BinaryPrimitives.ReadInt64LittleEndian(hash);
        return value == 0 ? 1 : value;
    }

    private static string Encode(string sessionId)
    {
        var bytes = Encoding.UTF8.GetBytes(sessionId);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static bool TryDecode(string name, out string sessionId)
    {
        try
        {
            var encoded = name.Replace('-', '+').Replace('_', '/');
            var padding = encoded.Length % 4;
            if (padding > 0)
            {
                encoded += new string('=', 4 - padding);
            }
            sessionId = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            return true;
        }
        catch (FormatException)
        {
            sessionId = "";
            return false;
        }
    }

    private static void ValidateSessionId(string sessionId) =>
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
}
