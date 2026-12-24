using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>
/// Frozen fixture set; <see cref="ManifestSha256"/> is the pre-registration
/// commitment. Hashing the manifest makes fixture selection auditable, but
/// does not make it representative.
/// </summary>
public sealed record FixtureManifest
{
    /// <summary>Manifest schema version.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Fixture cases in declaration order.</summary>
    public IReadOnlyList<FixtureCase> Cases { get; init; } = [];

    /// <summary>Author/curator of the fixture selection, separate from the extractor author.</summary>
    public string AuthoredBy { get; init; } = "";

    /// <summary>Falsifiable scope statement for the fixture set.</summary>
    public string Scope { get; init; } = "";

    /// <summary>Arbitrary JSON-safe manifest metadata.</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();

    /// <summary>SHA-256 over the canonical manifest (cases, curator, scope and metadata).</summary>
    [JsonIgnore]
    public string ManifestSha256 => Digest();

    /// <summary>Computes the canonical manifest digest.</summary>
    public string Digest()
    {
        var payload = new Dictionary<string, object?>
        {
            ["schemaVersion"] = SchemaVersion,
            ["cases"] = Cases.Select(item => new Dictionary<string, object?>
            {
                ["id"] = item.Id,
                ["inputSha256"] = item.InputSha256,
                ["expected"] = item.Expected,
                ["metadata"] = item.Metadata,
            }).ToArray(),
            ["authoredBy"] = AuthoredBy,
            ["scope"] = Scope,
            ["metadata"] = Metadata,
        };
        return Hashing.ContentHash(payload);
    }

    /// <summary>Returns the manifest as a JSON-safe dictionary including its digest.</summary>
    public Dictionary<string, object?> ToDictionary()
    {
        var payload = new Dictionary<string, object?>
        {
            ["schemaVersion"] = SchemaVersion,
            ["cases"] = Cases.Select(item => new Dictionary<string, object?>
            {
                ["id"] = item.Id,
                ["inputSha256"] = item.InputSha256,
                ["expected"] = item.Expected,
                ["metadata"] = item.Metadata,
            }).ToArray(),
            ["authoredBy"] = AuthoredBy,
            ["scope"] = Scope,
            ["metadata"] = Metadata,
            ["manifestSha256"] = ManifestSha256,
        };
        return payload;
    }

    /// <summary>Writes the manifest JSON (including its digest) to <paramref name="path"/>.</summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var options = new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true };
        File.WriteAllText(fullPath, JsonSerializer.Serialize(ToDictionary(), options) + "\n");
    }

    /// <summary>Loads a manifest from JSON and recomputes its digest.</summary>
    public static FixtureManifest Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<FixtureManifest>(json, JsonDefaults.Options)
               ?? throw new JsonException("fixture manifest JSON is null");
    }
}
