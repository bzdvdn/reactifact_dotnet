namespace Reactifact;

/// <summary>
/// Typed view of <see cref="NodeContext"/> bound to a node's declared output
/// type. Interactive helpers return <see cref="NodeOutput{TOut}"/> so nodes can
/// mix <c>return new Reply(...)</c> and <c>return ctx.Ask&lt;ApprovalDecision&gt;(...)</c>
/// in the same branch without extra casts or a separate step API.
/// </summary>
/// <typeparam name="TOut">Artifact payload type declared by the node.</typeparam>
public sealed class NodeContext<TOut> : NodeContext
{
    internal NodeContext(NodeContext source) : base(source)
    {
    }

    /// <summary>A typed no-op result for this node's declared output type.</summary>
    public new NodeOutput<TOut> None => NodeOutput<TOut>.None;

    /// <summary>
    /// Creates a <see cref="PendingQuestion"/> via this node's effect slot and
    /// returns <see cref="NodeOutput{TOut}.None"/>. The answer type is
    /// independent from <typeparamref name="TOut"/>.
    /// </summary>
    /// <typeparam name="TAnswer">Typed answer bridge expected after resolution.</typeparam>
    /// <param name="question">Question text shown to the human.</param>
    /// <param name="kind">Question kind; defaults to <see cref="QuestionKind.General"/>.</param>
    /// <param name="notes">Optional structured notes.</param>
    /// <param name="id">Optional explicit question artifact id.</param>
    public NodeOutput<TOut> Ask<TAnswer>(
        string question,
        QuestionKind kind = default,
        IReadOnlyDictionary<string, object?>? notes = null,
        string? id = null)
    {
        CreateQuestion<TAnswer>(question, kind, notes, id);
        return NodeOutput<TOut>.None;
    }
}
