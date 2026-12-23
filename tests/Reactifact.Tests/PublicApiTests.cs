using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Reactifact;

namespace Reactifact.Tests;

/// <summary>
/// Lightweight public API approval test: captures the exported surface of the
/// library and compares it with the committed snapshot. Regenerate the snapshot
/// intentionally with UPDATE_PUBLIC_API=1 dotnet test.
/// </summary>
public class PublicApiTests
{
    [Fact]
    public void PublicApi_Matches_Approved_Snapshot()
    {
        var path = Path.Combine(Path.GetDirectoryName(ThisFile())!, "PublicApi.approved.txt");
        var actual = Capture(typeof(Flow).Assembly);
        if (Environment.GetEnvironmentVariable("UPDATE_PUBLIC_API") == "1")
        {
            File.WriteAllText(path, actual + "\n");
            return;
        }

        Assert.True(File.Exists(path), $"Public API snapshot is missing: {path}");
        var expected = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        Assert.Equal(expected, actual);
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static string Capture(Assembly assembly)
    {
        var lines = new List<string>();
        foreach (var type in assembly.GetExportedTypes().OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            lines.Add($"type {TypeName(type)} : {TypeName(type.BaseType)}" + Interfaces(type));
            if (type.IsEnum)
            {
                foreach (var name in Enum.GetNames(type))
                {
                    lines.Add($"  enum-value {name}");
                }
                continue;
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance |
                                                 BindingFlags.Static | BindingFlags.DeclaredOnly)
                         .OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                lines.Add($"  field {(field.IsStatic ? "static " : "")}{TypeName(field.FieldType)} {field.Name}");
            }

            foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance |
                                                            BindingFlags.Static | BindingFlags.DeclaredOnly)
                         .OrderBy(c => Parameters(c.GetParameters()), StringComparer.Ordinal))
            {
                lines.Add($"  ctor ({Parameters(constructor.GetParameters())})");
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance |
                                                        BindingFlags.Static | BindingFlags.DeclaredOnly)
                         .OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                var accessors = new List<string>();
                if (property.GetMethod is { IsPublic: true })
                {
                    accessors.Add("get;");
                }
                if (property.SetMethod is { IsPublic: true })
                {
                    accessors.Add("set;");
                }
                lines.Add($"  prop {(property.GetMethod?.IsStatic == true ? "static " : "")}" +
                          $"{TypeName(property.PropertyType)} {property.Name} {{ {string.Join(" ", accessors)} }}");
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance |
                                                   BindingFlags.Static | BindingFlags.DeclaredOnly)
                         .Where(m => !m.IsSpecialName || m.Name.StartsWith("op_", StringComparison.Ordinal))
                         .OrderBy(m => m.Name, StringComparer.Ordinal)
                         .ThenBy(m => Parameters(m.GetParameters()), StringComparer.Ordinal))
            {
                var modifiers = new StringBuilder();
                if (method.IsStatic)
                {
                    modifiers.Append("static ");
                }
                if (method.IsAbstract)
                {
                    modifiers.Append("abstract ");
                }
                else if (method.IsVirtual && !method.IsFinal)
                {
                    modifiers.Append("virtual ");
                }
                var generics = method.IsGenericMethodDefinition
                    ? "<" + string.Join(", ", method.GetGenericArguments().Select(a => a.Name)) + ">"
                    : "";
                lines.Add($"  method {modifiers}{TypeName(method.ReturnType)} {method.Name}{generics}" +
                          $"({Parameters(method.GetParameters())})");
            }
        }
        return string.Join('\n', lines);
    }

    private static string Interfaces(Type type)
    {
        var interfaces = type.GetInterfaces()
            .Where(i => i != typeof(IDisposable))
            .Select(TypeName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return interfaces.Length == 0 ? "" : " | " + string.Join(", ", interfaces);
    }

    private static string Parameters(ParameterInfo[] parameters) =>
        string.Join(", ", parameters.Select(p => TypeName(p.ParameterType)));

    private static string TypeName(Type? type)
    {
        if (type is null)
        {
            return "void";
        }
        if (type.IsGenericParameter)
        {
            return type.Name;
        }
        if (type.IsArray)
        {
            return TypeName(type.GetElementType()) + "[]";
        }
        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var name = (definition.FullName ?? definition.Name).Replace('+', '.');
            name = name[..name.IndexOf('`')];
            return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>";
        }
        return (type.FullName ?? type.Name).Replace('+', '.');
    }
}
