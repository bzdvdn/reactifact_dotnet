namespace Reactifact.AI;

/// <summary>
/// Marks a tool method parameter as injected from <see cref="RuntimeResources"/>
/// instead of being exposed to the model in the JSON schema.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class InjectedAttribute : Attribute
{
}
