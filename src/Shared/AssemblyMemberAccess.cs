using System.Reflection;
using System.Runtime.Loader;

namespace Reactifact.Cli;

/// <summary>Shared assembly/type/member resolution helpers for the CLI tools.</summary>
internal static class AssemblyMemberAccess
{
    public static Assembly LoadAssembly(string assemblyPath)
    {
        var fullPath = Path.GetFullPath(assemblyPath);
        if (!File.Exists(fullPath))
        {
            throw new CliUsageException($"assembly not found: {assemblyPath}");
        }
        try
        {
            return AppDomain.CurrentDomain.GetAssemblies()
                       .FirstOrDefault(candidate =>
                           !candidate.IsDynamic &&
                           string.Equals(candidate.Location, fullPath, StringComparison.OrdinalIgnoreCase))
                   ?? AssemblyLoadContext.Default.LoadFromAssemblyPath(fullPath);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException)
        {
            throw new CliUsageException($"cannot load assembly '{assemblyPath}': {ex.Message}");
        }
    }

    public static Type ResolveType(Assembly assembly, string typeName)
    {
        var type = assembly.GetType(typeName, throwOnError: false);
        if (type is not null)
        {
            return type;
        }
        var matches = assembly.GetTypes()
            .Where(candidate => string.Equals(candidate.Name, typeName, StringComparison.Ordinal) ||
                                string.Equals(candidate.FullName, typeName, StringComparison.Ordinal))
            .ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            > 1 => throw new CliUsageException($"type name '{typeName}' is ambiguous; use the full name"),
            _ => throw new CliUsageException($"type '{typeName}' not found"),
        };
    }

    public static bool TryReadMember(Type type, string name, out object? value)
    {
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
        if (property is not null && property.GetIndexParameters().Length == 0 && property.GetMethod is not null)
        {
            value = property.GetValue(null);
            return true;
        }
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Static);
        if (field is not null)
        {
            value = field.GetValue(null);
            return true;
        }
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
        if (method is not null && method.ReturnType != typeof(void))
        {
            value = method.Invoke(null, null);
            return true;
        }
        value = null;
        return false;
    }

    public static object? Unwrap(object? value)
    {
        if (value is TargetInvocationException { InnerException: not null } wrapper)
        {
            throw new InvalidOperationException(wrapper.InnerException.Message, wrapper.InnerException);
        }
        return value;
    }
}
