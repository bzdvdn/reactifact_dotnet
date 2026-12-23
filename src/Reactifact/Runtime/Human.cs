namespace Reactifact;

/// <summary>
/// Auto-injectable HITL collaborator for a node with declared output
/// <typeparamref name="TNode"/>. <see cref="Ask{TAnswer}"/> creates a
/// <see cref="PendingQuestion"/> whose answer type is independent from the
/// node output type and returns <see cref="NodeOutput{TNode}.None"/>.
/// </summary>
/// <typeparam name="TNode">Artifact payload type declared by the node.</typeparam>
public sealed class Human<TNode>
{
    private readonly NodeContext<TNode> _context;

    /// <summary>Creates a HITL collaborator bound to a node context.</summary>
    /// <param name="context">Owning node context.</param>
    public Human(NodeContext<TNode> context) => _context = context ?? throw new ArgumentNullException(nameof(context));

    /// <summary>Poses a question to a human and pauses the node until an answer is bridged.</summary>
    /// <typeparam name="TAnswer">Typed answer artifact expected after resolution.</typeparam>
    /// <param name="question">Question text shown to the human.</param>
    /// <param name="kind">Question kind; defaults to general.</param>
    /// <param name="notes">Optional structured notes attached to the question.</param>
    /// <param name="id">Optional explicit question artifact id.</param>
    public NodeOutput<TNode> Ask<TAnswer>(
        string question,
        QuestionKind kind = default,
        IReadOnlyDictionary<string, object?>? notes = null,
        string? id = null) =>
        _context.Ask<TAnswer>(question, kind, notes, id);
}
