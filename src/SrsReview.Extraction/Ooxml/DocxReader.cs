using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using SrsReview.Domain;
using SrsReview.Domain.Documents;
using SrsReview.Extraction.Structure;
using DParagraph = SrsReview.Domain.Documents.Paragraph;
using DTable = SrsReview.Domain.Documents.Table;
using WParagraph = DocumentFormat.OpenXml.Wordprocessing.Paragraph;
using WTable = DocumentFormat.OpenXml.Wordprocessing.Table;

namespace SrsReview.Extraction.Ooxml;

/// <summary>
/// Bước 2: tách OOXML thành <see cref="DocModel"/>. Thân tài liệu đọc tuần tự bằng <see cref="OpenXmlReader"/>
/// (mỗi lần chỉ nạp một khối cấp body), styles.xml và numbering.xml nhỏ nên nạp dạng cây.
/// </summary>
public sealed class DocxReader
{
    /// <summary>Trần giải nén để chặn zip bomb.</summary>
    public long MaxUncompressedBytes { get; init; } = 512L << 20;

    public DocModel Read(byte[] data, string fileName)
    {
        GuardZip(data);
        try
        {
            using var ms = new MemoryStream(data, writable: false);
            using var doc = WordprocessingDocument.Open(ms, false, new OpenSettings { AutoSave = false });
            return Read(doc, fileName);
        }
        catch (Exception e) when (e is OpenXmlPackageException or InvalidDataException or FileFormatException or System.Xml.XmlException)
        {
            // hợp đồng: detail không chứa tên tệp / chữ tài liệu
            throw new AgentError("parse_failed", "INPUT-005", "read", "Không đọc được tệp: .docx hỏng");
        }
    }

    private void GuardZip(byte[] data)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            long total = 0;
            if (zip.Entries.Count > 20000)
            {
                throw new AgentError("input_invalid", "INPUT-004", "read", "Tệp .docx có quá nhiều phần");
            }

            foreach (var e in zip.Entries)
            {
                total += e.Length;
                if (total > MaxUncompressedBytes)
                {
                    throw new AgentError("input_invalid", "INPUT-004", "read", "Tệp .docx giải nén vượt cỡ cho phép");
                }
            }

            if (zip.GetEntry("word/document.xml") is null && !zip.Entries.Any(x => x.FullName.EndsWith("document.xml", StringComparison.Ordinal)))
            {
                throw new AgentError("unsupported_format", "AGT-101", "read", "Tệp không phải .docx (thiếu word/document.xml)");
            }
        }
        catch (InvalidDataException)
        {
            throw new AgentError("unsupported_format", "AGT-101", "read", "Tệp không phải .docx (không phải gói zip)");
        }
    }

    internal static DocModel Read(WordprocessingDocument doc, string fileName)
    {
        var main = doc.MainDocumentPart ?? throw new AgentError("parse_failed", "INPUT-005", "read", "Thiếu phần thân tài liệu");
        var styles = new StyleCatalog(main.StyleDefinitionsPart?.Styles);
        var numbering = new NumberingEngine(main.NumberingDefinitionsPart?.Numbering);
        var fields = new FieldState();
        var walker = new RunWalker(fields);
        var blocks = new List<Block>();
        int deletions = 0, insertions = 0;

        void Emit(OpenXmlElement el)
        {
            switch (el)
            {
                case WParagraph p:
                    var (para, del, ins) = ReadParagraph(p, blocks.Count, styles, numbering, walker);
                    deletions += del;
                    insertions += ins;
                    blocks.Add(para);
                    break;
                case WTable t:
                    blocks.Add(ReadTable(t, blocks.Count, styles, numbering, walker));
                    break;
                case SdtBlock sdt:
                    foreach (var c in sdt.SdtContentBlock?.ChildElements ?? Enumerable.Empty<OpenXmlElement>())
                    {
                        Emit(c);
                    }

                    break;
                case CustomXmlBlock cx:
                    foreach (var c in cx.ChildElements)
                    {
                        Emit(c);
                    }

                    break;
            }
        }

        using (var reader = OpenXmlReader.Create(main))
        {
            var inBody = false;
            while (!reader.EOF)
            {
                if (!inBody)
                {
                    if (!reader.Read())
                    {
                        break;
                    }

                    if (reader.ElementType == typeof(Body) && reader.IsStartElement)
                    {
                        inBody = true;
                        if (!reader.ReadFirstChild())
                        {
                            break;
                        }

                        continue;
                    }

                    continue;
                }

                if (!reader.IsStartElement)
                {
                    if (!reader.Read())
                    {
                        break;
                    }

                    if (reader.ElementType == typeof(Body))
                    {
                        break;
                    }

                    continue;
                }

                var t = reader.ElementType;
                if (t == typeof(WParagraph) || t == typeof(WTable) || t == typeof(SdtBlock) || t == typeof(CustomXmlBlock))
                {
                    // LoadCurrentElement nạp khối hiện tại và đưa con trỏ sang phần tử kế tiếp.
                    Emit(reader.LoadCurrentElement()!);
                }
                else if (!reader.ReadNextSibling())
                {
                    break;
                }
            }
        }

        var withHeadings = HeadingDetector.Apply(blocks);
        var sections = SectionBuilder.Build(withHeadings);
        return new DocModel
        {
            FileName = fileName,
            Blocks = withHeadings,
            Sections = sections,
            CoreProperties = CoreProps(doc),
            TrackedDeletions = deletions,
            TrackedInsertions = insertions,
        };
    }

    private static Dictionary<string, string> CoreProps(WordprocessingDocument doc)
    {
        var p = doc.PackageProperties;
        var d = new Dictionary<string, string>();
        void Put(string k, string? v)
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                d[k] = v;
            }
        }

        Put("title", p.Title);
        Put("subject", p.Subject);
        Put("creator", p.Creator);
        Put("lastModifiedBy", p.LastModifiedBy);
        Put("version", p.Version);
        Put("modified", p.Modified?.ToString("O"));
        return d;
    }

    private static (DParagraph Para, int Del, int Ins) ReadParagraph(
        WParagraph p, int index, StyleCatalog styles, NumberingEngine numbering, RunWalker walker)
    {
        var ppr = p.ParagraphProperties;
        var styleId = ppr?.ParagraphStyleId?.Val?.Value ?? "";
        var style = styles.Get(styleId);
        var r = walker.Walk(p, style);
        var text = TextNorm.Clean(r.Text.ToString());
        // Đoạn rỗng chỉ mang dấu ngắt section (sectPr): Word không đánh số (mục lục của biểu mẫu BM_SRS xác nhận).
        var sectionBreakOnly = text.Length == 0 && r.Drawings.Count == 0 && ppr?.SectionProperties is not null;
        var (numText, numId, ilvl) = sectionBreakOnly ? ("", null, null) : Number(ppr, style, numbering);

        int? outline = ppr?.OutlineLevel?.Val?.Value is { } ol ? ol : null;
        var source = HeadingSource.None;
        int? level = null;
        if (outline is >= 0 and <= 8)
        {
            source = HeadingSource.Outline;
            level = outline + 1;
        }
        else if (outline is null && style.OutlineLevel is { } so)
        {
            source = HeadingSource.Style;
            level = so + 1;
        }

        var inToc = r.TouchedToc || style.Name.StartsWith("toc", StringComparison.OrdinalIgnoreCase)
                    || style.Name.StartsWith("table of figures", StringComparison.OrdinalIgnoreCase);
        if (inToc || text.Length == 0)
        {
            level = null;
            source = HeadingSource.None;
        }

        var para = new DParagraph(index)
        {
            Text = text,
            StyleId = style.Id,
            StyleName = style.Name,
            NumberText = numText,
            NumId = numId,
            Ilvl = ilvl,
            HeadingLevel = level,
            HeadingSource = source,
            InToc = inToc,
            AllBold = r.Chars > 0 && r.BoldChars == r.Chars,
            ItalicRatio = r.Chars == 0 ? 0 : (double)r.ItalicChars / r.Chars,
            Drawings = r.Drawings,
            Fields = r.Fields,
        };
        return (para, r.Deletions, r.Insertions);
    }

    /// <summary>numPr trên đoạn, nếu không có thì kế thừa từ style.</summary>
    private static (string Text, int? NumId, int? Ilvl) Number(ParagraphProperties? ppr, StyleInfo style, NumberingEngine numbering)
    {
        var numPr = ppr?.NumberingProperties;
        int? numId = numPr?.NumberingId?.Val?.Value is { } n ? n : style.NumId;
        int? ilvl = numPr?.NumberingLevelReference?.Val?.Value is { } l ? l : style.Ilvl ?? 0;
        if (numId is null or 0)
        {
            return ("", null, null);
        }

        return (numbering.Next(numId.Value, ilvl ?? 0), numId, ilvl);
    }

    private static DTable ReadTable(WTable t, int index, StyleCatalog styles, NumberingEngine numbering, RunWalker walker)
    {
        var rows = new List<IReadOnlyList<Cell>>();
        foreach (var tr in t.Elements<TableRow>())
        {
            var cells = new List<Cell>();
            foreach (var tc in tr.Elements<TableCell>())
            {
                var tcp = tc.TableCellProperties;
                var span = tcp?.GridSpan?.Val?.Value ?? 1;
                var vm = tcp?.VerticalMerge;
                var cont = vm is not null && (vm.Val is null || vm.Val.Value == MergedCellValues.Continue);
                var paras = new List<string>();
                var drawings = 0;
                foreach (var p in tc.Descendants<WParagraph>())
                {
                    var (para, _, _) = ReadParagraph(p, -1, styles, numbering, walker);
                    if (para.DisplayText.Length > 0)
                    {
                        paras.Add(para.DisplayText);
                    }

                    drawings += para.Drawings.Count;
                }

                cells.Add(new Cell(paras, Math.Max(1, span), cont, drawings));
            }

            rows.Add(cells);
        }

        return new DTable(index) { Rows = rows, Grid = BuildGrid(rows) };
    }

    /// <summary>Trải gridSpan thành nhiều cột (ô phụ để trống); ô gộp dọc lấy chữ của ô phía trên.</summary>
    internal static IReadOnlyList<IReadOnlyList<string>> BuildGrid(IReadOnlyList<IReadOnlyList<Cell>> rows)
    {
        var grid = new List<IReadOnlyList<string>>();
        List<string>? prev = null;
        foreach (var row in rows)
        {
            var line = new List<string>();
            foreach (var c in row)
            {
                var col = line.Count;
                var text = c.VMergeContinue && prev is not null && col < prev.Count ? prev[col] : c.Text;
                line.Add(text);
                for (var i = 1; i < c.GridSpan; i++)
                {
                    line.Add("");
                }
            }

            grid.Add(line);
            prev = line;
        }

        return grid;
    }
}
