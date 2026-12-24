using Reactifact;

namespace Reactifact.Tests;

public class CalibrationTests
{
    [Fact]
    public void Fixture_Manifest_Is_Frozen_And_Roundtrips()
    {
        var manifest = Calibration.BuildFixtureManifest(
            [
                Calibration.FixtureCase("a", "alpha"u8.ToArray(), expected: "positive"),
                Calibration.FixtureCase("b", "beta"u8.ToArray(), expected: "negative"),
            ],
            authoredBy: "curator:alice",
            scope: "refund-intent");
        Assert.Equal("curator:alice", manifest.AuthoredBy);
        Assert.NotEmpty(manifest.ManifestSha256);
        var changed = Calibration.BuildFixtureManifest(
            [Calibration.FixtureCase("a", "alpha"u8.ToArray(), expected: "negative")],
            authoredBy: "curator:alice",
            scope: "refund-intent");
        Assert.NotEqual(manifest.ManifestSha256, changed.ManifestSha256);

        var directory = Path.Combine(Path.GetTempPath(), "reactifact-cal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "manifest.json");
            manifest.Save(path);
            var loaded = FixtureManifest.Load(path);
            Assert.Equal(manifest.ManifestSha256, loaded.ManifestSha256);
            Assert.Equal(["a", "b"], loaded.Cases.Select(item => item.Id).ToArray());
            Assert.Contains("manifestSha256", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Calibrate_Extractor_Reports_Rates_Status_And_Seeds()
    {
        var fixtures = new Dictionary<string, byte[]>
        {
            ["p1"] = "yes one"u8.ToArray(),
            ["p2"] = "yes two"u8.ToArray(),
            ["n1"] = "no one"u8.ToArray(),
            ["n2"] = "no two"u8.ToArray(),
        };
        var manifest = Calibration.BuildFixtureManifest(
            [
                Calibration.FixtureCase("p1", fixtures["p1"], expected: "positive"),
                Calibration.FixtureCase("p2", fixtures["p2"], expected: "positive"),
                Calibration.FixtureCase("n1", fixtures["n1"], expected: "negative"),
                Calibration.FixtureCase("n2", fixtures["n2"], expected: "negative"),
            ],
            authoredBy: "fixture-author",
            scope: "binary-label");
        string Extract(byte[] raw, int seed)
        {
            var text = System.Text.Encoding.UTF8.GetString(raw);
            _ = seed;
            if (text == "yes two")
            {
                return "negative";
            }
            if (text == "no one")
            {
                return "positive";
            }
            return text.StartsWith("yes", StringComparison.Ordinal) ? "positive" : "negative";
        }
        var identity = new ExtractorIdentity
        {
            Id = "rule-extractor",
            Version = "1",
            Kind = ExtractionKind.Deterministic,
        };
        var report = await Calibration.CalibrateExtractorAsync(
            manifest,
            fixtures,
            Extract,
            extractorIdentity: identity,
            seeds: [0, 1],
            positiveLabel: "positive",
            negativeLabel: "negative");
        Assert.Equal(manifest.ManifestSha256, report.ManifestSha256);
        Assert.Equal("rule-extractor", report.Extractor.Id);
        Assert.Equal(8, report.N);
        Assert.Equal([0, 1], report.Seeds.ToArray());
        Assert.Equal(0, report.Failed);
        Assert.Equal(CalibrationStatus.Ok, report.Status);
        Assert.Equal(0.5, report.FalseNegativeRate);
        Assert.Equal(0.5, report.FalsePositiveRate);
        Assert.Equal(4, report.Passed);
        Assert.Equal("binary-label", report.Scope);
    }

    [Fact]
    public async Task Calibrate_Extractor_Reports_Missing_Tampered_Duplicate_And_Exceptions()
    {
        var raw = "fixture"u8.ToArray();
        var manifest = Calibration.BuildFixtureManifest(
            [
                Calibration.FixtureCase("good", raw, expected: "positive"),
                Calibration.FixtureCase("bad", raw),
                Calibration.FixtureCase("missing", raw),
                Calibration.FixtureCase("boom", "boom"u8.ToArray()),
                Calibration.FixtureCase("dup", raw),
                Calibration.FixtureCase("dup", raw),
            ]);
        var fixtures = new Dictionary<string, byte[]>
        {
            ["good"] = raw,
            ["bad"] = "tampered"u8.ToArray(),
            ["boom"] = "boom"u8.ToArray(),
            ["dup"] = raw,
        };
        var report = await Calibration.CalibrateExtractorAsync(
            manifest,
            fixtures,
            (data, _) => data.SequenceEqual("boom"u8.ToArray())
                ? throw new InvalidOperationException("boom")
                : "positive");
        Assert.Equal(5, report.Failed);
        Assert.Equal(CalibrationStatus.Partial, report.Status);
        var errors = report.Outcomes
            .Where(item => !string.IsNullOrEmpty(item.Error))
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Error, StringComparer.Ordinal);
        Assert.Contains("input_sha256", errors["bad"]);
        Assert.Contains("missing fixture", errors["missing"]);
        Assert.Contains("boom", errors["boom"]);
        Assert.Contains("duplicate fixture", errors["dup"]);
        Assert.Equal("", report.Outcomes.Single(item => item.Id == "good").Error);
        Assert.False(string.IsNullOrEmpty(report.Extractor.Id));
        Assert.Equal(ExtractionKind.Deterministic, report.Extractor.Kind);

        var seedless = await Calibration.CalibrateExtractorAsync(
            manifest,
            fixtures,
            data => data.SequenceEqual("boom"u8.ToArray()) ? throw new InvalidOperationException("boom") : "positive");
        Assert.Equal(report.N, seedless.N);
        Assert.Equal(report.Failed, seedless.Failed);
    }
}
