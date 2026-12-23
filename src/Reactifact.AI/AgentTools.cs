using System.Reflection;
using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>Helpers for declaring typed tools callable by a chat model.</summary>
public static class AgentTools
{
    /// <summary>Wraps a delegate as an <see cref="AIFunction"/> usable in <see cref="ChatOptions.Tools"/>.</summary>
    /// <param name="handler">Tool delegate whose parameters and return value define the tool schema.</param>
    /// <param name="name">Optional tool name; defaults to the delegate method name.</param>
    /// <param name="description">Optional tool description shown to the model.</param>
    public static AIFunction Function(Delegate handler, string? name = null, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AIFunctionFactory.Create(handler, name ?? handler.Method.Name, description ?? "", null);
    }

    /// <summary>
    /// Discovers <see cref="ToolAttribute"/> methods on a target object (the C#
    /// equivalent of Python's <c>@tool</c> decorator). Parameters marked with
    /// <see cref="InjectedAttribute"/> are excluded from the JSON schema and
    /// resolved from <paramref name="resources"/> at invocation time.
    /// </summary>
    /// <param name="target">Object whose public methods are scanned (instance and static).</param>
    /// <param name="resources">Optional resource registry for <see cref="InjectedAttribute"/> parameters.</param>
    public static IReadOnlyList<AgentTool> FromObject(object target, RuntimeResources? resources = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var type = target.GetType();
        var tools = new List<AgentTool>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
        {
            var attribute = method.GetCustomAttribute<ToolAttribute>();
            if (attribute is null)
            {
                continue;
            }
            if (method.ContainsGenericParameters)
            {
                throw new InvalidOperationException($"tool method '{method.Name}' cannot be generic");
            }
            var toolName = string.IsNullOrWhiteSpace(attribute.Name) ? method.Name : attribute.Name!;
            if (!names.Add(toolName))
            {
                throw new InvalidOperationException($"duplicate tool name '{toolName}' on {type.FullName}");
            }
            var options = new AIFunctionFactoryOptions
            {
                Name = toolName,
                Description = string.IsNullOrWhiteSpace(attribute.Description) ? method.Name : attribute.Description,
                SerializerOptions = JsonDefaults.Options,
                ConfigureParameterBinding = parameter =>
                {
                    if (parameter.GetCustomAttribute<InjectedAttribute>() is null)
                    {
                        return default;
                    }
                    return new AIFunctionFactoryOptions.ParameterBindingOptions
                    {
                        ExcludeFromSchema = true,
                        BindParameter = (_, _) =>
                        {
                            return resources?.GetService(parameter.ParameterType)
                                   ?? throw new MissingResourceException(parameter.ParameterType);
                        },
                    };
                },
            };
            var function = AIFunctionFactory.Create(method, method.IsStatic ? null : target, options);
            tools.Add(new AgentTool(function, attribute));
        }
        return tools;
    }
}
