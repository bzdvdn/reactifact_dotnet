using System.Reflection;

namespace Reactifact;

/// <summary>Dynamic proxy that throws a configured exception from every interface call.</summary>
internal class FaultingDispatchProxy : DispatchProxy
{
    internal Exception? Fault { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        throw Fault ?? new InvalidOperationException("fault injection");
}
