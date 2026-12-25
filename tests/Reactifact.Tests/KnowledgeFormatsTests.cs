using System.IO.Compression;
using System.Text;
using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class KnowledgeFormatsTests
{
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

    private static byte[] Docx() => Zip(
        ("word/document.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Overview</w:t></w:r></w:p>
                <w:p><w:r><w:t>First paragraph</w:t></w:r></w:p>
                <w:p><w:r><w:t>Second</w:t></w:r><w:r><w:t xml:space="preserve"> part</w:t></w:r></w:p>
                <w:p><w:pPr><w:pStyle w:val="Heading2"/></w:pPr><w:r><w:t>Details</w:t></w:r></w:p>
                <w:p><w:r><w:t>Body two</w:t></w:r></w:p>
                <w:tbl>
                  <w:tr><w:tc><w:p><w:r><w:t>Name</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Value</w:t></w:r></w:p></w:tc></w:tr>
                  <w:tr><w:tc><w:p><w:r><w:t>Alpha</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>1</w:t></w:r></w:p></w:tc></w:tr>
                </w:tbl>
              </w:body>
            </w:document>
            """));

    private static byte[] Xlsx() => Zip(
        ("xl/workbook.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="Data" sheetId="1" r:id="rId1"/></sheets>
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
              <si><t>Name</t></si><si><t>Count</t></si><si><t>Widgets</t></si>
            </sst>
            """),
        ("xl/worksheets/sheet1.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c></row>
                <row r="2"><c r="A2" t="s"><v>2</v></c><c r="B2"><v>2.0</v></c></row>
                <row r="3"></row>
                <row r="4"><c r="A4" t="inlineStr"><is><t>Inline</t></is></c><c r="C4"><v>1.5</v></c></row>
              </sheetData>
            </worksheet>
            """));

    private static byte[] Pptx() => Zip(
        ("ppt/presentation.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                            xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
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
            <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                   xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <p:cSld><p:spTree>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="1" name="Title"/><p:cNvSpPr/><p:nvPr><p:ph type="title"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>Roadmap</a:t></a:r></a:p></p:txBody>
                </p:sp>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="2" name="Body"/><p:cNvSpPr/><p:nvPr><p:ph type="body"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>Item one</a:t></a:r></a:p><a:p><a:r><a:t>Item two</a:t></a:r></a:p></p:txBody>
                </p:sp>
                <p:graphicFrame>
                  <a:graphic><a:graphicData><a:tbl>
                    <a:tr><a:tc><a:txBody><a:p><a:r><a:t>Col</a:t></a:r></a:p></a:txBody></a:tc><a:tc><a:txBody><a:p><a:r><a:t>Val</a:t></a:r></a:p></a:txBody></a:tc></a:tr>
                  </a:tbl></a:graphicData></a:graphic>
                </p:graphicFrame>
              </p:spTree></p:cSld>
            </p:sld>
            """),
        ("docProps/core.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties"
                               xmlns:dc="http://purl.org/dc/elements/1.1/">
              <dc:title>Deck Title</dc:title>
            </cp:coreProperties>
            """));

    private static byte[] Pdf(string title = "Test PDF", bool compress = false)
    {
        var content = "BT /F1 12 Tf 72 720 Td (Hello PDF) Tj 0 -14 Td [(Second) -200 (line)] TJ ET";
        byte[] contentBytes = Encoding.Latin1.GetBytes(content);
        if (compress)
        {
            using var output = new MemoryStream();
            using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(contentBytes);
            }
            contentBytes = output.ToArray();
        }
        var parts = new List<byte[]>();
        void Add(string text) => parts.Add(Encoding.Latin1.GetBytes(text));
        Add("%PDF-1.4\n");
        Add("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Add("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        Add("3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>\nendobj\n");
        Add($"4 0 obj\n<< /Length {contentBytes.Length}{(compress ? " /Filter /FlateDecode" : "")} >>\nstream\n");
        parts.Add(contentBytes);
        Add("\nendstream\nendobj\n");
        Add($"5 0 obj\n<< /Title ({title}) >>\nendobj\n");
        Add("trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        using var result = new MemoryStream();
        foreach (var part in parts)
        {
            result.Write(part);
        }
        return result.ToArray();
    }

    [Fact]
    public async Task Docx_Extracts_Headings_Paragraphs_And_Tables()
    {
        var document = await new DocxExtractor().ExtractAsync(new RawDocument
        {
            Uri = "report.docx",
            ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Data = Docx(),
        });
        Assert.Equal("Overview", document.Title);
        Assert.Equal(3, document.Sections.Count);
        Assert.Equal("Overview", document.Sections[0].Heading);
        Assert.Contains("First paragraph", document.Sections[0].Body);
        Assert.Contains("Second part", document.Sections[0].Body);
        Assert.Equal("Details", document.Sections[1].Heading);
        Assert.Equal("Body two", document.Sections[1].Body);
        Assert.Equal("Table 1", document.Sections[2].Heading);
        Assert.Contains("Name | Value", document.Sections[2].Body);
        Assert.Contains("Alpha | 1", document.Sections[2].Body);
    }

    [Fact]
    public async Task Xlsx_Extracts_Sheets_With_Shared_Inline_And_Numeric_Cells()
    {
        var document = await new XlsxExtractor().ExtractAsync(new RawDocument
        {
            Uri = "data.xlsx",
            ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            Data = Xlsx(),
        });
        var section = Assert.Single(document.Sections);
        Assert.Equal("Data", section.Heading);
        var lines = section.Body.Split('\n');
        Assert.Equal("Name | Count", lines[0]);
        Assert.Equal("Widgets | 2", lines[1]);
        Assert.Equal("Inline |  | 1.5", lines[2]);
        await Assert.ThrowsAsync<KnowledgeException>(() =>
            new XlsxExtractor(maxRows: 1).ExtractAsync(new RawDocument
            {
                Uri = "data.xlsx",
                ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                Data = Xlsx(),
            }).AsTask());
        await Assert.ThrowsAsync<KnowledgeException>(() =>
            new XlsxExtractor(maxCells: 2).ExtractAsync(new RawDocument
            {
                Uri = "data.xlsx",
                ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                Data = Xlsx(),
            }).AsTask());
    }

    [Fact]
    public async Task Pptx_Extracts_Slide_Titles_Bodies_Tables_And_Core_Title()
    {
        var document = await new PptxExtractor().ExtractAsync(new RawDocument
        {
            Uri = "slides.pptx",
            ContentType = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            Data = Pptx(),
        });
        Assert.Equal("Deck Title", document.Title);
        var slide = Assert.Single(document.Sections);
        Assert.Equal("Roadmap", slide.Heading);
        Assert.Contains("Item one", slide.Body);
        Assert.Contains("Item two", slide.Body);
        Assert.Contains("Col | Val", slide.Body);
        await Assert.ThrowsAsync<KnowledgeException>(() =>
            new DocxExtractor().ExtractAsync(new RawDocument { Uri = "bad.docx", Data = [1, 2, 3] }).AsTask());
    }

    [Fact]
    public async Task Pdf_Extracts_Page_Text_And_Title_For_Plain_And_Flate_Streams()
    {
        var plain = await new PdfExtractor().ExtractAsync(new RawDocument
        {
            Uri = "doc.pdf",
            ContentType = "application/pdf",
            Data = Pdf(),
        });
        Assert.Equal("Test PDF", plain.Title);
        var page = Assert.Single(plain.Sections);
        Assert.Equal("Page 1", page.Heading);
        Assert.Contains("Hello PDF", page.Body);
        Assert.Contains("Second line", page.Body);

        var compressed = await new PdfExtractor().ExtractAsync(new RawDocument
        {
            Uri = "doc.pdf",
            ContentType = "application/pdf",
            Data = Pdf(compress: true),
        });
        Assert.Contains("Hello PDF", Assert.Single(compressed.Sections).Body);
        await Assert.ThrowsAsync<KnowledgeException>(() =>
            new PdfExtractor().ExtractAsync(new RawDocument { Uri = "bad.pdf", Data = Encoding.ASCII.GetBytes("nope") }).AsTask());
    }

    [Fact]
    public async Task Pdf_Handles_Deep_Page_Tree_And_Caps_Decompressed_Streams()
    {
        const int depth = 2_000;
        var deep = new StringBuilder("%PDF-1.4\n");
        deep.Append("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        for (var i = 2; i <= depth; i++)
        {
            deep.Append($"{i} 0 obj\n<< /Type /Pages /Kids [{i + 1} 0 R] >>\nendobj\n");
        }
        deep.Append($"{depth + 1} 0 obj\n<< /Type /Page >>\nendobj\n");
        var deepDocument = await new PdfExtractor().ExtractAsync(new RawDocument
        {
            Uri = "deep.pdf",
            ContentType = "application/pdf",
            Data = Encoding.Latin1.GetBytes(deep.ToString()),
        });
        Assert.Equal("Page 1", Assert.Single(deepDocument.Sections).Heading);

        var bomb = new byte[9 * 1024 * 1024];
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(bomb);
        }
        var stream = compressed.ToArray();
        var parts = new List<byte[]>();
        void Add(string text) => parts.Add(Encoding.Latin1.GetBytes(text));
        Add("%PDF-1.4\n");
        Add("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Add("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        Add("3 0 obj\n<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>\nendobj\n");
        Add($"4 0 obj\n<< /Length {stream.Length} /Filter /FlateDecode >>\nstream\n");
        parts.Add(stream);
        Add("\nendstream\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");
        using var pdf = new MemoryStream();
        foreach (var part in parts)
        {
            pdf.Write(part);
        }
        var capped = await new PdfExtractor().ExtractAsync(new RawDocument
        {
            Uri = "bomb.pdf",
            ContentType = "application/pdf",
            Data = pdf.ToArray(),
        });
        Assert.Equal("", Assert.Single(capped.Sections).Body);
    }

    [Fact]
    public async Task AutoExtractor_Dispatches_Office_And_Pdf_By_Suffix()
    {
        var auto = new AutoExtractor();
        var docx = await auto.ExtractAsync(new RawDocument
        {
            Uri = "report.docx",
            ContentType = "application/octet-stream",
            Data = Docx(),
        });
        Assert.Equal("Overview", docx.Title);
        var pdf = await auto.ExtractAsync(new RawDocument
        {
            Uri = "doc.pdf",
            ContentType = "application/octet-stream",
            Data = Pdf(),
        });
        Assert.Equal("Test PDF", pdf.Title);
        var pptx = await auto.ExtractAsync(new RawDocument
        {
            Uri = "slides.pptx",
            ContentType = "application/octet-stream",
            Data = Pptx(),
        });
        Assert.Equal("Deck Title", pptx.Title);
    }
}
