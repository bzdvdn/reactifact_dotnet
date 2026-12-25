using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Reactifact;

/// <summary>
/// Answer provenance and reproducibility receipts: builds a self-contained
/// report of the answer, its provenance chain, per-artifact hashes, relation
/// edges, source locators, capture receipts, replay provenance and version
/// markers, exportable as JSON or Markdown.
/// </summary>
public static class Audit
{
    /// <summary>Hash algorithm used for state and content fingerprints.</summary>
    public const string HashAlgorithm = "sha256";

    /// <summary>Canonicalization tag used by the default .NET hashing profile.</summary>
    public const string CanonicalizationVersion = CanonicalJson.DefaultVersion;

    /// <summary>Exact canonical state fields covered by the context hash.</summary>
    public const string ContextHashScope =
        "state: context.version + sorted artifacts (id, type, version, content_sha256) + " +
        "sorted relations (source, relation, target); excludes timestamps and code/model/prompt/policy versions";

    /// <summary>Registers a named canonicalizer so old receipts stay re-verifiable.</summary>
    public static void RegisterCanonicalizer(string version, Func<object?, string> canonicalizer) =>
        CanonicalJson.RegisterCanonicalizer(version, canonicalizer);

    /// <summary>Returns the canonical content hash of a value.</summary>
    public static string DataHash(object? value) => ContextHashing.DataHash(value);

    /// <summary>Returns the canonical content hash under a named canonicalization profile.</summary>
    public static string DataHash(object? value, string canonicalization) =>
        ContextHashing.DataHash(value, canonicalization);

    /// <summary>Returns the canonical content hash of an artifact payload (type and id excluded).</summary>
    public static string ArtifactHash(IArtifact artifact) => ContextHashing.ArtifactHash(artifact);

    /// <summary>Returns the canonical content hash of an artifact payload under a named canonicalization.</summary>
    public static string ArtifactHash(IArtifact artifact, string canonicalization) =>
        ContextHashing.ArtifactHash(artifact, canonicalization);

    /// <summary>Returns the SHA-256 fingerprint of the canonical context state.</summary>
    public static string ContextHash(Context context) => ContextHashing.ContextHash(context);

    /// <summary>Returns the SHA-256 fingerprint of the canonical context state under a named canonicalization.</summary>
    public static string ContextHash(Context context, string canonicalization) =>
        ContextHashing.ContextHash(context, canonicalization);

    /// <summary>
    /// Deployment code version for receipts: <c>REACTIFACT_CODE_VERSION</c>
    /// when set, otherwise the package informational version.
    /// </summary>
    public static string DefaultCodeVersion()
    {
        var configured = Environment.GetEnvironmentVariable("REACTIFACT_CODE_VERSION")?.Trim();
        if (!string.IsNullOrEmpty(configured))
        {
            return configured;
        }
        return Capture.PackageVersion();
    }

    /// <summary>
    /// Whether the deployed code tree was dirty from
    /// <c>REACTIFACT_CODE_VERSION_DIRTY</c>; null when unknown.
    /// </summary>
    public static bool? DefaultCodeVersionDirty()
    {
        var raw = Environment.GetEnvironmentVariable("REACTIFACT_CODE_VERSION_DIRTY")?.Trim().ToLowerInvariant();
        return raw switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => null,
        };
    }

    /// <summary>
    /// Default model id for receipts: an explicit <c>model_id</c> resource
    /// extra, otherwise the first registered resource exposing a non-empty
    /// <c>Model</c> string, otherwise a registered <c>*LLMProvider</c> type name.
    /// </summary>
    public static string DefaultModelId(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var resources = context.Resources;
        if (resources is null)
        {
            return "";
        }
        if (resources.Get("model_id") is string configured && !string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }
        foreach (var value in resources.Values())
        {
            var current = Unwrap(value);
            var property = current.GetType().GetProperty("Model", BindingFlags.Public | BindingFlags.Instance);
            if (property?.PropertyType == typeof(string) &&
                property.GetValue(current) is string model &&
                !string.IsNullOrWhiteSpace(model))
            {
                return model;
            }
        }
        foreach (var value in resources.Values())
        {
            var current = Unwrap(value);
            var typeName = current.GetType().Name;
            if (typeName.Contains("LLMProvider", StringComparison.Ordinal))
            {
                return typeName;
            }
        }
        return "";
    }

    private static object Unwrap(object value)
    {
        var current = value;
        for (var depth = 0; depth < 8; depth++)
        {
            var inner = current.GetType().GetProperty("Inner", BindingFlags.Public | BindingFlags.Instance)?.GetValue(current);
            if (inner is null || ReferenceEquals(inner, current))
            {
                break;
            }
            current = inner;
        }
        return current;
    }

    /// <summary>Walks the provenance chain behind <paramref name="answer"/> into a verifiable receipt.</summary>
    public static AuditReport BuildReport(
        Context context,
        IArtifact answer,
        IEnumerable<string>? relations = null,
        string sessionId = "",
        string? codeVersion = null,
        string? modelId = null,
        string? promptVersion = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        bool? codeVersionDirty = null,
        string? canonicalization = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(answer);
        var version = canonicalization ?? CanonicalJson.DefaultVersion;
        if (!CanonicalJson.IsCanonicalizationRegistered(version))
        {
            throw new ArgumentException($"unknown canonicalization version '{version}'", nameof(canonicalization));
        }
        var followed = relations is null
            ? new HashSet<string>(Relations.DefaultRelations, StringComparer.Ordinal)
            : new HashSet<string>(relations, StringComparer.Ordinal);
        var producers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var commit in context.History())
        {
            foreach (var writtenId in commit.Writes)
            {
                producers[writtenId] = commit.Author;
            }
        }
        var entries = new List<ProvenanceEntry>();
        var edges = new List<AuditRelation>();
        var sources = new List<string>();
        var captures = new List<CaptureReceipt>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<IArtifact>();
        queue.Enqueue(answer);
        while (queue.Count > 0)
        {
            var artifact = queue.Dequeue();
            if (!visited.Add(artifact.Id))
            {
                continue;
            }
            entries.Add(new ProvenanceEntry(
                artifact.Id,
                DataTypeName(artifact),
                artifact.Version,
                ArtifactHash(artifact, version),
                producers.GetValueOrDefault(artifact.Id, ""),
                artifact.CreatedAt));
            if (artifact.Data is SourceCapture sourceCapture)
            {
                captures.Add(BuildCaptureReceipt(artifact, sourceCapture, version));
            }
            var locator = LocatorOf(artifact.Data);
            if (!string.IsNullOrEmpty(locator) && !sources.Contains(locator, StringComparer.Ordinal))
            {
                sources.Add(locator);
            }
            foreach (var relation in context.Relations(sourceId: artifact.Id))
            {
                if (!followed.Contains(relation.RelationName))
                {
                    continue;
                }
                edges.Add(new AuditRelation(relation.SourceId, relation.RelationName, relation.TargetId));
                var target = context.Get(relation.TargetId);
                if (target is not null && !visited.Contains(target.Id))
                {
                    queue.Enqueue(target);
                }
            }
        }
        return new AuditReport
        {
            SessionId = sessionId,
            ContextVersion = context.Version,
            ContextSha256 = ContextHash(context, version),
            Answer = entries[0],
            Provenance = entries.Skip(1).ToArray(),
            Relations = edges,
            Sources = sources,
            CodeVersion = codeVersion is null ? DefaultCodeVersion() : codeVersion,
            CodeVersionDirty = codeVersionDirty ?? DefaultCodeVersionDirty(),
            ModelId = modelId is null ? DefaultModelId(context) : modelId,
            PromptVersion = promptVersion ?? "",
            Metadata = metadata is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(metadata, StringComparer.Ordinal),
            Captures = captures,
            Replays = context.List<ReplayRecord>().Select(artifact => artifact.Data).ToArray(),
            ExpectationManifests = context.List<ExpectationManifest>().Select(artifact => artifact.Data).ToArray(),
            ExpectationResults = context.List<ExpectationResult>().Select(artifact => artifact.Data).ToArray(),
            HashCanonicalization = version,
        };
    }

    /// <summary>Walks the provenance chain behind the artifact with <paramref name="answerId"/>.</summary>
    public static AuditReport BuildReport(
        Context context,
        string answerId,
        IEnumerable<string>? relations = null,
        string sessionId = "",
        string? codeVersion = null,
        string? modelId = null,
        string? promptVersion = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        bool? codeVersionDirty = null,
        string? canonicalization = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(answerId);
        var answer = context.Get(answerId)
                     ?? throw new KeyNotFoundException($"answer artifact '{answerId}' not found in context");
        return BuildReport(context, answer, relations, sessionId, codeVersion, modelId, promptVersion, metadata,
            codeVersionDirty, canonicalization);
    }

    /// <summary>Serializes a report as JSON.</summary>
    public static string ReportToJson(AuditReport report, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(
            report,
            new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = indented });
    }

    /// <summary>Renders a report as human/regulator-readable Markdown.</summary>
    public static string ReportToMarkdown(AuditReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var builder = new StringBuilder();
        builder.AppendLine("# Audit report");
        builder.AppendLine();
        builder.AppendLine($"- context version: {report.ContextVersion}");
        builder.AppendLine($"- context sha256: `{report.ContextSha256}`");
        builder.AppendLine($"- hash algorithm: {report.HashAlgorithm}");
        builder.AppendLine($"- hash canonicalization: {report.HashCanonicalization}");
        builder.AppendLine($"- hash scope: {report.HashScope}");
        builder.AppendLine($"- session: {(string.IsNullOrEmpty(report.SessionId) ? "(none)" : report.SessionId)}");
        foreach (var (label, value) in new[]
                 {
                     ("code version", report.CodeVersion),
                     ("model", report.ModelId),
                     ("prompt version", report.PromptVersion),
                 })
        {
            if (!string.IsNullOrEmpty(value))
            {
                builder.AppendLine($"- {label}: `{value}`");
            }
        }
        if (report.CodeVersionDirty is { } dirty)
        {
            builder.AppendLine($"- code version dirty: {(dirty ? "yes" : "no")}");
        }
        if (report.Metadata.Count > 0)
        {
            var rendered = string.Join(", ", report.Metadata
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}=`{pair.Value}`"));
            builder.AppendLine($"- metadata: {rendered}");
        }
        builder.AppendLine();
        builder.AppendLine("## Answer");
        builder.AppendLine();
        builder.AppendLine($"- `{report.Answer.ArtifactId}` ({report.Answer.DataType}, v{report.Answer.Version})");
        builder.AppendLine($"- sha256: `{report.Answer.Sha256}`");
        builder.AppendLine($"- produced by: {(string.IsNullOrEmpty(report.Answer.ProducedBy) ? "(seed)" : report.Answer.ProducedBy)}");
        builder.AppendLine();
        builder.AppendLine("## Provenance");
        builder.AppendLine();
        builder.AppendLine("| artifact | type | v | sha256 | produced by |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var entry in new[] { report.Answer }.Concat(report.Provenance))
        {
            builder.AppendLine(
                $"| `{entry.ArtifactId}` | {entry.DataType} | {entry.Version} | " +
                $"`{entry.Sha256[..Math.Min(12, entry.Sha256.Length)]}…` | " +
                $"{(string.IsNullOrEmpty(entry.ProducedBy) ? "(seed)" : entry.ProducedBy)} |");
        }
        if (report.Relations.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Edges");
            builder.AppendLine();
            foreach (var relation in report.Relations)
            {
                builder.AppendLine($"- `{relation.SourceId}` —{relation.Relation}→ `{relation.TargetId}`");
            }
        }
        if (report.Captures.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Captures");
            builder.AppendLine();
            builder.AppendLine("| capture | locator | status | raw sha256 | extractor | revision |");
            builder.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var capture in report.Captures)
            {
                var extractor = capture.Extractor;
                var label = extractor is null
                    ? "(unknown)"
                    : $"{extractor.Id}@{(!string.IsNullOrEmpty(extractor.Version) ? extractor.Version : "?")}";
                if (extractor is not null && !string.IsNullOrEmpty(extractor.ConfigSha256))
                {
                    label += $" cfg:{extractor.ConfigSha256[..Math.Min(8, extractor.ConfigSha256.Length)]}";
                }
                var rawSha = !string.IsNullOrEmpty(capture.RawSha256)
                    ? $"`{capture.RawSha256[..Math.Min(12, capture.RawSha256.Length)]}…`"
                    : "—";
                builder.AppendLine(
                    $"| `{capture.ArtifactId}` | `{capture.Locator}` | {capture.Status.Value} | {rawSha} | " +
                    $"`{label}` | {(!string.IsNullOrEmpty(capture.SourceRevision) ? capture.SourceRevision : "—")} |");
            }
        }
        if (report.Replays.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Replay provenance");
            builder.AppendLine();
            builder.AppendLine("| mode | accepted | expected | actual | actor | reason |");
            builder.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var record in report.Replays)
            {
                var drift = record.Drift;
                var expected = !string.IsNullOrEmpty(drift.ExpectedSha256)
                    ? $"`{drift.ExpectedSha256[..Math.Min(12, drift.ExpectedSha256.Length)]}…`"
                    : "—";
                var actual = !string.IsNullOrEmpty(drift.ActualSha256)
                    ? $"`{drift.ActualSha256[..Math.Min(12, drift.ActualSha256.Length)]}…`"
                    : "—";
                builder.AppendLine(
                    $"| {drift.Mode.Value} | {(drift.Accepted ? "yes" : "no")} | {expected} | {actual} | " +
                    $"{(string.IsNullOrEmpty(drift.Actor) ? "—" : drift.Actor)} | " +
                    $"{(string.IsNullOrEmpty(drift.Reason) ? "—" : drift.Reason)} |");
            }
        }
        if (report.ExpectationManifests.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Expectations");
            builder.AppendLine();
            foreach (var manifest in report.ExpectationManifests)
            {
                builder.AppendLine(
                    $"- manifest `{manifest.ManifestSha256}` ({manifest.Expectations.Count} expectation(s))");
                foreach (var expectation in manifest.Expectations)
                {
                    var target = string.IsNullOrEmpty(expectation.ArtifactType) ? "*" : expectation.ArtifactType;
                    var fieldName = string.IsNullOrEmpty(expectation.Field) ? "" : "." + expectation.Field;
                    builder.AppendLine(
                        $"  - `{expectation.Id}`: `{target}{fieldName}` " +
                        $"`{Expectations.ToWireValue(expectation.Op)}` {Expectations.DisplayValue(expectation.Value)}");
                }
            }
        }
        if (report.ExpectationResults.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("### Expectation results");
            builder.AppendLine();
            builder.AppendLine("| expectation | artifact | passed | message |");
            builder.AppendLine("| --- | --- | --- | --- |");
            foreach (var item in report.ExpectationResults)
            {
                builder.AppendLine(
                    $"| `{item.ExpectationId}` | `{item.ArtifactId}` | " +
                    $"{(item.Passed ? "yes" : "no")} | {(string.IsNullOrEmpty(item.Message) ? "—" : item.Message)} |");
            }
        }
        if (report.Sources.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Sources");
            builder.AppendLine();
            foreach (var source in report.Sources)
            {
                builder.AppendLine($"- `{source}`");
            }
        }
        return builder.ToString();
    }

    private static CaptureReceipt BuildCaptureReceipt(IArtifact artifact, SourceCapture data, string canonicalization)
    {
        var attestations = data.Attestations ?? [];
        var keyCollisions = Capture.DuplicateAttestationKeys(attestations)
            .Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
        var deterministic = data.Extractor is not null && data.Extractor.Kind == ExtractionKind.Deterministic;
        var outputCollisions = deterministic
            ? []
            : Capture.DuplicateAttestationOutputs(attestations)
                .Keys
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
        return new CaptureReceipt
        {
            ArtifactId = artifact.Id,
            ArtifactSha256 = ArtifactHash(artifact, canonicalization),
            SourceId = data.SourceId,
            Locator = data.Locator,
            Fragment = data.Fragment,
            Status = data.Status,
            RawSha256 = data.RawSha256,
            RawBytes = data.RawBytes,
            ContentType = data.ContentType,
            SourceRevision = data.SourceRevision,
            Extractor = data.Extractor,
            Retrieval = new Dictionary<string, object?>(data.Retrieval, StringComparer.Ordinal),
            RawArchived = data.RawArchived,
            Error = data.Error,
            Attestations = attestations.ToArray(),
            AttestationKeyCollisions = keyCollisions,
            AttestationOutputCollisions = outputCollisions,
        };
    }

    private static string DataTypeName(IArtifact artifact)
    {
        var name = artifact.DataType.Name;
        return name.EndsWith("`1", StringComparison.Ordinal) ? name[..^2] : name;
    }

    private static string LocatorOf(object? data)
    {
        if (data is null)
        {
            return "";
        }
        var property = data.GetType().GetProperty("Locator", BindingFlags.Public | BindingFlags.Instance);
        return property?.PropertyType == typeof(string)
            ? property.GetValue(data) as string ?? ""
            : "";
    }
}
