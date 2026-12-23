namespace Reactifact;

/// <summary>Overrides the stable type id used in contracts and persisted state.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class ArtifactTypeAttribute(string id) : Attribute
{
    /// <summary>The stable type id, for example <c>reactifact.deletion</c>.</summary>
    public string Id { get; } = id;
}
