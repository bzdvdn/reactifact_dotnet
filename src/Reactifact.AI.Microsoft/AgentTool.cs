using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>One discovered agent tool: its <see cref="AIFunction"/> plus catalog metadata.</summary>
public sealed class AgentTool
{
    internal AgentTool(AIFunction function, ToolAttribute attribute)
    {
        Function = function;
        Name = function.Name;
        Description = function.Description ?? "";
        Group = attribute.Group;
        Tags = attribute.Tags ?? [];
        Destructive = attribute.Destructive;
        RequiresApproval = attribute.RequiresApproval;
    }

    /// <summary>Tool name shown to the model.</summary>
    public string Name { get; }

    /// <summary>Tool description shown to the model.</summary>
    public string Description { get; }

    /// <summary>Function usable in <see cref="ChatOptions.Tools"/>.</summary>
    public AIFunction Function { get; }

    /// <summary>Optional catalog group.</summary>
    public string? Group { get; }

    /// <summary>Catalog tags.</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>True when the tool mutates external state.</summary>
    public bool Destructive { get; }

    /// <summary>True when a human must approve a call before execution.</summary>
    public bool RequiresApproval { get; }

    /// <summary>
    /// Invokes the tool, emitting a <c>reactifact.tool</c> activity on
    /// <see cref="ReactifactTelemetry.Source"/> with name, group and policy tags.
    /// </summary>
    public async ValueTask<object?> InvokeAsync(
        AIFunctionArguments? arguments = null,
        CancellationToken cancellationToken = default)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.tool");
        activity?.SetTag("reactifact.tool.name", Name);
        if (Group is not null)
        {
            activity?.SetTag("reactifact.tool.group", Group);
        }
        activity?.SetTag("reactifact.tool.destructive", Destructive);
        activity?.SetTag("reactifact.tool.requires_approval", RequiresApproval);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await Function.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
            activity?.SetTag("reactifact.tool.succeeded", true);
            ReactifactTelemetry.RecordToolCall(
                Name, Group, Destructive, RequiresApproval, true, watch.Elapsed.TotalMilliseconds,
                arguments: arguments is null ? null : JsonSerializer.Serialize(arguments, JsonDefaults.Options),
                output: result is string text ? text : result is null ? null : JsonSerializer.Serialize(result, JsonDefaults.Options));
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.tool.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordToolCall(
                Name, Group, Destructive, RequiresApproval, false, watch.Elapsed.TotalMilliseconds, ex.Message,
                arguments: arguments is null ? null : JsonSerializer.Serialize(arguments, JsonDefaults.Options));
            throw;
        }
    }
}
