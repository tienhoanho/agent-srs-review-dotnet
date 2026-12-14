using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace SrsReview.Tests;

/// <summary>Dựng .docx tổng hợp cho test: tiêu đề Heading 1..3, đoạn văn, bảng.</summary>
public sealed class DocxBuilder
{
    private readonly List<OpenXmlElement> _body = [];

    public DocxBuilder Heading(int level, string text)
    {
        _body.Add(new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = $"Heading{level}" }), new Run(new Text(text))));
        return this;
    }

    public DocxBuilder Para(string text, bool italic = false)
    {
        var run = new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        if (italic)
        {
            run.PrependChild(new RunProperties(new Italic()));
        }

        _body.Add(new Paragraph(run));
        return this;
    }

    public DocxBuilder Table(params string[][] rows)
    {
        var t = new Table(new TableProperties(new TableBorders()));
        foreach (var r in rows)
        {
            t.Append(new TableRow(r.Select(c => new TableCell(new Paragraph(new Run(new Text(c) { Space = SpaceProcessingModeValues.Preserve }))))));
        }

        _body.Add(t);
        return this;
    }

    public byte[] Build()
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var styles = main.AddNewPart<StyleDefinitionsPart>();
            styles.Styles = new Styles(Enumerable.Range(1, 3).Select(i => new Style(
                new StyleName { Val = $"heading {i}" },
                new StyleParagraphProperties(new OutlineLevel { Val = i - 1 }))
            { Type = StyleValues.Paragraph, StyleId = $"Heading{i}" }));
            main.Document = new Document(new Body(_body.Select(e => e.CloneNode(true))));
        }

        return ms.ToArray();
    }
}
