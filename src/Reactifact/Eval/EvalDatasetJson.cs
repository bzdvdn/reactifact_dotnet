using System.Text.Json;

namespace Reactifact;

/// <summary>Loads and saves <see cref="EvalDataset{TInput, TExpected}"/> from typed JSON or JSONL files.</summary>
public static class EvalDatasetJson
{
    /// <summary>Loads a dataset from a <c>.json</c> file or line-delimited <c>.jsonl</c>/<c>.ndjson</c> file.</summary>
    public static EvalDataset<TInput, TExpected> Load<TInput, TExpected>(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"eval dataset file not found: {path}", fullPath);
        }
        var text = File.ReadAllText(fullPath);
        var extension = Path.GetExtension(fullPath).ToLowerInvariant();
        var name = Path.GetFileNameWithoutExtension(fullPath);
        return extension is ".jsonl" or ".ndjson"
            ? ParseJsonl<TInput, TExpected>(text, name)
            : Parse<TInput, TExpected>(text, name);
    }

    /// <summary>Parses a JSON dataset (<c>{"name","cases"|"examples"}</c> or a bare array).</summary>
    public static EvalDataset<TInput, TExpected> Parse<TInput, TExpected>(string json, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        JsonElement rows;
        var datasetName = name ?? "";
        if (root.ValueKind == JsonValueKind.Array)
        {
            rows = root;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
            {
                datasetName = nameElement.GetString() ?? datasetName;
            }
            if (!root.TryGetProperty("cases", out rows) && !root.TryGetProperty("examples", out rows))
            {
                throw new InvalidDataException("eval dataset JSON object must contain 'cases' or 'examples'");
            }
            if (rows.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("eval dataset 'cases' must be a JSON array");
            }
        }
        else
        {
            throw new InvalidDataException("eval dataset JSON must be an object or array");
        }
        var cases = ReadRows<TInput, TExpected>(rows);
        if (string.IsNullOrWhiteSpace(datasetName))
        {
            datasetName = "dataset";
        }
        return new EvalDataset<TInput, TExpected>(datasetName, cases);
    }

    /// <summary>Parses line-delimited JSON (one case object per line).</summary>
    public static EvalDataset<TInput, TExpected> ParseJsonl<TInput, TExpected>(string text, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var cases = new List<EvalCase<TInput, TExpected>>();
        var index = 0;
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }
            using var document = JsonDocument.Parse(trimmed);
            cases.Add(ReadCase<TInput, TExpected>(document.RootElement, index++));
        }
        return new EvalDataset<TInput, TExpected>(string.IsNullOrWhiteSpace(name) ? "dataset" : name, cases);
    }

    /// <summary>Serializes a dataset to the canonical JSON form (and optional file).</summary>
    public static string ToJson<TInput, TExpected>(EvalDataset<TInput, TExpected> dataset, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var payload = new Dictionary<string, object?>
        {
            ["name"] = dataset.Name,
            ["cases"] = dataset.Cases.Select(evalCase => new Dictionary<string, object?>
            {
                ["id"] = evalCase.Id,
                ["input"] = evalCase.Input,
                ["expected"] = evalCase.Expected,
            }).ToArray(),
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
        if (path is not null)
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(fullPath, json + "\n");
        }
        return json;
    }

    /// <summary>Saves a dataset as JSON, or as JSONL when the path ends with <c>.jsonl</c>/<c>.ndjson</c>.</summary>
    public static void Save<TInput, TExpected>(EvalDataset<TInput, TExpected> dataset, string path)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var extension = Path.GetExtension(fullPath).ToLowerInvariant();
        if (extension is ".jsonl" or ".ndjson")
        {
            var lines = dataset.Cases.Select(evalCase => JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["id"] = evalCase.Id,
                ["input"] = evalCase.Input,
                ["expected"] = evalCase.Expected,
            }, JsonDefaults.Options));
            File.WriteAllText(fullPath, string.Join("\n", lines) + "\n");
            return;
        }
        ToJson(dataset, fullPath);
    }

    private static List<EvalCase<TInput, TExpected>> ReadRows<TInput, TExpected>(JsonElement rows) =>
        rows.EnumerateArray().Select((row, index) => ReadCase<TInput, TExpected>(row, index)).ToList();

    private static EvalCase<TInput, TExpected> ReadCase<TInput, TExpected>(JsonElement row, int index)
    {
        if (row.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"eval case at index {index} must be a JSON object");
        }
        var id = ReadString(row, "id") ?? ReadString(row, "caseId") ?? ReadString(row, "case_id") ?? $"case-{index + 1}";
        if (!TryProperty(row, "input", out var inputElement) &&
            !TryProperty(row, "inputs", out inputElement))
        {
            throw new InvalidDataException($"eval case '{id}' is missing 'input'");
        }
        if (!TryProperty(row, "expected", out var expectedElement) &&
            !TryProperty(row, "expected_output", out expectedElement) &&
            !TryProperty(row, "reference_outputs", out expectedElement) &&
            !TryProperty(row, "outputs", out expectedElement))
        {
            throw new InvalidDataException($"eval case '{id}' is missing 'expected'");
        }
        var input = inputElement.Deserialize<TInput>(JsonDefaults.Options);
        var expected = expectedElement.Deserialize<TExpected>(JsonDefaults.Options);
        return new EvalCase<TInput, TExpected>(id, input!, expected!);
    }

    private static bool TryProperty(JsonElement row, string name, out JsonElement value)
    {
        if (row.TryGetProperty(name, out value))
        {
            return true;
        }
        foreach (var property in row.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? ReadString(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
