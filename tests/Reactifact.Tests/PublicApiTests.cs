using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Reactifact;

namespace Reactifact.Tests;

/// <summary>
/// Lightweight public API approval tests: capture the exported surface of every
/// published library assembly and compare it with the committed snapshots.
/// Regenerate snapshots intentionally with
/// <c>UPDATE_PUBLIC_API=1 dotnet test --filter PublicApiTests</c>.
/// </summary>
public class PublicApiTests
{
    public static readonly string[] SnapshotNames =
    [
        "Reactifact",
        "Reactifact.AI",
        "Reactifact.Sandbox",
        "Reactifact.Mcp",
        "Reactifact.Mcp.AspNetCore",
        "Reactifact.Masking",
        "Reactifact.Masking.Sqlite",
        "Reactifact.AI.Microsoft",
        "Reactifact.AspNetCore",
        "Reactifact.AspNetCore.Dashboard",
        "Reactifact.Hosting",
        "Reactifact.A2A",
        "Reactifact.A2A.AspNetCore",
        "Reactifact.Logging",
        "Reactifact.Sqlite",
        "Reactifact.Postgres",
        "Reactifact.Knowledge.Postgres",
        "Reactifact.Knowledge",
        "Reactifact.Knowledge.Sqlite",
        "Reactifact.Knowledge.Cloud",
        "Reactifact.Knowledge.AspNetCore",
        "Reactifact.Cli",
        "Reactifact.Knowledge.Cli",
    ];

    public static IEnumerable<object[]> Snapshots() => SnapshotNames.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(Snapshots))]
    public void PublicApi_Matches_Approved_Snapshot(string name)
    {
        var assembly = Resolve(name);
        var path = Path.Combine(Path.GetDirectoryName(ThisFile())!, SnapshotFile(name));
        var actual = Capture(assembly);
        if (Environment.GetEnvironmentVariable("UPDATE_PUBLIC_API") == "1")
        {
            File.WriteAllText(path, actual + "\n");
            return;
        }

        Assert.True(File.Exists(path), $"Public API snapshot is missing: {path}");
        var expected = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
        Assert.Equal(expected, actual);
    }

    private static Assembly Resolve(string name) => name switch
    {
        "Reactifact" => typeof(Flow).Assembly,
        "Reactifact.AI" => typeof(Reactifact.AI.LLMToolCall).Assembly,
        "Reactifact.Sandbox" => typeof(Reactifact.Sandbox.SandboxResult).Assembly,
        "Reactifact.Mcp" => typeof(Reactifact.Mcp.McpToolResult).Assembly,
        "Reactifact.Mcp.AspNetCore" => typeof(Reactifact.Mcp.AspNetCore.McpHttpEndpointOptions).Assembly,
        "Reactifact.Masking" => typeof(Reactifact.Masking.DictionaryDetector).Assembly,
        "Reactifact.Masking.Sqlite" => typeof(Reactifact.Masking.Sqlite.SqliteDictionaryDetector).Assembly,
        "Reactifact.AI.Microsoft" => typeof(Reactifact.AI.FakeChatClient).Assembly,
        "Reactifact.AspNetCore" => typeof(Reactifact.AspNetCore.ReactifactApiOptions).Assembly,
        "Reactifact.AspNetCore.Dashboard" => typeof(Reactifact.AspNetCore.ReactifactPagesEndpointExtensions).Assembly,
        "Reactifact.Hosting" => typeof(Reactifact.Hosting.ReactifactOptions).Assembly,
        "Reactifact.A2A" => typeof(Reactifact.A2A.A2AClient).Assembly,
        "Reactifact.A2A.AspNetCore" => typeof(Reactifact.A2A.A2AEndpointExtensions).Assembly,
        "Reactifact.Logging" => typeof(Reactifact.Logging.LoggingHandle).Assembly,
        "Reactifact.Sqlite" => typeof(Reactifact.Sqlite.SqliteTraceStore).Assembly,
        "Reactifact.Postgres" => typeof(Reactifact.Postgres.PostgresTraceStore).Assembly,
        "Reactifact.Knowledge.Postgres" => typeof(Reactifact.Knowledge.Postgres.PgVectorIndex).Assembly,
        "Reactifact.Knowledge" => typeof(Reactifact.Knowledge.KnowledgePipeline).Assembly,
        "Reactifact.Knowledge.Sqlite" => typeof(Reactifact.Knowledge.SqliteIndex).Assembly,
        "Reactifact.Knowledge.Cloud" => typeof(Reactifact.Knowledge.Cloud.S3Connector).Assembly,
        "Reactifact.Knowledge.AspNetCore" => typeof(Reactifact.Knowledge.AspNetCore.KnowledgeEndpointExtensions).Assembly,
        "Reactifact.Cli" => Assembly.Load("Reactifact.Cli"),
        "Reactifact.Knowledge.Cli" => typeof(Reactifact.Knowledge.Cli.KnowledgeCliApp).Assembly,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "unknown assembly"),
    };

    private static string SnapshotFile(string name) =>
        name == "Reactifact" ? "PublicApi.approved.txt" : $"PublicApi.{name}.approved.txt";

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
