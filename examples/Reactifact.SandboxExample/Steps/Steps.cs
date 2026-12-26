using System.Text.Json;
using Reactifact.Sandbox;

namespace Reactifact.SandboxExample;

/// <summary>Typed step for the sandbox example.</summary>
internal static class SandboxSteps
{
    [Node]
    public static async Task<CodeResult> RunCode(
        Artifact<CodeTask> task,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        var data = task.Data;
        var backend = resources.Require<ISandboxBackend>();
        await using var sandbox = await backend.OpenAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await sandbox.WriteFileAsync("/workspace/task.py", data.Code, cancellationToken).ConfigureAwait(false);
        var run = await sandbox.RunAsync(
            new[] { "python", "/workspace/task.py" },
            timeout: 30.0,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return new CodeResult(
            data.Title,
            run.ExitCode,
            run.Stdout,
            run.Stderr,
            run.ExitCode == 0 ? ParseOutput(run.Stdout) : null);
    }

    private static IReadOnlyDictionary<string, object?>? ParseOutput(string stdout)
    {
        try
        {
            using var document = JsonDocument.Parse(stdout);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(
                    property => property.Name,
                    property => (object?)property.Value.Clone(),
                    StringComparer.Ordinal)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
