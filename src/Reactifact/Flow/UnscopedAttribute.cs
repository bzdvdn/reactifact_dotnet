namespace Reactifact;

/// <summary>
/// Marks an implicit node input parameter as an unscoped context artifact: the
/// artifact is resolved from the whole context instead of being correlated with
/// the node's trigger scope, skipping service lookup (Python
/// <c>Annotated[T, Unscoped()]</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class UnscopedAttribute : Attribute
{
}
