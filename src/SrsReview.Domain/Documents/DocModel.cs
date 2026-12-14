namespace SrsReview.Domain.Documents;

/// <summary>Một khối ở thân tài liệu (cấp body): đoạn văn hoặc bảng, theo đúng thứ tự trong document.xml.</summary>
public abstract record Block(int Index);

/// <summary>Ảnh nhúng (w:drawing) với kích thước hiển thị quy ra pixel 96 dpi.</summary>
public sealed record Drawing(long WidthPx, long HeightPx, string? Name);

/// <summary>Trường Word (fldSimple hoặc fldChar … instrText … fldChar).</summary>
public sealed record FieldCode(string Instruction)
{
    public string Kind => Instruction.TrimStart().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant() ?? "";

    /// <summary>Tên dãy của SEQ (vd "Hình", "Bảng", "Figure").</summary>
    public string? SeqName => Kind == "SEQ"
        ? Instruction.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1)
        : null;
}

public enum HeadingSource
{
    None,
    /// <summary>Style có outline level (Heading 1…9 hoặc style tự đặt có outlineLvl).</summary>
    Style,
    /// <summary>Đoạn văn tự đặt outlineLvl.</summary>
    Outline,
    /// <summary>Đoạn văn trông như tiêu đề nhưng gõ sai style (Normal, ListParagraph…).</summary>
    Pseudo,
}

public sealed record Paragraph : Block
{
    public Paragraph(int index) : base(index) { }

    public required string Text { get; init; }
    public string StyleId { get; init; } = "";
    public string StyleName { get; init; } = "";
    /// <summary>Chuỗi số tự động đã dựng (vd "III.2.1.", "UR05", "a)"); rỗng nếu không đánh số.</summary>
    public string NumberText { get; init; } = "";
    public int? NumId { get; init; }
    public int? Ilvl { get; init; }
    public int? HeadingLevel { get; init; }
    public HeadingSource HeadingSource { get; init; }
    public bool InToc { get; init; }
    public bool AllBold { get; init; }
    /// <summary>Tỷ lệ ký tự in nghiêng (0..1), dùng cho A12.</summary>
    public double ItalicRatio { get; init; }
    public IReadOnlyList<Drawing> Drawings { get; init; } = [];
    public IReadOnlyList<FieldCode> Fields { get; init; } = [];

    /// <summary>Văn bản hiển thị kèm số tự động, như người đọc thấy.</summary>
    public string DisplayText => NumberText.Length == 0 ? Text : $"{NumberText} {Text}".Trim();

    public bool IsHeading => HeadingLevel is not null;
}

public sealed record Cell(IReadOnlyList<string> Paragraphs, int GridSpan, bool VMergeContinue, int Drawings)
{
    /// <summary>Các đoạn trong ô nối bằng " / " để hai tên ở hai đoạn không dính vào nhau.</summary>
    public string Text => string.Join(" / ", Paragraphs.Where(p => p.Length > 0));
}

public sealed record Table : Block
{
    public Table(int index) : base(index) { }

    public required IReadOnlyList<IReadOnlyList<Cell>> Rows { get; init; }

    /// <summary>Lưới đã trải gridSpan: mỗi hàng đúng số cột, ô gộp dọc lấy giá trị ô phía trên.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Grid { get; init; } = [];

    public int Drawings => Rows.Sum(r => r.Sum(c => c.Drawings));

    public IReadOnlyList<string> Header => Grid.Count > 0 ? Grid[0] : [];
}

/// <summary>Một mục trong cây tiêu đề: từ đoạn tiêu đề tới trước tiêu đề cùng cấp hoặc cao hơn kế tiếp.</summary>
public sealed record Section(
    string Number,
    string Title,
    int Level,
    int HeadingBlock,
    int EndBlock,
    HeadingSource Source)
{
    public string Label => Number.Length == 0 ? Title : $"{Number.TrimEnd('.')} {Title}";
}

/// <summary>Mô hình tài liệu sau bước 2 (tách OOXML). Bất biến.</summary>
public sealed class DocModel
{
    public required string FileName { get; init; }
    public required IReadOnlyList<Block> Blocks { get; init; }
    public required IReadOnlyList<Section> Sections { get; init; }
    public IReadOnlyDictionary<string, string> CoreProperties { get; init; } = new Dictionary<string, string>();
    /// <summary>Số lần chạy chữ bị xoá (w:del) đã bỏ qua và chèn (w:ins) đã nhận.</summary>
    public int TrackedDeletions { get; init; }
    public int TrackedInsertions { get; init; }

    private string? _fullText;

    public IEnumerable<Paragraph> Paragraphs => Blocks.OfType<Paragraph>();
    public IEnumerable<Table> Tables => Blocks.OfType<Table>();

    /// <summary>Toàn văn (đoạn + ô bảng), dùng để kiểm trích dẫn của AI có thật không.</summary>
    public string FullText => _fullText ??= string.Join("\n", Blocks.Select(b => b switch
    {
        Paragraph p => p.DisplayText,
        Table t => string.Join("\n", t.Grid.Select(r => string.Join(" | ", r))),
        _ => "",
    }));

    public int DrawingCount => Paragraphs.Sum(p => p.Drawings.Count) + Tables.Sum(t => t.Drawings);

    /// <summary>Mục chứa khối có chỉ số cho trước (mục sâu nhất).</summary>
    public Section? SectionOf(int blockIndex) =>
        Sections.Where(s => s.HeadingBlock <= blockIndex && blockIndex < s.EndBlock)
            .OrderByDescending(s => s.Level).FirstOrDefault();

    public string Locate(int blockIndex)
    {
        var s = SectionOf(blockIndex);
        var where = Blocks[blockIndex] is Table ? "bảng" : "đoạn";
        return s is null ? $"Phần đầu tài liệu, {where} #{blockIndex}" : $"Mục {s.Label}, {where} #{blockIndex}";
    }

    /// <summary>Các khối trực tiếp thuộc mục (không gồm dòng tiêu đề).</summary>
    public IEnumerable<Block> BlocksOf(Section s) =>
        Blocks.Skip(s.HeadingBlock + 1).Take(Math.Max(0, s.EndBlock - s.HeadingBlock - 1));

    public string TextOf(Section s) => string.Join("\n", BlocksOf(s).Select(b => b switch
    {
        Paragraph p => p.DisplayText,
        Table t => string.Join("\n", t.Grid.Select(r => string.Join(" | ", r))),
        _ => "",
    }));

    /// <summary>Tìm mục đầu tiên có tiêu đề khớp một trong các mẫu (so đã bỏ dấu).</summary>
    public Section? FindSection(params string[] titlePatterns) =>
        Sections.FirstOrDefault(s => titlePatterns.Any(p => TextNorm.Fold(s.Title).Contains(TextNorm.Fold(p))));

    public IEnumerable<Section> FindSections(params string[] titlePatterns) =>
        Sections.Where(s => titlePatterns.Any(p => TextNorm.Fold(s.Title).Contains(TextNorm.Fold(p))));

    /// <summary>Phần trước tiêu đề thật đầu tiên (bìa, bảng ký, lịch sử, mục lục).</summary>
    public IEnumerable<Block> FrontMatter
    {
        get
        {
            var first = Sections.FirstOrDefault(s => s.Source != HeadingSource.Pseudo)?.HeadingBlock ?? Blocks.Count;
            return Blocks.Take(first);
        }
    }
}
