using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Wordprocessing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using DDrawing = SrsReview.Domain.Documents.Drawing;
using DField = SrsReview.Domain.Documents.FieldCode;

namespace SrsReview.Extraction.Ooxml;

/// <summary>
/// Trạng thái trường phức (fldChar begin / instrText / separate / end). Trường TOC trải qua nhiều đoạn nên trạng thái
/// sống suốt tài liệu, không theo từng đoạn.
/// </summary>
internal sealed class FieldState
{
    private sealed class Open
    {
        public StringBuilder Instr { get; } = new();
        public bool InResult { get; set; }
    }

    private readonly Stack<Open> _stack = new();

    public bool InTocResult => _stack.Any(f => f.InResult && f.Instr.ToString().TrimStart().StartsWith("TOC", StringComparison.OrdinalIgnoreCase));

    /// <summary>Đang ở phần lệnh của trường (giữa begin và separate): chữ ở đây không phải nội dung hiển thị.</summary>
    public bool InInstruction => _stack.Count > 0 && !_stack.Peek().InResult;

    public void Begin() => _stack.Push(new Open());

    public void Instr(string s)
    {
        if (_stack.Count > 0)
        {
            _stack.Peek().Instr.Append(s);
        }
    }

    public void Separate()
    {
        if (_stack.Count > 0)
        {
            _stack.Peek().InResult = true;
        }
    }

    public string? End() => _stack.Count > 0 ? _stack.Pop().Instr.ToString().Trim() : null;
}

/// <summary>Đọc chữ của một đoạn: nhận w:ins, bỏ w:del / w:moveFrom, bỏ chữ ẩn (vanish), ghi ảnh và trường.</summary>
internal sealed class RunWalker(FieldState fields)
{
    public sealed class Result
    {
        public StringBuilder Text { get; } = new();
        public List<DDrawing> Drawings { get; } = [];
        public List<DField> Fields { get; } = [];
        public int Chars { get; set; }
        public int BoldChars { get; set; }
        public int ItalicChars { get; set; }
        public bool TouchedToc { get; set; }
        public int Deletions { get; set; }
        public int Insertions { get; set; }
    }

    public Result Walk(DocumentFormat.OpenXml.Wordprocessing.Paragraph p, StyleInfo style)
    {
        var r = new Result();
        if (fields.InTocResult)
        {
            r.TouchedToc = true;
        }

        WalkChildren(p, r, style);
        return r;
    }

    private void WalkChildren(OpenXmlElement parent, Result r, StyleInfo style)
    {
        foreach (var child in parent.ChildElements)
        {
            switch (child)
            {
                case ParagraphProperties:
                    break;
                case Run run:
                    WalkRun(run, r, style);
                    break;
                case DeletedRun or MoveFromRun:
                    r.Deletions++;
                    break;
                case InsertedRun ins:
                    r.Insertions++;
                    WalkChildren(ins, r, style);
                    break;
                case SimpleField sf:
                    if (sf.Instruction?.Value is { } instr)
                    {
                        r.Fields.Add(new DField(instr.Trim()));
                    }

                    WalkChildren(sf, r, style);
                    break;
                default:
                    // Hyperlink, SmartTag, SdtRun, CustomXmlRun, MoveToRun, OfficeMath… : đi vào trong.
                    if (child.HasChildren)
                    {
                        WalkChildren(child, r, style);
                    }

                    break;
            }
        }
    }

    private void WalkRun(Run run, Result r, StyleInfo style)
    {
        var rpr = run.RunProperties;
        if (rpr?.Vanish is { } v && (v.Val?.Value ?? true))
        {
            return;
        }

        var bold = rpr?.Bold is { } b ? b.Val?.Value ?? true : style.Bold;
        var italic = rpr?.Italic is { } it ? it.Val?.Value ?? true : style.Italic;

        foreach (var e in run.ChildElements)
        {
            switch (e)
            {
                case FieldChar fc:
                    var t = fc.FieldCharType?.Value;
                    if (t == FieldCharValues.Begin)
                    {
                        fields.Begin();
                    }
                    else if (t == FieldCharValues.Separate)
                    {
                        fields.Separate();
                        if (fields.InTocResult)
                        {
                            r.TouchedToc = true;
                        }
                    }
                    else if (t == FieldCharValues.End && fields.End() is { Length: > 0 } code)
                    {
                        r.Fields.Add(new DField(code));
                    }

                    break;
                case FieldCode instr:
                    fields.Instr(instr.Text);
                    break;
                case Text tx when !fields.InInstruction:
                    Append(r, tx.Text, bold, italic);
                    break;
                case TabChar or PositionalTab when !fields.InInstruction:
                    r.Text.Append('\t');
                    break;
                case Break or CarriageReturn when !fields.InInstruction:
                    r.Text.Append(' ');
                    break;
                case NoBreakHyphen or SoftHyphen when !fields.InInstruction:
                    r.Text.Append('-');
                    break;
                case DocumentFormat.OpenXml.Wordprocessing.Drawing d:
                    r.Drawings.Add(ReadDrawing(d));
                    break;
                case Picture:
                    r.Drawings.Add(new DDrawing(0, 0, "vml"));
                    break;
                case EmbeddedObject:
                    r.Drawings.Add(new DDrawing(0, 0, "object"));
                    break;
            }
        }
    }

    private static void Append(Result r, string s, bool bold, bool italic)
    {
        r.Text.Append(s);
        var n = s.Count(ch => !char.IsWhiteSpace(ch));
        r.Chars += n;
        if (bold)
        {
            r.BoldChars += n;
        }

        if (italic)
        {
            r.ItalicChars += n;
        }
    }

    /// <summary>wp:extent (EMU) → pixel 96 dpi: 1 px = 9525 EMU.</summary>
    internal static DDrawing ReadDrawing(DocumentFormat.OpenXml.Wordprocessing.Drawing d)
    {
        var extent = d.Descendants<DW.Extent>().FirstOrDefault();
        var name = d.Descendants<DW.DocProperties>().FirstOrDefault()?.Name?.Value;
        long cx = extent?.Cx?.Value ?? 0, cy = extent?.Cy?.Value ?? 0;
        return new DDrawing(cx / 9525, cy / 9525, name);
    }
}
