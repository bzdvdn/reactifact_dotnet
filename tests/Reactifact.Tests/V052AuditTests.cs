using System.Text.Json;
using Reactifact;
using Reactifact.FinTechAuditExample;

namespace Reactifact.Tests;

[Collection("GlobalState")]
public class V052AuditTests
{
    private sealed record Doc(string Path = "", string Content = "");

    [Fact]
    public void Audit_Report_Records_Hash_Schema_Dirty_Captures_And_Attestation_Collisions()
    {
        var context = new Context();
        var doc = context.Create(new Doc("a", "x"), "doc:a");
        var capture = context.Create(
            new SourceCapture
            {
                SourceId = "s",
                Locator = "a",
                RawSha256 = Capture.RawDigest("raw"u8.ToArray()),
                RawBytes = 3,
                Extractor = new ExtractorIdentity { Id = "ext", Version = "1", Kind = ExtractionKind.Model },
                Attestations =
                [
                    new Attestation { AttestorId = "a1", KeyId = "shared", OutputSha256 = "same-output" },
                    new Attestation { AttestorId = "a2", KeyId = "shared", OutputSha256 = "same-output" },
                ],
                Retrieval = new Dictionary<string, object?> { ["locator"] = "a" },
            },
            "capture:a");
        context.Link(doc.Id, Relations.ExtractedFrom, capture.Id);

        var report = Audit.BuildReport(
            context,
            doc,
            codeVersion: "git:abc1234",
            codeVersionDirty: true,
            metadata: new Dictionary<string, string> { ["policy_version"] = "policy:v3" });
        Assert.Equal("sha256", report.HashAlgorithm);
        Assert.Equal(CanonicalJson.DefaultVersion, report.HashCanonicalization);
        Assert.Contains("context.version", report.HashScope);
        Assert.True(report.CodeVersionDirty);
        var receipt = Assert.Single(report.Captures);
        Assert.Equal("capture:a", receipt.ArtifactId);
        Assert.Equal(capture.Data.RawSha256, receipt.RawSha256);
        Assert.Equal(ExtractionKind.Model, receipt.Extractor!.Kind);
        Assert.Equal(["shared"], receipt.AttestationKeyCollisions);
        Assert.Equal(["same-output"], receipt.AttestationOutputCollisions);
        Assert.Equal("a", receipt.Retrieval["locator"]);

        var markdown = Audit.ReportToMarkdown(report);
        Assert.Contains("- hash algorithm: sha256", markdown);
        Assert.Contains($"- hash canonicalization: {CanonicalJson.DefaultVersion}", markdown);
        Assert.Contains("- code version dirty: yes", markdown);
        Assert.Contains("## Captures", markdown);
        Assert.Contains("ext@1", markdown);
        Assert.Contains(capture.Data.RawSha256[..12], markdown);

        using var json = JsonDocument.Parse(Audit.ReportToJson(report, indented: false));
        Assert.Equal(CanonicalJson.DefaultVersion, json.RootElement.GetProperty("hashCanonicalization").GetString());
        Assert.Equal("sha256", json.RootElement.GetProperty("hashAlgorithm").GetString());
        Assert.True(json.RootElement.GetProperty("codeVersionDirty").GetBoolean());
        Assert.Equal(1, json.RootElement.GetProperty("captures").GetArrayLength());
        Assert.Equal(
            "same-output",
            json.RootElement.GetProperty("captures")[0].GetProperty("attestationOutputCollisions")[0].GetString());

        var deterministicContext = new Context();
        var deterministicDoc = deterministicContext.Create(new Doc("b", "y"), "doc:b");
        var deterministicCapture = deterministicContext.Create(
            new SourceCapture
            {
                SourceId = "s",
                Locator = "b",
                Extractor = new ExtractorIdentity { Id = "det", Kind = ExtractionKind.Deterministic },
                Attestations =
                [
                    new Attestation { AttestorId = "a1", KeyId = "shared", OutputSha256 = "same-output" },
                    new Attestation { AttestorId = "a2", KeyId = "shared", OutputSha256 = "same-output" },
                ],
            },
            "capture:b");
        deterministicContext.Link(deterministicDoc.Id, Relations.ExtractedFrom, deterministicCapture.Id);
        var deterministicReceipt = Assert.Single(Audit.BuildReport(deterministicContext, deterministicDoc).Captures);
        Assert.Equal(["shared"], deterministicReceipt.AttestationKeyCollisions);
        Assert.Empty(deterministicReceipt.AttestationOutputCollisions);
    }

    [Fact]
    public void Audit_Canonicalization_Registry_And_Golden_Fixture()
    {
        Assert.Equal("reactifact-canonical-v1", CanonicalJson.DefaultVersion);
        var value = new Dictionary<string, object?>
        {
            ["b"] = 1,
            ["a"] = new object?[] { true, null, "é" },
            ["c"] = new Dictionary<string, object?> { ["nested"] = 2 },
        };
        Assert.Equal(
            """{"a":[true,null,"é"],"b":1,"c":{"nested":2}}""",
            CanonicalJson.Serialize(value));
        Assert.Equal(
            "e1926127213d1f11729eab2b00e6aa32928db8fededc5923c61c9293f2500bcd",
            Audit.DataHash(value));

        var tag = "legacy-test-" + Guid.NewGuid().ToString("N");
        Audit.RegisterCanonicalizer(tag, item => "legacy:" + CanonicalJson.Serialize(item));
        Assert.NotEqual(Audit.DataHash(value), Audit.DataHash(value, tag));
        var context = new Context();
        var note = context.Create(new Doc("n", "x"), "doc:n");
        var oldHash = Audit.ContextHash(context, tag);
        Assert.NotEqual(Audit.ContextHash(context), oldHash);
        var report = Audit.BuildReport(context, note, canonicalization: tag, codeVersionDirty: false);
        Assert.Equal(tag, report.HashCanonicalization);
        Assert.Equal(oldHash, report.ContextSha256);
        Assert.False(report.CodeVersionDirty);
        Assert.Contains(tag, Audit.ReportToMarkdown(report));
        Assert.Contains("code version dirty: no", Audit.ReportToMarkdown(report));
        Assert.Throws<ArgumentException>(() => Audit.DataHash(value, "missing-v9"));
        Assert.Throws<ArgumentException>(() => Audit.BuildReport(context, note, canonicalization: "missing-v9"));
    }

    [Fact]
    public async Task Audit_Reads_Dirty_Env_And_FinTechAudit_Includes_Captures()
    {
        var previous = Environment.GetEnvironmentVariable("REACTIFACT_CODE_VERSION_DIRTY");
        try
        {
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION_DIRTY", "true");
            Assert.True(Audit.DefaultCodeVersionDirty());
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION_DIRTY", "false");
            Assert.False(Audit.DefaultCodeVersionDirty());
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION_DIRTY", "");
            Assert.Null(Audit.DefaultCodeVersionDirty());
        }
        finally
        {
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION_DIRTY", previous);
        }

        var first = await FinTechAuditExample.FinTechAuditExample.RunPipelineAsync();
        var second = await FinTechAuditExample.FinTechAuditExample.RunPipelineAsync();
        Assert.Equal(Audit.ContextHash(first), Audit.ContextHash(second));
        var answer = first.Latest<AuditAnswer>()!;
        var report = Audit.BuildReport(first, answer, sessionId: "fintech-audit");
        var captures = report.Captures.ToDictionary(item => item.Locator, StringComparer.Ordinal);
        Assert.Contains("transactions.csv", captures.Keys);
        Assert.Contains("budget.csv", captures.Keys);
        Assert.Contains("policy.md", captures.Keys);
        Assert.Equal(CaptureStatus.Ok, captures["transactions.csv"].Status);
        Assert.NotEmpty(captures["transactions.csv"].RawSha256);
        Assert.Equal("CsvSource", captures["transactions.csv"].Extractor!.Id);
        Assert.Equal("FileSystemSource", captures["policy.md"].Extractor!.Id);
        Assert.Contains("## Captures", Audit.ReportToMarkdown(report));
    }
}
