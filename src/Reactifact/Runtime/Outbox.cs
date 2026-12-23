namespace Reactifact;

/// <summary>
/// Auto-injectable outbox collaborator for node methods. Records idempotent
/// <see cref="PendingAction"/> intents without stopping the node.
/// </summary>
public sealed class Outbox
{
    private readonly NodeContext _context;

    /// <summary>Creates an outbox collaborator bound to a node context.</summary>
    /// <param name="context">Owning node context.</param>
    public Outbox(NodeContext context) => _context = context ?? throw new ArgumentNullException(nameof(context));

    /// <summary>Records a typed outbox intent idempotent per key through the node effect slot.</summary>
    /// <param name="payload">Typed action payload.</param>
    /// <param name="idempotencyKey">Stable key that makes dispatch safe to retry.</param>
    /// <param name="kind">Dispatcher routing kind; defaults to the payload type prefix.</param>
    /// <param name="id">Optional explicit action artifact id.</param>
    public EffectHandle<PendingAction>? Enqueue<TPayload>(
        TPayload payload,
        string idempotencyKey,
        string? kind = null,
        string? id = null) where TPayload : notnull =>
        _context.Outbox(payload, idempotencyKey, kind, id);
}
