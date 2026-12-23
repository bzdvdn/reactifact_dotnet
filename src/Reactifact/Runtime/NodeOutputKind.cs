namespace Reactifact;

/// <summary>Discriminates the result a flow node returned.</summary>
public enum NodeOutputKind
{
    /// <summary>No operation; useful for effects-only or gated nodes.</summary>
    None,

    /// <summary>Create an artifact or refresh it when the id exists.</summary>
    Create,

    /// <summary>Update an existing artifact with optional optimistic concurrency.</summary>
    Update,

    /// <summary>Delete an existing artifact.</summary>
    Delete,

    /// <summary>Ask a human a typed question and pause the flow.</summary>
    Human,

    /// <summary>Record a typed outbox intent to be dispatched after commit.</summary>
    Outbox,
}
