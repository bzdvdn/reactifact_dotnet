namespace Reactifact;

/// <summary>
/// Forces an unbound node parameter to be resolved as an implicit artifact from
/// the current context, skipping the service lookup (Python typed artifact
/// parameter semantics). Without this attribute an unbound parameter tries
/// <see cref="RuntimeResources"/> first and then falls back to the context.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class FromContextAttribute : Attribute
{
}
