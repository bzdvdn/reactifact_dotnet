namespace Reactifact;

/// <summary>
/// Asynchronous optional durable reviewer annotation surface. Built-in trace
/// stores implement this in addition to <see cref="ITraceReviewStore"/> so web
/// endpoints can mutate tags/annotations without blocking on storage I/O.
/// </summary>
public interface IAsyncTraceReviewStore : ITraceReviewStore
{
    /// <summary>Lists tag vocabulary entries with run counts asynchronously.</summary>
    ValueTask<IReadOnlyList<TraceTag>> ListTagsAsync(CancellationToken cancellationToken = default);

    /// <summary>Tags runs with note/color asynchronously; returns the number of matched runs.</summary>
    ValueTask<int> TagRunsAsync(
        IReadOnlyList<string> runIds, string tag, string note = "", string color = "",
        CancellationToken cancellationToken = default);

    /// <summary>Removes a tag from runs asynchronously; returns the number of removed assignments.</summary>
    ValueTask<int> UntagRunsAsync(
        IReadOnlyList<string> runIds, string tag, CancellationToken cancellationToken = default);

    /// <summary>Sets or updates a tag vocabulary color asynchronously.</summary>
    ValueTask SetTagColorAsync(
        string name, string color, CancellationToken cancellationToken = default);

    /// <summary>Renames a tag across vocabulary and assignments asynchronously.</summary>
    ValueTask RenameTagAsync(
        string oldName, string newName, string? color = null,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes a tag from vocabulary and every run asynchronously.</summary>
    ValueTask DeleteTagAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Lists annotations for a trace asynchronously.</summary>
    ValueTask<IReadOnlyList<TraceTagAssignment>> AnnotationsAsync(
        string traceId, CancellationToken cancellationToken = default);
}
