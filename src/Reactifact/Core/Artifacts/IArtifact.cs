namespace Reactifact;

/// <summary>Non-generic read-only view over a typed artifact handle.</summary>
public interface IArtifact
{
    /// <summary>Stable artifact id, unique inside a <see cref="Context"/>.</summary>
    string Id { get; }

    /// <summary>The typed payload as an object.</summary>
    object Data { get; }

    /// <summary>The CLR type of the payload.</summary>
    Type DataType { get; }

    /// <summary>The stable type id of the payload.</summary>
    string TypeId { get; }

    /// <summary>Monotonic version of this artifact, starting at 1.</summary>
    int Version { get; }

    /// <summary>SHA-256 of the canonical JSON payload.</summary>
    string ContentHash { get; }

    /// <summary>Wall-clock creation time of this version.</summary>
    DateTimeOffset CreatedAt { get; }

    /// <summary>Name of the node or author that produced this version, if known.</summary>
    string? ProducedBy { get; }
}
