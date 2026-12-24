using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reactifact;

/// <summary>
/// Source capture receipts: builds and verifies raw-source/extractor receipts
/// without asserting that the outside world is truthful or reproducible
/// beyond pinned bytes and deterministic extractors.
/// </summary>
public static class Capture
{
    /// <summary>Installed package version (assembly informational version without build metadata).</summary>
    public static string PackageVersion()
    {
        var assembly = typeof(Capture).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }
        return assembly.GetName().Version?.ToString() ?? "";
    }

    /// <summary>Returns the lowercase SHA-256 hex digest of raw bytes.</summary>
    public static string RawDigest(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return Convert.ToHexStringLower(SHA256.HashData(raw));
    }

    /// <summary>
    /// Stable bytes for a source that does not expose original raw bytes:
    /// byte arrays and strings are used directly, anything else is canonical JSON.
    /// </summary>
    public static byte[] CanonicalContentBytes(object? content) => content switch
    {
        byte[] bytes => bytes.ToArray(),
        string text => Encoding.UTF8.GetBytes(text),
        _ => Encoding.UTF8.GetBytes(CanonicalJson.Serialize(content)),
    };

    /// <summary>Builds a capture from a source resolution (or failure).</summary>
    public static SourceCapture Build(
        string sourceId,
        string locator,
        string fragment = "",
        ResolvedSource? resolution = null,
        ExtractorIdentity? extractor = null,
        CaptureStatus? status = null,
        string error = "",
        IReadOnlyDictionary<string, object?>? retrieval = null,
        string contentType = "",
        string sourceRevision = "",
        bool rawArchived = false)
    {
        ArgumentNullException.ThrowIfNull(sourceId);
        ArgumentNullException.ThrowIfNull(locator);
        var raw = resolution?.Raw;
        var rawSha = raw is not null ? RawDigest(raw) : "";
        var revision = !string.IsNullOrEmpty(resolution?.SourceRevision)
            ? resolution!.SourceRevision
            : sourceRevision;
        var resolvedContentType = !string.IsNullOrEmpty(resolution?.ContentType)
            ? resolution!.ContentType
            : contentType;
        var effectiveStatus = status ?? (resolution is null
            ? CaptureStatus.Failed
            : resolution.Complete && (!string.IsNullOrEmpty(rawSha) || !string.IsNullOrEmpty(revision))
                ? CaptureStatus.Ok
                : CaptureStatus.Partial);
        var mergedRetrieval = retrieval is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(retrieval, StringComparer.Ordinal);
        if (resolution is not null)
        {
            foreach (var pair in resolution.Notes)
            {
                mergedRetrieval[pair.Key] = pair.Value;
            }
        }
        return new SourceCapture
        {
            SourceId = sourceId,
            Locator = locator,
            Fragment = fragment,
            Status = effectiveStatus,
            RawSha256 = rawSha,
            RawBytes = raw?.Length ?? 0,
            ContentType = resolvedContentType,
            SourceRevision = revision,
            Extractor = extractor,
            Retrieval = mergedRetrieval,
            RawArchived = rawArchived,
            Error = error,
        };
    }

    /// <summary>Whether <paramref name="raw"/> matches the digest pinned in <paramref name="capture"/>.</summary>
    public static bool VerifyCaptureBytes(SourceCapture capture, byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(raw);
        return !string.IsNullOrEmpty(capture.RawSha256) &&
               string.Equals(RawDigest(raw), capture.RawSha256, StringComparison.Ordinal);
    }

    /// <summary>
    /// Re-runs a deterministic extractor and compares its canonical content hash
    /// with the materialized artifact hash. Partial/model/attested captures and
    /// missing extractor/attestation return <see cref="ExtractionCheck.Unverifiable"/>.
    /// </summary>
    public static ExtractionCheck VerifyExtraction(
        SourceCapture capture,
        byte[] raw,
        string artifactHash,
        Func<byte[], object?>? extractor = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(artifactHash);
        if (!VerifyCaptureBytes(capture, raw))
        {
            return new ExtractionCheck
            {
                Status = ExtractionCheck.Drift,
                Reason = "raw bytes do not match the pinned raw_sha256",
                ExpectedSha256 = capture.RawSha256,
            };
        }
        var identity = capture.Extractor;
        if (identity is null)
        {
            return new ExtractionCheck
            {
                Status = ExtractionCheck.Unverifiable,
                Reason = "capture has no extractor identity",
                ExpectedSha256 = artifactHash,
            };
        }
        if (identity.Kind != ExtractionKind.Deterministic)
        {
            return new ExtractionCheck
            {
                Status = ExtractionCheck.Unverifiable,
                Reason = $"extractor kind is {identity.Kind.Value}, not deterministically re-derivable",
                ExpectedSha256 = artifactHash,
            };
        }
        if (capture.Status != CaptureStatus.Ok)
        {
            return new ExtractionCheck
            {
                Status = ExtractionCheck.Unverifiable,
                Reason = $"capture status is {capture.Status.Value}",
                ExpectedSha256 = artifactHash,
            };
        }
        if (extractor is null)
        {
            return new ExtractionCheck
            {
                Status = ExtractionCheck.Unverifiable,
                Reason = "no extractor callable supplied to re-run",
                ExpectedSha256 = artifactHash,
            };
        }
        object? extracted;
        try
        {
            extracted = extractor(raw);
        }
        catch (Exception ex)
        {
            return new ExtractionCheck
            {
                Status = ExtractionCheck.Unverifiable,
                Reason = $"extractor failed: {ex.GetType().Name}: {ex.Message}",
                ExpectedSha256 = artifactHash,
            };
        }
        var actual = RawDigest(CanonicalContentBytes(extracted));
        if (!string.Equals(actual, artifactHash, StringComparison.Ordinal))
        {
            return new ExtractionCheck
            {
                Status = ExtractionCheck.Drift,
                Reason = "re-extracted content hash differs from the materialized artifact",
                ExpectedSha256 = artifactHash,
                ActualSha256 = actual,
            };
        }
        return new ExtractionCheck
        {
            Status = ExtractionCheck.Match,
            ExpectedSha256 = artifactHash,
            ActualSha256 = actual,
        };
    }

    /// <summary>Checks an attestation's subject binding and delegates signature checking.</summary>
    public static bool VerifyAttestation(
        Attestation attestation,
        string subjectSha256,
        Func<Attestation, string, bool> verifier)
    {
        ArgumentNullException.ThrowIfNull(attestation);
        ArgumentNullException.ThrowIfNull(subjectSha256);
        ArgumentNullException.ThrowIfNull(verifier);
        if (!string.IsNullOrEmpty(attestation.SubjectSha256) &&
            !string.Equals(attestation.SubjectSha256, subjectSha256, StringComparison.Ordinal))
        {
            return false;
        }
        return verifier(attestation, subjectSha256);
    }

    /// <summary>Groups attestations sharing a key id (or attestor id) to flag aliased attestors.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Attestation>> DuplicateAttestationKeys(
        IEnumerable<Attestation> attestations)
    {
        ArgumentNullException.ThrowIfNull(attestations);
        var groups = new Dictionary<string, List<Attestation>>(StringComparer.Ordinal);
        foreach (var attestation in attestations)
        {
            var key = !string.IsNullOrEmpty(attestation.KeyId) ? attestation.KeyId : attestation.AttestorId;
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }
            if (!groups.TryGetValue(key, out var items))
            {
                items = [];
                groups[key] = items;
            }
            items.Add(attestation);
        }
        return groups
            .Where(pair => pair.Value.Count > 1)
            .ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Attestation>)pair.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Groups byte-identical outputs produced under distinct principals. This
    /// is a flagged signal, not an unconditional verdict: deterministic
    /// verifiers can legitimately agree byte-for-byte.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Attestation>> DuplicateAttestationOutputs(
        IEnumerable<Attestation> attestations)
    {
        ArgumentNullException.ThrowIfNull(attestations);
        var groups = new Dictionary<string, List<Attestation>>(StringComparer.Ordinal);
        foreach (var attestation in attestations)
        {
            if (string.IsNullOrEmpty(attestation.OutputSha256))
            {
                continue;
            }
            if (!groups.TryGetValue(attestation.OutputSha256, out var items))
            {
                items = [];
                groups[attestation.OutputSha256] = items;
            }
            items.Add(attestation);
        }
        return groups
            .Where(pair => pair.Value
                .Select(item => (item.AttestorId, item.KeyId))
                .Distinct()
                .Count() > 1)
            .ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Attestation>)pair.Value, StringComparer.Ordinal);
    }

    /// <summary>Reads a <see cref="SourceCapture"/> stored under <c>metadata["capture"]</c>.</summary>
    public static SourceCapture? CaptureFromMetadata(IReadOnlyDictionary<string, object?>? metadata)
    {
        if (metadata is null || !metadata.TryGetValue("capture", out var raw) || raw is null)
        {
            return null;
        }
        if (raw is SourceCapture capture)
        {
            return capture;
        }
        try
        {
            if (raw is JsonElement element)
            {
                return element.Deserialize<SourceCapture>(JsonDefaults.Options);
            }
            var json = JsonSerializer.Serialize(raw, raw.GetType(), JsonDefaults.Options);
            return JsonSerializer.Deserialize<SourceCapture>(json, JsonDefaults.Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
