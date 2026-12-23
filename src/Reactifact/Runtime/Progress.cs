namespace Reactifact;

/// <summary>
/// Auto-injectable progress collaborator for <see cref="NodeAttribute"/>
/// methods. Forwards statuses to the current node's <see cref="NodeContext.Progress"/>.
/// </summary>
public sealed class Progress
{
    private readonly NodeContext _context;

    /// <summary>Creates a progress reporter bound to a node context.</summary>
    /// <param name="context">Owning node context.</param>
    public Progress(NodeContext context) => _context = context ?? throw new ArgumentNullException(nameof(context));

    /// <summary>Publishes an ephemeral human-readable progress status.</summary>
    /// <param name="message">Status text shown by live UIs.</param>
    /// <param name="kind">Progress kind; defaults to <see cref="ProgressKind.Status"/>.</param>
    /// <param name="data">Optional structured details.</param>
    public void Report(
        string message,
        ProgressKind kind = ProgressKind.Status,
        IReadOnlyDictionary<string, object?>? data = null) =>
        _context.Progress(message, kind, data);
}
