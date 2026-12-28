namespace Reactifact.AI;

/// <summary>
/// Framework-owned tool definition: metadata, explicit JSON schema and a raw
/// JSON handler. Unlike the optional Microsoft bridge's <c>AgentTool</c> this does not depend on any
/// external AI library.
/// </summary>
public sealed class LLMTool
{
    /// <summary>Tool name shown to the model.</summary>
    public required string Name { get; init; }

    /// <summary>Tool description shown to the model.</summary>
    public string Description { get; init; } = "";

    /// <summary>JSON schema of the arguments object.</summary>
    public string ParametersSchema { get; init; } = "{\"type\":\"object\",\"properties\":{}}";

    /// <summary>Optional catalog group.</summary>
    public string? Group { get; init; }

    /// <summary>Optional catalog tags.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>True when the tool mutates external state.</summary>
    public bool Destructive { get; init; }

    /// <summary>True when a human must approve the call before execution.</summary>
    public bool RequiresApproval { get; init; }

    /// <summary>Optional human-readable tool title for catalog search.</summary>
    public string Title { get; init; } = "";

    /// <summary>Optional search keywords for catalog search.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>Optional guidance describing when to use the tool.</summary>
    public string WhenToUse { get; init; } = "";

    /// <summary>Tool schema version (metadata; defaults to <c>1</c>).</summary>
    public string SchemaVersion { get; init; } = "1";

    /// <summary>Optional per-tool cap on the observation text returned to the model.</summary>
    public int? MaxObservationChars { get; init; }

    /// <summary>
    /// Optional progress template shown while the tool runs. Supports <c>{tool}</c>
    /// and call-argument placeholders such as <c>{query}</c>.
    /// </summary>
    public string Progress { get; init; } = "";

    /// <summary>True when the tool mutates external state.</summary>
    public bool Mutating { get; init; }

    /// <summary>Executes the tool from raw JSON arguments and returns a JSON-serializable result.</summary>
    public required Func<string, ToolInvocationContext, CancellationToken, ValueTask<object?>> Handler { get; init; }
}
