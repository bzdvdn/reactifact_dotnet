using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>One seed artifact stored in a <see cref="TraceScenario"/>.</summary>
/// <param name="DataType">Stable artifact type id.</param>
/// <param name="ArtifactId">Original artifact id, or empty for inferred seeds.</param>
/// <param name="Data">JSON payload of the seed.</param>
public sealed record TraceScenarioSeed(
    [property: JsonPropertyName("data_type")] string DataType,
    [property: JsonPropertyName("artifact_id")] string ArtifactId,
    [property: JsonPropertyName("data")] JsonElement Data);
