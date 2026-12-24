using System.Globalization;
using System.Text;

namespace Reactifact;

/// <summary>
/// Extraction calibration helpers: frozen fixture manifests and calibration
/// reports. A report measures quality on a pre-registered fixture set; fixture
/// selection bias is not claimed away.
/// </summary>
public static class Calibration
{
    /// <summary>Builds one manifest case from raw fixture bytes.</summary>
    public static FixtureCase FixtureCase(
        string id,
        byte[] raw,
        string expected = "",
        IReadOnlyDictionary<string, object?>? metadata = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(raw);
        return new FixtureCase
        {
            Id = id,
            InputSha256 = Capture.RawDigest(raw),
            Expected = expected,
            Metadata = metadata is null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?>(metadata),
        };
    }

    /// <summary>Builds a manifest whose fixture authorship is recorded separately.</summary>
    public static FixtureManifest BuildFixtureManifest(
        IEnumerable<FixtureCase> cases,
        string authoredBy = "",
        string scope = "",
        IReadOnlyDictionary<string, object?>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(cases);
        return new FixtureManifest
        {
            Cases = cases.ToArray(),
            AuthoredBy = authoredBy,
            Scope = scope,
            Metadata = metadata is null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?>(metadata),
        };
    }

    /// <summary>Runs a sync extractor over a frozen manifest and returns a calibration report.</summary>
    public static Task<CalibrationReport> CalibrateExtractorAsync(
        FixtureManifest manifest,
        IReadOnlyDictionary<string, byte[]> fixtures,
        Func<byte[], int, object?> extractor,
        ExtractorIdentity? extractorIdentity = null,
        IEnumerable<int>? seeds = null,
        string positiveLabel = "positive",
        string negativeLabel = "negative",
        IReadOnlyDictionary<string, object?>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        return CalibrateCoreAsync(
            manifest,
            fixtures,
            (raw, seed, _) => ValueTask.FromResult(extractor(raw, seed)),
            extractorIdentity,
            seeds,
            positiveLabel,
            negativeLabel,
            metadata,
            cancellationToken);
    }

    /// <summary>Runs an async extractor over a frozen manifest and returns a calibration report.</summary>
    public static Task<CalibrationReport> CalibrateExtractorAsync(
        FixtureManifest manifest,
        IReadOnlyDictionary<string, byte[]> fixtures,
        Func<byte[], int, ValueTask<object?>> extractor,
        ExtractorIdentity? extractorIdentity = null,
        IEnumerable<int>? seeds = null,
        string positiveLabel = "positive",
        string negativeLabel = "negative",
        IReadOnlyDictionary<string, object?>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        return CalibrateCoreAsync(
            manifest,
            fixtures,
            (raw, seed, _) => extractor(raw, seed),
            extractorIdentity,
            seeds,
            positiveLabel,
            negativeLabel,
            metadata,
            cancellationToken);
    }

    /// <summary>Runs a seedless sync extractor over a frozen manifest.</summary>
    public static Task<CalibrationReport> CalibrateExtractorAsync(
        FixtureManifest manifest,
        IReadOnlyDictionary<string, byte[]> fixtures,
        Func<byte[], object?> extractor,
        ExtractorIdentity? extractorIdentity = null,
        IEnumerable<int>? seeds = null,
        string positiveLabel = "positive",
        string negativeLabel = "negative",
        IReadOnlyDictionary<string, object?>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        return CalibrateCoreAsync(
            manifest,
            fixtures,
            (raw, _, _) => ValueTask.FromResult(extractor(raw)),
            extractorIdentity,
            seeds,
            positiveLabel,
            negativeLabel,
            metadata,
            cancellationToken);
    }

    /// <summary>Runs a seedless async extractor over a frozen manifest.</summary>
    public static Task<CalibrationReport> CalibrateExtractorAsync(
        FixtureManifest manifest,
        IReadOnlyDictionary<string, byte[]> fixtures,
        Func<byte[], ValueTask<object?>> extractor,
        ExtractorIdentity? extractorIdentity = null,
        IEnumerable<int>? seeds = null,
        string positiveLabel = "positive",
        string negativeLabel = "negative",
        IReadOnlyDictionary<string, object?>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extractor);
        return CalibrateCoreAsync(
            manifest,
            fixtures,
            (raw, _, _) => extractor(raw),
            extractorIdentity,
            seeds,
            positiveLabel,
            negativeLabel,
            metadata,
            cancellationToken);
    }

    private static async Task<CalibrationReport> CalibrateCoreAsync(
        FixtureManifest manifest,
        IReadOnlyDictionary<string, byte[]> fixtures,
        Func<byte[], int, CancellationToken, ValueTask<object?>> extractor,
        ExtractorIdentity? extractorIdentity,
        IEnumerable<int>? seeds,
        string positiveLabel,
        string negativeLabel,
        IReadOnlyDictionary<string, object?>? metadata,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(fixtures);
        var seedList = (seeds ?? [0]).ToArray();
        if (seedList.Length == 0)
        {
            seedList = [0];
        }
        var outcomes = new List<CalibrationOutcome>();
        var declaredIds = manifest.Cases.Select(item => item.Id).ToArray();
        var duplicates = declaredIds
            .GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var fixtureCase in manifest.Cases)
        {
            foreach (var seed in seedList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (duplicates.Contains(fixtureCase.Id))
                {
                    outcomes.Add(new CalibrationOutcome
                    {
                        Id = fixtureCase.Id,
                        Seed = seed,
                        Expected = fixtureCase.Expected,
                        Error = "duplicate fixture id in manifest",
                    });
                    continue;
                }
                if (!fixtures.TryGetValue(fixtureCase.Id, out var raw))
                {
                    outcomes.Add(new CalibrationOutcome
                    {
                        Id = fixtureCase.Id,
                        Seed = seed,
                        Expected = fixtureCase.Expected,
                        Error = "missing fixture bytes",
                    });
                    continue;
                }
                if (!string.Equals(Capture.RawDigest(raw), fixtureCase.InputSha256, StringComparison.Ordinal))
                {
                    outcomes.Add(new CalibrationOutcome
                    {
                        Id = fixtureCase.Id,
                        Seed = seed,
                        Expected = fixtureCase.Expected,
                        Error = "fixture bytes do not match input_sha256",
                    });
                    continue;
                }
                object? result;
                try
                {
                    result = await extractor(raw, seed, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    outcomes.Add(new CalibrationOutcome
                    {
                        Id = fixtureCase.Id,
                        Seed = seed,
                        Expected = fixtureCase.Expected,
                        Error = $"{ex.GetType().Name}: {ex.Message}",
                    });
                    continue;
                }
                var actual = Label(result);
                outcomes.Add(new CalibrationOutcome
                {
                    Id = fixtureCase.Id,
                    Seed = seed,
                    Expected = fixtureCase.Expected,
                    Actual = actual,
                    Passed = string.Equals(actual, fixtureCase.Expected, StringComparison.Ordinal),
                });
            }
        }
        var failed = outcomes.Count(item => !string.IsNullOrEmpty(item.Error));
        var passed = outcomes.Count(item => item.Passed);
        var positives = outcomes.Where(item => item.Expected == positiveLabel).ToArray();
        var negatives = outcomes.Where(item => item.Expected == negativeLabel).ToArray();
        double? falseNegativeRate = positives.Length == 0
            ? null
            : (double)positives.Count(item => !string.IsNullOrEmpty(item.Error) || item.Actual != positiveLabel) /
              positives.Length;
        double? falsePositiveRate = negatives.Length == 0
            ? null
            : (double)negatives.Count(item => string.IsNullOrEmpty(item.Error) && item.Actual == positiveLabel) /
              negatives.Length;
        var status = outcomes.Count == 0 || failed == outcomes.Count
            ? CalibrationStatus.Failed
            : failed > 0
                ? CalibrationStatus.Partial
                : CalibrationStatus.Ok;
        var identity = extractorIdentity ?? new ExtractorIdentity
        {
            Id = ExtractorIdentityName(extractor),
            Kind = ExtractionKind.Deterministic,
        };
        return new CalibrationReport
        {
            ManifestSha256 = manifest.ManifestSha256,
            Extractor = identity,
            N = outcomes.Count,
            Seeds = seedList,
            Passed = passed,
            Failed = failed,
            Status = status,
            FalseNegativeRate = falseNegativeRate,
            FalsePositiveRate = falsePositiveRate,
            Outcomes = outcomes,
            Scope = manifest.Scope,
            Metadata = metadata is null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?>(metadata),
        };
    }

    private static string ExtractorIdentityName(Delegate extractor)
    {
        var method = extractor.Method;
        var typeName = extractor.Target?.GetType().Name ?? method.DeclaringType?.Name;
        return string.IsNullOrEmpty(typeName) ? method.Name : $"{typeName}.{method.Name}";
    }

    private static string Label(object? value) => value switch
    {
        null => "null",
        string text => text,
        bool flag => flag ? "True" : "False",
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        System.Collections.IEnumerable and not string => CanonicalJson.Serialize(value),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };
}
