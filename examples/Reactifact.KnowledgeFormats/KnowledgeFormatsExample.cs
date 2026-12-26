using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Reactifact.Knowledge;
using Reactifact.Logging;

namespace Reactifact.KnowledgeFormats;

/// <summary>Prepared corpus, pipeline, index, archive, ledger and registry for one data directory.</summary>
public sealed record KnowledgeFormatsWorkspace(
    string DataDir,
    string Corpus,
    KnowledgePipeline Pipeline,
    SqliteIndex Index,
    SqliteDocumentArchive Archive,
    SqliteJobLedger Ledger,
    string StatePath,
    DictionaryPipelineRegistry Registry)
{
    /// <summary>Runs the registered incremental ingest spec through the job ledger.</summary>
    public async Task<IngestReport> RunIngestAsync(CancellationToken cancellationToken = default)
    {
        var reports = await KnowledgeJobRunner.RunSpecsAsync(
            [new IngestSpec { SourceId = "formats", Incremental = true, StatePath = StatePath }],
            Registry,
            Ledger,
            worker: $"example@{Environment.MachineName}",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return reports[0];
    }
}

/// <summary>
/// Production-shaped ingestion demo: one corpus with Markdown, CSV, JSON, XML,
/// XLSX, DOCX, PPTX and PDF files, indexed through a SQLite job ledger.
/// </summary>
public static class KnowledgeFormatsExample
{
    /// <summary>Resolves the data directory used by the CLI and web host.</summary>
    public static string ResolveDataDir(string? value = null) =>
        Path.GetFullPath(value
                         ?? Environment.GetEnvironmentVariable("KNOWLEDGE_FORMATS_DATA")
                         ?? Path.Combine(Directory.GetCurrentDirectory(), ".knowledge-formats"));

    /// <summary>Creates/opens the corpus, pipeline, stores and job ledger in <paramref name="dataDir"/>.</summary>
    public static KnowledgeFormatsWorkspace Prepare(string? dataDir = null, bool reset = false)
    {
        var resolved = ResolveDataDir(dataDir);
        if (reset && Directory.Exists(resolved))
        {
            Directory.Delete(resolved, recursive: true);
        }
        Directory.CreateDirectory(resolved);
        var corpus = Path.Combine(resolved, "corpus");
        if (!File.Exists(Path.Combine(corpus, ".generated")))
        {
            GenerateCorpus(corpus);
        }
        var index = new SqliteIndex(Path.Combine(resolved, "knowledge.db"), dimensions: 128);
        var archive = new SqliteDocumentArchive(Path.Combine(resolved, "archive.db"));
        var pipeline = new KnowledgePipeline(
            new FilesystemConnector(corpus, sourceId: "formats",
                extensions: [".md", ".csv", ".json", ".xml", ".xlsx", ".docx", ".pptx", ".pdf"]),
            new HashEmbedder(128),
            extractor: new AutoExtractor(),
            chunker: new SectionsChunker(300, 40),
            index: index,
            archive: archive);
        var registry = new DictionaryPipelineRegistry(new Dictionary<string, Func<KnowledgePipeline>>
        {
            ["formats"] = () => pipeline,
        });
        var ledger = new SqliteJobLedger(Path.Combine(resolved, "jobs.sqlite3"));
        var statePath = Path.Combine(resolved, "state.sqlite3");
        return new KnowledgeFormatsWorkspace(resolved, corpus, pipeline, index, archive, ledger, statePath, registry);
    }

    /// <summary>Runs the corpus build, job-ledger sync and hybrid query demo (or the <c>serve</c>/<c>web</c> host).</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.KnowledgeFormats — multi-format corpus + SQLite job ledger

                Usage:
                  dotnet run --project examples/Reactifact.KnowledgeFormats -- [--data <dir>] [--json] [--reset]
                  dotnet run --project examples/Reactifact.KnowledgeFormats -- serve [--data <dir>] [--url=<url>] [--no-ingest]

                Options:
                  --data <dir>   data directory (default .knowledge-formats)
                  --reset        delete the generated corpus and stores first
                  --json         machine-readable output
                  --url=<url>    web listen address for serve (default http://127.0.0.1:5085)
                  --no-ingest    serve the existing index without running ingest
                """).ConfigureAwait(false);
            return 0;
        }
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var dataDir = args.FirstOrDefault(argument => argument.StartsWith("--data=", StringComparison.Ordinal))?[7..];
        var reset = args.Contains("--reset", StringComparer.OrdinalIgnoreCase);
        if (args.Contains("serve", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("web", StringComparer.OrdinalIgnoreCase))
        {
            var url = args.FirstOrDefault(argument => argument.StartsWith("--url=", StringComparison.Ordinal))?[6..]
                      ?? "http://127.0.0.1:5085";
            var ingest = !args.Contains("--no-ingest", StringComparer.OrdinalIgnoreCase);
            await using var web = KnowledgeFormatsWeb.BuildWebApplication(dataDir, url, ingest, reset);
            await output.WriteLineAsync($"Knowledge formats web: {url}").ConfigureAwait(false);
            await output.WriteLineAsync($"Knowledge page: {url}/knowledge/  Query: {url}/api/query?q=gpu&top_k=3")
                .ConfigureAwait(false);
            await web.RunAsync().ConfigureAwait(false);
            return 0;
        }
        var workspace = Prepare(dataDir, reset);
        var report = await workspace.RunIngestAsync().ConfigureAwait(false);
        if (report.Status is IngestStatus.Failed or IngestStatus.Partial)
        {
            await error.WriteLineAsync($"ingestion failed: {report.Error ?? report.Status.ToString()}").ConfigureAwait(false);
            return 1;
        }
        var hits = await workspace.Pipeline.QueryAsync("gpu cost alerts security", topK: 5, hybrid: true).ConfigureAwait(false);
        var jobs = await workspace.Ledger.ListAsync(sourceId: "formats", limit: 5).ConfigureAwait(false);
        if (json)
        {
            var payload = new Dictionary<string, object?>
            {
                ["source_id"] = report.SourceId,
                ["status"] = report.Status.ToString().ToLowerInvariant(),
                ["documents_ingested"] = report.DocumentsIngested,
                ["chunks_indexed"] = report.ChunksIndexed,
                ["documents_changed"] = report.DocumentsChanged,
                ["documents_skipped"] = report.DocumentsSkipped,
                ["jobs"] = jobs.Select(job => job.ToDictionary()).ToArray(),
                ["hits"] = hits.Select(hit => new Dictionary<string, object?>
                {
                    ["source_uri"] = hit.SourceUri,
                    ["score"] = Math.Round(hit.Score, 4),
                    ["score_kind"] = hit.ScoreKind,
                    ["text"] = hit.Text,
                }).ToArray(),
            };
            await output.WriteLineAsync(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                .ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync("knowledge formats — one corpus, eight extractors, one job ledger\n").ConfigureAwait(false);
        await output.WriteLineAsync(
            FormattableString.Invariant($"ingest: {report.SourceId} status={report.Status} docs={report.DocumentsIngested} chunks={report.ChunksIndexed} changed={report.DocumentsChanged} skipped={report.DocumentsSkipped} duration={report.DurationMs:F1}ms"))
            .ConfigureAwait(false);
        await output.WriteLineAsync($"archive: {workspace.Archive.ListDocumentsAsync("formats").AsTask().GetAwaiter().GetResult().Count} documents").ConfigureAwait(false);
        await output.WriteLineAsync("\nlatest jobs:").ConfigureAwait(false);
        foreach (var job in jobs)
        {
            await output.WriteLineAsync(
                $"  {job.Id[..8]} {job.Status.ToWireValue(),-8} {job.SourceId} attempt={job.Attempt} worker={job.Worker}")
                .ConfigureAwait(false);
        }
        await output.WriteLineAsync("\nhybrid query: gpu cost alerts security").ConfigureAwait(false);
        foreach (var hit in hits)
        {
            await output.WriteLineAsync(
                FormattableString.Invariant($"  {hit.Score:F3} [{hit.ScoreKind}] {hit.SourceUri} — {Preview(hit.Text)}"))
                .ConfigureAwait(false);
        }
        await output.WriteLineAsync($"\ndata: {workspace.DataDir}").ConfigureAwait(false);
        return 0;
    }

    private static string Preview(string text)
    {
        var normalized = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length > 120 ? normalized[..120] + "…" : normalized;
    }

    private static void GenerateCorpus(string corpus)
    {
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "handbook.md"),
            "# Operations handbook\n\nAlerts fire when response time exceeds 500 ms and 5xx share exceeds 2%.\n\n## Security\n\nUse SSO and bearer tokens for API access.\n");
        File.WriteAllText(Path.Combine(corpus, "costs.csv"),
            "service,gpu cost usd,alerts\napi,1200,2%\nbatch,2380,5%\n");
        File.WriteAllText(Path.Combine(corpus, "policy.json"),
            "{\"refund\":{\"window\":\"30 days\"},\"security\":{\"sso\":true,\"tokens\":\"bearer\"}}");
        File.WriteAllText(Path.Combine(corpus, "catalog.xml"),
            "<catalog><item id=\"1\">GPU cluster A</item><item id=\"2\">Alerting gateway</item></catalog>");
        File.WriteAllBytes(Path.Combine(corpus, "pricing.xlsx"), Workbook());
        File.WriteAllBytes(Path.Combine(corpus, "security.docx"), Document());
        File.WriteAllBytes(Path.Combine(corpus, "roadmap.pptx"), Slides());
        File.WriteAllBytes(Path.Combine(corpus, "capacity.pdf"), Pdf());
        File.WriteAllText(Path.Combine(corpus, ".generated"), DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
    }

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }

    private static byte[] Workbook() => Zip(
        ("xl/workbook.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="Pricing" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """),
        ("xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """),
        ("xl/sharedStrings.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <si><t>Plan</t></si><si><t>GPU cost usd</t></si><si><t>Starter</t></si><si><t>Enterprise</t></si>
            </sst>
            """),
        ("xl/worksheets/sheet1.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row>
                <row r="2"><c r="A2" t="s"><v>2</v></c><c r="B2"><v>1200</v></c></row>
                <row r="3"><c r="A3" t="s"><v>3</v></c><c r="B3"><v>2380</v></c></row>
              </sheetData>
            </worksheet>
            """));

    private static byte[] Document() => Zip(
        ("word/document.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Security</w:t></w:r></w:p>
                <w:p><w:r><w:t>Use SSO and bearer tokens for API access.</w:t></w:r></w:p>
                <w:tbl>
                  <w:tr><w:tc><w:p><w:r><w:t>Role</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Access</w:t></w:r></w:p></w:tc></w:tr>
                  <w:tr><w:tc><w:p><w:r><w:t>engineer</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>edit projects</w:t></w:r></w:p></w:tc></w:tr>
                </w:tbl>
              </w:body>
            </w:document>
            """));

    private static byte[] Slides() => Zip(
        ("ppt/presentation.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <p:sldIdLst><p:sldId id="256" r:id="rId1"/></p:sldIdLst>
            </p:presentation>
            """),
        ("ppt/_rels/presentation.xml.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide" Target="slides/slide1.xml"/>
            </Relationships>
            """),
        ("ppt/slides/slide1.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <p:cSld><p:spTree>
                <p:sp><p:nvSpPr><p:cNvPr id="1" name="Title"/><p:cNvSpPr/><p:nvPr><p:ph type="title"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>Roadmap</a:t></a:r></a:p></p:txBody></p:sp>
                <p:sp><p:nvSpPr><p:cNvPr id="2" name="Body"/><p:cNvSpPr/><p:nvPr><p:ph type="body"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>GPU capacity planning and alerting rollout</a:t></a:r></a:p></p:txBody></p:sp>
              </p:spTree></p:cSld>
            </p:sld>
            """));

    private static byte[] Pdf()
    {
        var content = Encoding.Latin1.GetBytes("BT /F1 12 Tf 72 720 Td (GPU capacity planning uses reserved instances for predictable cost.) Tj ET");
        using var stream = new MemoryStream();
        void Add(string text) => stream.Write(Encoding.Latin1.GetBytes(text));
        Add("%PDF-1.4\n");
        Add("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Add("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        Add("3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>\nendobj\n");
        Add($"4 0 obj\n<< /Length {content.Length} >>\nstream\n");
        stream.Write(content);
        Add("\nendstream\nendobj\n");
        Add("5 0 obj\n<< /Title (Capacity planning) >>\nendobj\n");
        Add("trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        return stream.ToArray();
    }
}
