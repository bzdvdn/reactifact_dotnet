using System.Reflection;
using System.Runtime.Loader;
using Reactifact.Cli;
using Reactifact.Knowledge;

namespace Reactifact.Knowledge.Cli;

internal static class KnowledgeRegistryLoader
{
    public static IPipelineRegistry Load(string assemblyPath, string typeName, string? memberName)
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
        else if (typeof(IPipelineRegistry).IsAssignableFrom(type) && !type.IsAbstract)
        {
            try
            {
                raw = Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                throw new CliUsageException($"cannot create registry '{type.FullName}': {ex.Message}");
            }
        }
        else
        {
            var candidates = type.GetMembers(BindingFlags.Public | BindingFlags.Static)
                .Where(member => member switch
                {
                    PropertyInfo property => property.GetMethod is not null && property.GetIndexParameters().Length == 0 &&
                                             IsRegistryType(property.PropertyType),
                    FieldInfo field => IsRegistryType(field.FieldType),
                    MethodInfo method => !method.IsSpecialName && !method.IsGenericMethod &&
                                         method.GetParameters().Length == 0 &&
                                         IsRegistryType(method.ReturnType),
                    _ => false,
                })
                .Select(member => member.Name)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (candidates.Length == 0)
            {
                throw new CliUsageException(
                    $"no public registry found on {type.FullName}; implement IPipelineRegistry or expose a static member and pass --member");
            }
            if (candidates.Length > 1)
            {
                throw new CliUsageException(
                    $"ambiguous registry members on {type.FullName}: {string.Join(", ", candidates)}; pass --member");
            }
            AssemblyMemberAccess.TryReadMember(type, candidates[0], out var value);
            raw = AssemblyMemberAccess.Unwrap(value);
        }
        return raw switch
        {
            IPipelineRegistry registry => registry,
            IEnumerable<KeyValuePair<string, Func<KnowledgePipeline>>> factories =>
                new DictionaryPipelineRegistry(factories.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)),
            _ => throw new CliUsageException("registry member did not return IPipelineRegistry or a dictionary of pipeline factories"),
        };
    }

    private static bool IsRegistryType(Type type) =>
        typeof(IPipelineRegistry).IsAssignableFrom(type) ||
        typeof(IEnumerable<KeyValuePair<string, Func<KnowledgePipeline>>>).IsAssignableFrom(type);
}
