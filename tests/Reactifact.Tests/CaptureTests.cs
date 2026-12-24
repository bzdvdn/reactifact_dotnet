using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class CaptureTests
{
    private sealed record Doc(string Path = "", string Content = "");

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class BrokenSource : ISource
    {
        public string SourceId => "broken";
        public bool Preferred => false;

        public ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default) =>
            throw new IOException("disk unreadable");
    }

    private sealed class BrokenExtractor : IExtractor
    {
        public ValueTask<Document> ExtractAsync(RawDocument document, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException($"cannot parse {document.Uri}");
    }

    [Fact]
    public async Task FileSystem_And_Csv_ResolveCaptured_Pin_Raw_Bytes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var page = Path.Combine(directory, "a.md");
            await File.WriteAllTextAsync(page, "vitamin D prevents colds.", Encoding.UTF8);
            var fs = new FileSystemSource(directory, "docs");
            var reference = new SourceRef { SourceId = "docs", Locator = "a.md", QueryId = "q1" };
            var resolution = await fs.ResolveCapturedAsync(reference);
            Assert.Equal("vitamin D prevents colds.", resolution.Content);
            Assert.True(resolution.Complete);
            Assert.Equal(await File.ReadAllBytesAsync(page), resolution.Raw);
            Assert.Equal("text/markdown", resolution.ContentType);
            var capture = Capture.Build(
                sourceId: reference.SourceId,
                locator: reference.Locator,
                resolution: resolution,
                extractor: fs.CaptureIdentity(reference));
            Assert.Equal(CaptureStatus.Ok, capture.Status);
            Assert.Equal(Capture.RawDigest(await File.ReadAllBytesAsync(page)), capture.RawSha256);
            Assert.Equal((await File.ReadAllBytesAsync(page)).Length, capture.RawBytes);
            Assert.Equal("FileSystemSource", capture.Extractor!.Id);
            Assert.False(string.IsNullOrEmpty(capture.Extractor.Version));
            Assert.True(Capture.VerifyCaptureBytes(capture, await File.ReadAllBytesAsync(page)));
            Assert.False(Capture.VerifyCaptureBytes(capture, "tampered"u8.ToArray()));

            var csvPath = Path.Combine(directory, "t.csv");
            var csvBytes = "name,amount\na,1\nb,2\n"u8.ToArray();
            await File.WriteAllBytesAsync(csvPath, csvBytes);
            var csv = new CsvSource(directory, "tables");
            var csvRef = new SourceRef { SourceId = "tables", Locator = "t.csv" };
            var csvResolution = await csv.ResolveCapturedAsync(csvRef);
            var table = Assert.IsType<SourceTable>(csvResolution.Content);
            Assert.Equal(["name", "amount"], table.Columns);
            Assert.Equal(2, table.Rows.Count);
            var csvCapture = Capture.Build(
                sourceId: csvRef.SourceId,
                locator: csvRef.Locator,
                resolution: csvResolution,
                extractor: csv.CaptureIdentity(csvRef));
            Assert.Equal(Capture.RawDigest(csvBytes), csvCapture.RawSha256);
            Assert.Equal("text/csv", csvCapture.ContentType);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task WebSource_ResolveCaptured_Pins_Raw_Response_And_Revision()
    {
        var body = "<html><title>T</title><body><p>hello</p></body></html>"u8.ToArray();
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body),
            };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html");
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
            return response;
        }));
        using var source = new WebSource(["https://example.test/page"], "web", client: client);
        var reference = new SourceRef { SourceId = "web", Locator = "https://example.test/page" };
        var resolution = await source.ResolveCapturedAsync(reference);
        var text = Assert.IsType<string>(resolution.Content);
        Assert.Contains("hello", text);
        Assert.Equal(body, resolution.Raw);
        Assert.Equal("text/html", resolution.ContentType);
        Assert.Equal("\"v1\"", resolution.SourceRevision);
        Assert.True(resolution.Complete);
    }

    [Fact]
    public async Task Generic_Source_Falls_Back_To_Partial_Capture()
    {
        var source = new InMemorySource();
        var reference = new SourceRef { SourceId = "memory", Locator = "x" };
        var resolution = await source.ResolveCapturedAsync(reference);
        Assert.Equal("payload:x", resolution.Content);
        Assert.False(resolution.Complete);
        var capture = Capture.Build("memory", "x", resolution: resolution, extractor: source.CaptureIdentity(reference));
        Assert.Equal(CaptureStatus.Partial, capture.Status);
        Assert.NotEmpty(capture.RawSha256);
        Assert.NotNull(resolution.Raw);
    }

    private sealed class InMemorySource : ISource
    {
        public string SourceId => "memory";
        public bool Preferred => false;
        public ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<object?>($"payload:{reference.Locator}");
    }

    [Fact]
    public void Extractor_Identity_Changes_Capture_Hash()
    {
        var resolution = new ResolvedSource
        {
            Content = "text",
            Raw = "text"u8.ToArray(),
            ContentType = "text/plain",
            Complete = true,
        };
        var first = Capture.Build("s", "l", resolution: resolution, extractor: new ExtractorIdentity { Id = "parser", Version = "1" });
        var second = Capture.Build("s", "l", resolution: resolution, extractor: new ExtractorIdentity { Id = "parser", Version = "2" });
        Assert.Equal(first.RawSha256, second.RawSha256);
        Assert.NotEqual(Audit.DataHash(first), Audit.DataHash(second));
    }

    [Fact]
    public async Task Materialize_Doc_Capture_Creates_Linked_Receipts_And_Records_Failure()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-matcap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var page = Path.Combine(directory, "a.md");
            await File.WriteAllTextAsync(page, "vitamin D prevents colds.", Encoding.UTF8);
            var source = new FileSystemSource(directory, "docs");

            async Task<Context> BuildAsync()
            {
                var flow = new Flow("captured");
                var refs = flow.Input<SourceRef>();
                var docs = flow.AddMaterializeDoc<Doc>(
                    refs,
                    textField: "content",
                    fieldMap: new Dictionary<string, string> { ["path"] = "locator" },
                    capture: true);
                flow.Output(docs);
                var resources = new RuntimeResources();
                resources.RegisterSource(source);
                var context = new Context(resources);
                context.Create(new SourceRef { SourceId = "docs", Locator = "a.md" }, "ref:a");
                await flow.BuildApplication(new RunConfig { Resources = resources }).RunAsync(context);
                return context;
            }

            var context = await BuildAsync();
            var capture = Assert.Single(context.List<SourceCapture>());
            Assert.Equal("capture:resolved:ref:a", capture.Id);
            Assert.Equal(CaptureStatus.Ok, capture.Data.Status);
            Assert.Equal(Capture.RawDigest(await File.ReadAllBytesAsync(page)), capture.Data.RawSha256);
            Assert.Equal("FileSystemSource", capture.Data.Extractor!.Id);
            Assert.Equal("a.md", capture.Data.Retrieval["locator"]);
            var doc = Assert.Single(context.List<Doc>());
            Assert.True(context.Get("resolved:ref:a") is not null);
            Assert.Equal([capture.Id], context.Related(doc.Id, Relations.ExtractedFrom).Select(item => item.Id).ToArray());
            Assert.Equal(["ref:a"], context.Related(capture.Id, Relations.MaterializedFrom).Select(item => item.Id).ToArray());

            var second = await BuildAsync();
            Assert.Equal(
                Audit.DataHash(second.Latest<SourceCapture>()!.Data),
                Audit.DataHash(capture.Data));

            var errors = new List<Exception?>();
            var failedFlow = new Flow("failed-capture");
            var failedInput = failedFlow.Input<SourceRef>();
            failedFlow.Output(failedFlow.AddMaterializeDoc<Doc>(
                failedInput,
                textField: "content",
                capture: true,
                onError: (_, error) => errors.Add(error)));
            var resources = new RuntimeResources();
            resources.RegisterSource(new BrokenSource());
            var failedContext = new Context(resources);
            failedContext.Create(new SourceRef { SourceId = "broken", Locator = "x" }, "ref:x");
            await failedFlow.BuildApplication(new RunConfig { Resources = resources }).RunAsync(failedContext);
            Assert.Single(errors);
            Assert.IsType<IOException>(errors[0]);
            var failedCapture = failedContext.Latest<SourceCapture>();
            Assert.NotNull(failedCapture);
            Assert.Equal(CaptureStatus.Failed, failedCapture!.Data.Status);
            Assert.Contains("disk unreadable", failedCapture.Data.Error);
            Assert.Empty(failedContext.List<Doc>());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Capture_Store_Roundtrip_And_Verify_Extraction_And_Attestations()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-capstore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var raw = "name,amount\na,1\n"u8.ToArray();
            var memory = new InMemoryCaptureStore();
            var digest = await memory.PutAsync(raw);
            Assert.Equal(Capture.RawDigest(raw), digest);
            Assert.Equal(raw, await memory.GetAsync(digest));
            Assert.Equal(1, memory.Count);

            var files = new FileCaptureStore(Path.Combine(directory, "captures"));
            Assert.Equal(digest, await files.PutAsync(raw));
            Assert.Equal(raw, await files.GetAsync(digest));
            Assert.Null(await files.GetAsync("../etc/passwd"));
            Assert.Null(await files.GetAsync(new string('0', 64)));

            var doc = new Doc("a", "parsed");
            var extractor = new ExtractorIdentity { Id = "csv", Version = "1", Kind = ExtractionKind.Deterministic };
            var capture = Capture.Build(
                "s",
                "a",
                resolution: new ResolvedSource { Content = doc, Raw = raw, Complete = true },
                extractor: extractor);
            var expectedHash = Audit.DataHash(doc);
            var matched = Capture.VerifyExtraction(capture, raw, expectedHash, _ => new Doc("a", "parsed"));
            Assert.Equal(ExtractionCheck.Match, matched.Status);
            var drifted = Capture.VerifyExtraction(capture, raw, expectedHash, _ => new Doc("a", "different"));
            Assert.Equal(ExtractionCheck.Drift, drifted.Status);
            var tampered = Capture.VerifyExtraction(capture, "tampered"u8.ToArray(), expectedHash, _ => doc);
            Assert.Equal(ExtractionCheck.Drift, tampered.Status);
            var modelCapture = Capture.Build(
                "s",
                "a",
                resolution: new ResolvedSource { Content = doc, Raw = raw, Complete = true },
                extractor: new ExtractorIdentity { Id = "llm", Kind = ExtractionKind.Model, ModelId = "m", PromptHash = "p" });
            Assert.Equal(
                ExtractionCheck.Unverifiable,
                Capture.VerifyExtraction(modelCapture, raw, expectedHash, _ => doc).Status);

            var first = new Attestation
            {
                AttestorId = "a1",
                KeyId = "key-1",
                Nonce = "n1",
                SubjectSha256 = expectedHash,
                Signature = "sig-1",
            };
            Assert.True(Capture.VerifyAttestation(first, expectedHash, (attestation, _) => attestation.Signature == "sig-1"));
            Assert.False(Capture.VerifyAttestation(first, "other", (attestation, _) => attestation.Signature == "sig-1"));
            var alias = new Attestation
            {
                AttestorId = "a2",
                KeyId = "key-1",
                Nonce = "n2",
                SubjectSha256 = expectedHash,
                Signature = "sig-2",
            };
            Assert.Contains("key-1", Capture.DuplicateAttestationKeys([first, alias]).Keys);
            var firstOutput = first with { OutputSha256 = "same-output" };
            var aliasOutput = alias with { OutputSha256 = "same-output" };
            var collisions = Capture.DuplicateAttestationOutputs([firstOutput, aliasOutput]);
            Assert.Equal(2, collisions["same-output"].Count);
            Assert.Empty(Capture.DuplicateAttestationOutputs([new Attestation { AttestorId = "solo", OutputSha256 = "unique-output" }]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Materialize_Doc_Archives_Raw_Capture()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-archivecap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var page = Path.Combine(directory, "a.md");
            await File.WriteAllTextAsync(page, "archived body", Encoding.UTF8);
            var source = new FileSystemSource(directory, "docs");
            var store = new FileCaptureStore(Path.Combine(directory, "captures"));
            var flow = new Flow("archived");
            var refs = flow.Input<SourceRef>();
            flow.Output(flow.AddMaterializeDoc<Doc>(
                refs,
                textField: "content",
                fieldMap: new Dictionary<string, string> { ["path"] = "locator" },
                capture: true,
                captureStore: store));
            var resources = new RuntimeResources();
            resources.RegisterSource(source);
            var context = new Context(resources);
            context.Create(new SourceRef { SourceId = "docs", Locator = "a.md" }, "ref:a");
            await flow.BuildApplication(new RunConfig { Resources = resources }).RunAsync(context);
            var capture = context.Latest<SourceCapture>();
            Assert.NotNull(capture);
            Assert.True(capture!.Data.RawArchived);
            Assert.Equal(await File.ReadAllBytesAsync(page), await store.GetAsync(capture.Data.RawSha256));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Knowledge_Pipeline_Attaches_Capture_To_Document_Archive_Chunks_And_Failures()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kncap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var docs = Path.Combine(directory, "docs");
            Directory.CreateDirectory(docs);
            var page = Path.Combine(docs, "a.md");
            await File.WriteAllTextAsync(page, "# A\n\nvitamin D prevents colds.\n", Encoding.UTF8);
            var expectedBytes = Encoding.UTF8.GetBytes(await File.ReadAllTextAsync(page));
            var archive = new InMemoryDocumentArchive();
            var store = new FileCaptureStore(Path.Combine(directory, "captures"));
            var pipeline = new KnowledgePipeline(
                new FilesystemConnector(docs, "docs"),
                new HashEmbedder(16),
                index: new MemoryIndex(),
                archive: archive,
                capture: true,
                captureStore: store);
            var report = await pipeline.RunAsync();
            Assert.Equal(0, report.DocumentsFailed);
            var stored = await archive.GetAsync("a.md", "docs");
            Assert.NotNull(stored);
            var capture = Capture.CaptureFromMetadata(stored!.Metadata);
            Assert.NotNull(capture);
            Assert.Equal(CaptureStatus.Ok, capture!.Status);
            Assert.Equal(Capture.RawDigest(expectedBytes), capture.RawSha256);
            Assert.True(capture.RawArchived);
            Assert.Equal("a.md", capture.Locator);
            Assert.Equal("docs", capture.SourceId);
            Assert.Equal("AutoExtractor", capture.Extractor!.Id);
            Assert.False(string.IsNullOrEmpty(capture.Extractor.ConfigSha256));
            Assert.Equal(expectedBytes, await store.GetAsync(capture.RawSha256));
            var hits = await pipeline.QueryAsync("vitamin");
            Assert.NotEmpty(hits);
            var hitCapture = Capture.CaptureFromMetadata(hits[0].Metadata);
            Assert.NotNull(hitCapture);
            Assert.Equal(capture.RawSha256, hitCapture!.RawSha256);

            var failing = new KnowledgePipeline(
                InMemoryConnector.FromText(new Dictionary<string, string> { ["a.md"] = "content" }, "docs"),
                new HashEmbedder(8),
                extractor: new BrokenExtractor(),
                index: new MemoryIndex(),
                capture: true);
            var failed = await failing.RunAsync(onError: DocumentErrorMode.Collect);
            Assert.Equal(1, failed.DocumentsFailed);
            var failure = Assert.Single(failed.Failures);
            Assert.NotNull(failure.Capture);
            Assert.Equal(CaptureStatus.Failed, failure.Capture!.Status);
            Assert.Equal("a.md", failure.Capture.Locator);
            Assert.Contains("cannot parse", failure.Capture.Error);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
