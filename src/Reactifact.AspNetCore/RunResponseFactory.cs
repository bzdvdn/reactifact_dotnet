using System.Text.Json;

namespace Reactifact.AspNetCore;

/// <summary>Builds HTTP response DTOs from run results.</summary>
internal static class RunResponseFactory
{
    public static RunResponse From(Application application, RunResult result, bool includeTrace) => new()
    {
        Flow = application.Name,
        Outcome = result.Outcome,
        Hash = result.Hash,
        Runs = result.Runs,
        Iterations = result.Iterations,
        Errors = result.Errors,
        DurationMs = result.Duration.TotalMilliseconds,
        Artifacts = result.Context.ListAll()
            .Select(artifact => new ArtifactResponse
            {
                Id = artifact.Id,
                Type = artifact.TypeId,
                Version = artifact.Version,
                Sha256 = artifact.ContentHash,
                Data = JsonSerializer.SerializeToElement(artifact.Data, artifact.DataType, JsonDefaults.Options),
            })
            .ToArray(),
        Relations = result.Context.Relations(),
        Trace = includeTrace ? result.Trace : null,
    };
}
