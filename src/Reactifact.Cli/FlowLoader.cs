using System.Reflection;
using System.Runtime.Loader;

namespace Reactifact.Cli;

internal sealed record LoadedFlow(Application Application, CompiledFlow Compiled, Assembly Assembly);

internal static class FlowLoader
{
    public static LoadedFlow Load(string assemblyPath, string typeName, string? memberName)
    {
        var assembly = AssemblyMemberAccess.LoadAssembly(assemblyPath);
        var type = AssemblyMemberAccess.ResolveType(assembly, typeName);
        object? raw;
        if (memberName is not null)
        {
            if (!AssemblyMemberAccess.TryReadMember(type, memberName, out var value))
            {
                throw new CliUsageException($"public static member '{memberName}' not found on {type.FullName}");
            }
            raw = AssemblyMemberAccess.Unwrap(value);
        }
        else
        {
            var candidates = FindCandidates(type);
            if (candidates.Count == 0)
            {
                throw new CliUsageException(
                    $"no public static property/field/method returning Application, CompiledFlow or Flow found on {type.FullName}; pass --member");
            }
            if (candidates.Count > 1)
            {
                var applications = candidates.Where(candidate => AssemblyMemberAccess.Unwrap(candidate.Value) is Application).ToList();
                if (applications.Count == 1)
                {
                    candidates = applications;
                }
                else
                {
                    throw new CliUsageException(
                        $"ambiguous members on {type.FullName}: {string.Join(", ", candidates.Select(candidate => candidate.Name))}; pass --member");
                }
            }
            raw = AssemblyMemberAccess.Unwrap(candidates[0].Value);
        }
        return raw switch
        {
            Application application => new LoadedFlow(application, application.Pipeline, assembly),
            CompiledFlow compiled => new LoadedFlow(compiled.CreateApplication(), compiled, assembly),
            Flow flow => Compile(flow, assembly),
            _ => throw new CliUsageException(
                "member did not return Application, CompiledFlow or Flow"),
        };
    }

    private static LoadedFlow Compile(Flow flow, Assembly assembly)
    {
        var compiled = flow.Compile();
        return new LoadedFlow(compiled.CreateApplication(), compiled, assembly);
    }

    private static List<(string Name, object? Value)> FindCandidates(Type type)
    {
        var candidates = new List<(string Name, object? Value)>();
        foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Static))
        {
            switch (member)
            {
                case PropertyInfo { GetMethod: not null } property
                    when property.GetIndexParameters().Length == 0 && IsFlowType(property.PropertyType):
                    candidates.Add((property.Name, ReadMember(type, property.Name)));
                    break;
                case FieldInfo field when IsFlowType(field.FieldType):
                    candidates.Add((field.Name, field.GetValue(null)));
                    break;
                case MethodInfo { IsGenericMethod: false } method
                    when method.GetParameters().Length == 0 && IsFlowType(method.ReturnType):
                    candidates.Add((method.Name, ReadMember(type, method.Name)));
                    break;
            }
        }
        return candidates
            .GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
    }

    private static bool IsFlowType(Type type) =>
        type == typeof(Application) || type == typeof(CompiledFlow) || type == typeof(Flow);

    private static object? ReadMember(Type type, string name) =>
        AssemblyMemberAccess.TryReadMember(type, name, out var value) ? value : null;
}
