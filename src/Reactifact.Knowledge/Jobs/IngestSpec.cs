namespace Reactifact.Knowledge;

/// <summary>A serializable instruction to run one knowledge source.</summary>
public sealed record IngestSpec
{
    /// <summary>Registered source id to ingest.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Skip unchanged documents when true.</summary>
    public bool Incremental { get; init; } = true;
    /// <summary>Optional doc-store path.</summary>
    public string? StatePath { get; init; }
    /// <summary>Optional batch size.</summary>
    public int? BatchSize { get; init; }

    /// <summary>Converts the spec into a JSON-friendly dictionary.</summary>
    public Dictionary<string, object?> ToDictionary() => new()
    {
        ["source_id"] = SourceId,
        ["incremental"] = Incremental,
        ["state_path"] = StatePath,
        ["batch_size"] = BatchSize,
    };

    /// <summary>Builds a spec from a JSON-friendly dictionary.</summary>
    public static IngestSpec FromDictionary(IReadOnlyDictionary<string, object?> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var source = value.TryGetValue("source_id", out var rawSource) ? Convert.ToString(rawSource, System.Globalization.CultureInfo.InvariantCulture) : null;
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ConfigException("IngestSpec requires a non-empty source_id");
        }
        static bool ToBool(object? raw) => raw switch
        {
            null => true,
            bool flag => flag,
            string text => !(text.Equals("0", StringComparison.OrdinalIgnoreCase) ||
                             text.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                             text.Equals("no", StringComparison.OrdinalIgnoreCase)),
            _ => Convert.ToBoolean(raw, System.Globalization.CultureInfo.InvariantCulture),
        };
        string? statePath = value.TryGetValue("state_path", out var rawPath) && rawPath is not null
            ? Convert.ToString(rawPath, System.Globalization.CultureInfo.InvariantCulture)
            : null;
        int? batchSize = null;
        if (value.TryGetValue("batch_size", out var rawBatch) && rawBatch is not null)
        {
            batchSize = Convert.ToInt32(rawBatch, System.Globalization.CultureInfo.InvariantCulture);
        }
        return new IngestSpec
        {
            SourceId = source!,
            Incremental = value.ContainsKey("incremental") ? ToBool(value["incremental"]) : true,
            StatePath = string.IsNullOrWhiteSpace(statePath) ? null : statePath,
            BatchSize = batchSize,
        };
    }
}
