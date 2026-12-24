namespace Reactifact;

/// <summary>Filesystem content-addressed capture archive (<c>root/&lt;sha[:2]&gt;/&lt;sha&gt;</c>).</summary>
public sealed class FileCaptureStore : ICaptureStore
{
    /// <summary>Creates a file capture store rooted at <paramref name="root"/>.</summary>
    public FileCaptureStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    /// <summary>Archive root directory.</summary>
    public string Root { get; }

    /// <inheritdoc />
    public async ValueTask<string> PutAsync(byte[] raw, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(raw);
        cancellationToken.ThrowIfCancellationRequested();
        var digest = Capture.RawDigest(raw);
        var target = PathFor(digest);
        if (File.Exists(target))
        {
            return digest;
        }
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, raw, cancellationToken).ConfigureAwait(false);
            try
            {
                File.Move(temp, target, overwrite: false);
            }
            catch (IOException)
            {
                if (!File.Exists(target))
                {
                    throw;
                }
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
        return digest;
    }

    /// <inheritdoc />
    public async ValueTask<byte[]?> GetAsync(string digest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(digest);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsDigest(digest))
        {
            return null;
        }
        var target = PathFor(digest);
        return File.Exists(target)
            ? await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false)
            : null;
    }

    private string PathFor(string digest) => Path.Combine(Root, digest[..2], digest);

    private static bool IsDigest(string digest) =>
        digest.Length == 64 && digest.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');
}
