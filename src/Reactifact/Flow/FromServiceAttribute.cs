namespace Reactifact;

/// <summary>Forces a node method parameter to resolve as a service/resource instead of an input.</summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class FromServiceAttribute : Attribute
{
}
