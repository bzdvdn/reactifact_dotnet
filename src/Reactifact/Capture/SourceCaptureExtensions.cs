namespace Reactifact;

/// <summary>Extension access to the captured-resolution contract on any <see cref="ISource"/>.</summary>
public static class SourceCaptureExtensions
{
    /// <summary>Resolves a reference plus capture metadata; see <see cref="ISource.ResolveCapturedAsync"/>.</summary>
    public static ValueTask<ResolvedSource> ResolveCapturedAsync(
        this ISource source,
        SourceRef reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.ResolveCapturedAsync(reference, cancellationToken);
    }

    /// <summary>Returns the extraction identity of a source; see <see cref="ISource.CaptureIdentity"/>.</summary>
    public static ExtractorIdentity CaptureIdentity(this ISource source, SourceRef reference)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.CaptureIdentity(reference);
    }
}
