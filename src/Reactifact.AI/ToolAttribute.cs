namespace Reactifact.AI;

/// <summary>
/// Marks a public method as an agent tool callable by a chat model. The
/// attribute is the C# equivalent of Python's <c>@tool</c> decorator: the
/// method parameters (except <see cref="InjectedAttribute"/> ones) become the
/// tool JSON schema.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ToolAttribute : Attribute
{
    /// <summary>Tool name shown to the model; defaults to the method name.</summary>
    public string? Name { get; set; }

    /// <summary>Tool description shown to the model.</summary>
    public string Description { get; set; } = "";

    /// <summary>Optional tool group used by catalog filtering.</summary>
    public string? Group { get; set; }

    /// <summary>Optional tags used by catalog filtering.</summary>
    public string[] Tags { get; set; } = [];

    /// <summary>True when the tool mutates external state.</summary>
    public bool Destructive { get; set; }

    /// <summary>True when a human must approve a call before execution.</summary>
    public bool RequiresApproval { get; set; }

    /// <summary>Optional human-readable tool title for catalog search.</summary>
    public string Title { get; set; } = "";

    /// <summary>Optional search keywords for catalog search.</summary>
    public string[] Keywords { get; set; } = [];

    /// <summary>Optional guidance describing when to use the tool.</summary>
    public string WhenToUse { get; set; } = "";

    /// <summary>Tool schema version (metadata; defaults to <c>1</c>).</summary>
    public string SchemaVersion { get; set; } = "1";

    /// <summary>Optional per-tool cap on the observation text returned to the model; zero uses the loop default.</summary>
    public int MaxObservationChars { get; set; }

    /// <summary>
    /// Optional progress template shown while the tool runs (e.g. <c>"Ищу в базе знаний…"</c>).
    /// Supports <c>{tool}</c> and call-argument placeholders such as <c>{query}</c>.
    /// </summary>
    public string Progress { get; set; } = "";

    /// <summary>True when the tool mutates external state.</summary>
    public bool Mutating { get; set; }
}
