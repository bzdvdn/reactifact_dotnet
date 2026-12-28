using System.Reflection;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>Creates framework-owned <see cref="LLMTool"/> instances from delegates or <see cref="ToolAttribute"/> methods.</summary>
public static class LLMTools
{
    /// <summary>Wraps a delegate as an <see cref="LLMTool"/> with a JSON schema generated from its parameters.</summary>
    public static LLMTool Function(
        Delegate handler,
        string? name = null,
        string? description = null,
        string? group = null,
        bool destructive = false,
        bool requiresApproval = false,
        string? progress = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var method = handler.Method;
        var parameters = method.GetParameters();
        var injected = new HashSet<ParameterInfo>();
        var schema = LLMToolSchema.BuildObjectSchema(parameters, injected);
        var toolName = name ?? method.Name;
        return new LLMTool
        {
            Name = toolName,
            Description = description ?? "",
            ParametersSchema = schema,
            Group = group,
            Destructive = destructive,
            RequiresApproval = requiresApproval,
            Progress = progress ?? "",
            Handler = async (argumentsJson, context, cancellationToken) =>
            {
                var positional = ParseArguments(argumentsJson, parameters, injected, context.Resources, cancellationToken);
                var result = handler.DynamicInvoke(positional);
                return await AwaitResultAsync(result, cancellationToken).ConfigureAwait(false);
            },
        };
    }

    /// <summary>
    /// Discovers <see cref="ToolAttribute"/> methods on a target object and
    /// converts them into framework-owned <see cref="LLMTool"/> instances.
    /// Parameters marked with <see cref="InjectedAttribute"/> are excluded from
    /// the JSON schema and resolved from resources at invocation time.
    /// </summary>
    public static IReadOnlyList<LLMTool> FromObject(object target, RuntimeResources? resources = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var type = target.GetType();
        var tools = new List<LLMTool>();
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
            var rawName = method.Name;
            if (method.GetCustomAttribute<System.Runtime.CompilerServices.CompilerGeneratedAttribute>() is not null ||
                rawName.StartsWith('<'))
            {
                continue;
            }
            var toolName = string.IsNullOrWhiteSpace(attribute.Name) ? method.Name : attribute.Name!;
            if (!names.Add(toolName))
            {
                throw new InvalidOperationException($"duplicate tool name '{toolName}' on {type.FullName}");
            }
            var parameters = method.GetParameters();
            var injected = parameters
                .Where(parameter => parameter.GetCustomAttribute<InjectedAttribute>() is not null)
                .ToHashSet();
            var schema = LLMToolSchema.BuildObjectSchema(parameters, injected);
            var capturedResources = resources;
            tools.Add(new LLMTool
            {
                Name = toolName,
                Description = string.IsNullOrWhiteSpace(attribute.Description) ? method.Name : attribute.Description,
                ParametersSchema = schema,
                Group = attribute.Group,
                Tags = attribute.Tags ?? [],
                Destructive = attribute.Destructive,
                RequiresApproval = attribute.RequiresApproval,
                Title = attribute.Title,
                Keywords = attribute.Keywords ?? [],
                WhenToUse = attribute.WhenToUse,
                SchemaVersion = string.IsNullOrWhiteSpace(attribute.SchemaVersion) ? "1" : attribute.SchemaVersion,
                MaxObservationChars = attribute.MaxObservationChars > 0 ? attribute.MaxObservationChars : null,
                Progress = attribute.Progress ?? "",
                Mutating = attribute.Mutating,
                Handler = async (argumentsJson, context, cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var effective = context.Resources ?? capturedResources ?? new RuntimeResources();
                    var positional = ParseArguments(argumentsJson, parameters, injected, effective, cancellationToken);
                    var result = method.Invoke(method.IsStatic ? null : target, positional);
                    return await AwaitResultAsync(result, cancellationToken).ConfigureAwait(false);
                },
            });
        }
        return tools;
    }

    private static object?[] ParseArguments(
        string argumentsJson,
        ParameterInfo[] parameters,
        ISet<ParameterInfo> injected,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("tool arguments must be a JSON object");
        }
        var positional = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (injected.Contains(parameter))
            {
                var resolved = resources.GetService(parameter.ParameterType);
                if (resolved is null)
                {
                    if (parameter.HasDefaultValue)
                    {
                        resolved = JsonValueReader.ConvertDefault(parameter);
                    }
                    else if (!parameter.ParameterType.IsValueType ||
                             Nullable.GetUnderlyingType(parameter.ParameterType) is not null)
                    {
                        resolved = null;
                    }
                    else
                    {
                        throw new MissingResourceException(parameter.ParameterType);
                    }
                }
                positional[i] = resolved;
                continue;
            }
            if (parameter.ParameterType == typeof(CancellationToken))
            {
                positional[i] = cancellationToken;
                continue;
            }
            var jsonName = JsonNamingPolicy.CamelCase.ConvertName(parameter.Name ?? $"arg{parameter.Position}");
            if (JsonValueReader.TryGetProperty(root, jsonName, out var value) ||
                JsonValueReader.TryGetProperty(root, parameter.Name ?? "", out value))
            {
                positional[i] = JsonSerializer.Deserialize(value.GetRawText(), parameter.ParameterType, JsonDefaults.Options);
                continue;
            }
            if (parameter.HasDefaultValue)
            {
                positional[i] = JsonValueReader.ConvertDefault(parameter);
                continue;
            }
            if (!parameter.ParameterType.IsValueType || Nullable.GetUnderlyingType(parameter.ParameterType) is not null)
            {
                positional[i] = null;
                continue;
            }
            throw new InvalidOperationException($"missing required tool argument '{jsonName}'");
        }
        return positional;
    }

    private static async ValueTask<object?> AwaitResultAsync(object? result, CancellationToken cancellationToken)
    {
        switch (result)
        {
            case ValueTask valueTask:
                await valueTask.ConfigureAwait(false);
                return null;
            case Task task:
                await task.ConfigureAwait(false);
                var taskType = task.GetType();
                return taskType.IsGenericType ? taskType.GetProperty("Result")!.GetValue(task) : null;
            default:
                return result;
        }
    }
}
