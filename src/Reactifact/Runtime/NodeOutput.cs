namespace Reactifact;

/// <summary>
/// The typed result of a flow node: create/refresh, update, delete, ask a
/// human, or nothing. Return-style results are compiled into one patch.
/// </summary>
public abstract class NodeOutput
{
    internal NodeOutputKind Kind { get; init; }
    internal string? ExplicitId { get; init; }
    internal int? ExpectedVersion { get; init; }
    internal string? DeletionReason { get; init; }
    internal object? Payload { get; init; }
    internal bool HasPayload { get; init; }
    internal IReadOnlyList<ProvenanceLink> Links { get; init; } = [];
    internal PendingQuestion? Question { get; init; }
    internal PendingAction? Action { get; init; }

    /// <summary>
    /// A no-op result that stops a node without producing a typed payload.
    /// Use together with effects and interactive helpers such as
    /// <c>NodeContext&lt;TOut&gt;.Ask&lt;TAnswer&gt;</c> or
    /// <see cref="NodeContext.Outbox{TPayload}"/>.
    /// </summary>
    public static NodeOutput None { get; } = new EmptyOutput();

    private sealed class EmptyOutput : NodeOutput
    {
        public EmptyOutput()
        {
            Kind = NodeOutputKind.None;
        }
    }

    /// <summary>Creates a result that creates an artifact, or refreshes it when the id exists.</summary>
    /// <param name="data">Artifact payload.</param>
    /// <param name="id">Optional explicit artifact id; deterministic auto-id is used when omitted.</param>
    /// <param name="links">Explicit provenance links attached to the created artifact.</param>
    public static NodeOutput<T> Create<T>(T data, string? id = null, params ProvenanceLink[] links)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (id is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
        }
        return new NodeOutput<T>
        {
            Kind = NodeOutputKind.Create,
            Payload = data,
            HasPayload = true,
            ExplicitId = id,
            Links = links,
        };
    }

    /// <summary>Creates a result that updates an existing artifact with a new version.</summary>
    /// <param name="id">Id of the artifact to update.</param>
    /// <param name="data">New payload.</param>
    /// <param name="expectedVersion">Optional optimistic-concurrency guard.</param>
    public static NodeOutput<T> Updated<T>(string id, T data, int? expectedVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(data);
        return new NodeOutput<T>
        {
            Kind = NodeOutputKind.Update,
            Payload = data,
            HasPayload = true,
            ExplicitId = id,
            ExpectedVersion = expectedVersion,
        };
    }

    /// <summary>Creates a result that deletes an existing artifact.</summary>
    /// <param name="id">Id of the artifact to delete.</param>
    /// <param name="reason">Optional human-readable reason.</param>
    public static NodeOutput<T> Deleted<T>(string id, string reason = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return new NodeOutput<T>
        {
            Kind = NodeOutputKind.Delete,
            ExplicitId = id,
            DeletionReason = reason,
        };
    }

    /// <summary>
    /// Records a typed outbox intent. The runtime commits a
    /// <see cref="PendingAction"/> artifact with id <c>action:{idempotencyKey}</c>
    /// (idempotent on repeated produces) and dispatches it after commit through
    /// <see cref="RunConfig.Dispatcher"/>.
    /// </summary>
    /// <param name="payload">Typed action payload.</param>
    /// <param name="idempotencyKey">Stable key that makes dispatch safe to retry.</param>
    /// <param name="kind">Dispatcher routing kind; defaults to the payload type prefix.</param>
    /// <param name="id">Optional explicit action artifact id.</param>
    public static NodeOutput<T> Outbox<T>(
        T payload,
        string idempotencyKey,
        string? kind = null,
        string? id = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (kind is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        }
        return new NodeOutput<T>
        {
            Kind = NodeOutputKind.Outbox,
            ExplicitId = id,
            Action = new PendingAction
            {
                IdempotencyKey = idempotencyKey,
                Kind = kind ?? ArtifactTypes.PrefixOf(typeof(T)),
                Payload = payload,
                PayloadType = ArtifactTypes.IdOf(typeof(T)),
                Status = ActionStatus.Pending,
                Attempts = 0,
            },
        };
    }

    /// <summary>
    /// Creates a result that asks a human a question whose answer is validated
    /// as <typeparamref name="T"/> once resumed.
    /// </summary>
    /// <param name="question">Question text shown to the human.</param>
    /// <param name="kind">Question kind, for example <see cref="QuestionKind.Approval"/>; defaults to general.</param>
    /// <param name="notes">Optional structured notes attached to the question.</param>
    /// <param name="id">Optional explicit artifact id for the pending question.</param>
    public static NodeOutput<T> Human<T>(
        string question,
        QuestionKind kind = default,
        IReadOnlyDictionary<string, object?>? notes = null,
        string? id = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        return new NodeOutput<T>
        {
            Kind = NodeOutputKind.Human,
            ExplicitId = id,
            Question = new PendingQuestion
            {
                Question = question,
                Kind = string.IsNullOrEmpty(kind.Value) ? QuestionKind.General : kind,
                AnswerTypeId = ArtifactTypes.IdOf(typeof(T)),
                Notes = notes,
                Status = QuestionStatus.Pending,
            },
        };
    }
}
