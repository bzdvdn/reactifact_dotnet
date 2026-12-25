using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Reactifact.AI;

public static partial class ToolLoop
{
    private static async Task<ToolObservation> ExecuteToolWithRetryAsync(
        LLMTool tool,
        LLMToolCall call,
        RuntimeResources resources,
        ToolLoopOptions options,
        CancellationToken cancellationToken)
    {
        var maxAttempts = options.RetryToolErrors ? options.ToolRetryAttempts : 1;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var observation = await ExecuteToolAsync(tool, call, resources, cancellationToken).ConfigureAwait(false);
            observation = observation with { Attempts = attempt };
            if (observation.Ok || attempt >= maxAttempts)
            {
                if (!observation.Ok && maxAttempts > 1)
                {
                    ReactifactLog.CreateLogger(resources, "Reactifact.AI.ToolLoop").LogDebug(
                        "tool call failed tool={Tool} attempt={Attempt} max_attempts={MaxAttempts}",
                        tool.Name, attempt, maxAttempts);
                }
                return observation;
            }
            ReactifactLog.CreateLogger(resources, "Reactifact.AI.ToolLoop").LogDebug(
                "tool call retrying tool={Tool} attempt={Attempt} max_attempts={MaxAttempts}",
                tool.Name, attempt, maxAttempts);
            if (options.ToolRetryDelay > TimeSpan.Zero)
            {
                var backoff = TimeSpan.FromTicks(options.ToolRetryDelay.Ticks * (1L << (attempt - 1)));
                await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException("unreachable");
    }

    private static ToolObservation Sanitize(
        ToolObservation observation,
        LLMTool tool,
        ToolLoopOptions options)
    {
        if (options.RedactToolOutput is null)
        {
            return observation;
        }
        return observation with
        {
            Output = options.RedactToolOutput(tool, observation.Call, observation.Output),
            ModelOutput = options.RedactToolOutput(tool, observation.Call, observation.ModelOutput),
            Error = options.RedactToolOutput(tool, observation.Call, observation.Error),
        };
    }

    private static async Task<ToolObservation> ExecuteToolAsync(
        LLMTool tool,
        LLMToolCall call,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        using var activity = ReactifactTelemetry.Source.StartActivity("reactifact.tool");
        activity?.SetTag("reactifact.tool.name", tool.Name);
        if (tool.Group is not null)
        {
            activity?.SetTag("reactifact.tool.group", tool.Group);
        }
        activity?.SetTag("reactifact.tool.destructive", tool.Destructive);
        activity?.SetTag("reactifact.tool.requires_approval", tool.RequiresApproval);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await tool.Handler(
                call.ArgumentsJson,
                new ToolInvocationContext(resources, call.Id),
                cancellationToken).ConfigureAwait(false);
            var content = result as string ?? JsonSerializer.Serialize(result, JsonDefaults.Options);
            activity?.SetTag("reactifact.tool.succeeded", true);
            ReactifactTelemetry.RecordToolCall(
                tool.Name, tool.Group, tool.Destructive, tool.RequiresApproval, true, watch.Elapsed.TotalMilliseconds,
                arguments: call.ArgumentsJson, output: content);
            return new ToolObservation { Call = call, Output = content, ModelOutput = content };
        }
        catch (Exception ex)
        {
            activity?.SetTag("reactifact.tool.succeeded", false);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordToolCall(
                tool.Name, tool.Group, tool.Destructive, tool.RequiresApproval, false,
                watch.Elapsed.TotalMilliseconds, ex.Message,
                arguments: call.ArgumentsJson);
            return new ToolObservation
            {
                Call = call,
                Output = "error: " + ex.Message,
                ModelOutput = "error: " + ex.Message,
                Error = ex.Message,
            };
        }
    }

}
