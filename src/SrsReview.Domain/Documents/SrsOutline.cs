namespace SrsReview.Domain.Documents;

/// <summary>Một đơn vị chức năng của SRS: mục có các mục con Mô tả tóm tắt / Yêu cầu giao diện / Các tình huống sử dụng.</summary>
public sealed record FunctionUnit(Section Section, IReadOnlyList<Section> Children)
{
    public Section? Child(params string[] titles) =>
        Children.FirstOrDefault(c => titles.Any(t => TextNorm.Fold(c.Title).StartsWith(TextNorm.Fold(t), StringComparison.Ordinal)));
}

/// <summary>Nhận diện các phần chuẩn của SRS theo biểu mẫu.</summary>
public static class SrsOutline
{
    public static readonly string[] Markers = ["Mô tả tóm tắt", "Yêu cầu giao diện", "Các tình huống sử dụng", "Tình huống sử dụng"];

    public static readonly string[] NonFunctionalWords =
    [
        "phi chuc nang", "bao mat", "ban mat", "sao luu", "kha dung", "on dinh", "hieu nang", "ho tro", "rang buoc thiet ke",
        "giao tiep", "tai lieu nguoi dung", "mua ngoai", "phap ly", "tieu chuan ap dung",
    ];

    /// <summary>Chương đặc tả chức năng (II.2 trong biểu mẫu).</summary>
    public static Section? FunctionalChapter(DocModel doc) =>
        doc.FindSection("ĐẶC TẢ YÊU CẦU CHỨC NĂNG", "YÊU CẦU CHỨC NĂNG");

    public static Section? NonFunctionalChapter(DocModel doc) => doc.FindSection("YÊU CẦU PHI CHỨC NĂNG");

    public static IReadOnlyList<Section> ChildrenOf(DocModel doc, Section s) =>
        doc.Sections.Where(c => c.HeadingBlock > s.HeadingBlock && c.HeadingBlock < s.EndBlock && c.Level == NextLevel(doc, s)).ToList();

    private static int NextLevel(DocModel doc, Section s) =>
        doc.Sections.Where(c => c.HeadingBlock > s.HeadingBlock && c.HeadingBlock < s.EndBlock).Select(c => c.Level).DefaultIfEmpty(s.Level + 1).Min();

    /// <summary>
    /// Đơn vị chức năng: mục có mục con mang tên chuẩn. Không có mục nào như vậy thì lấy các mục lá trong chương chức năng.
    /// </summary>
    public static IReadOnlyList<FunctionUnit> Functions(DocModel doc)
    {
        var units = new List<FunctionUnit>();
        foreach (var s in doc.Sections)
        {
            var children = ChildrenOf(doc, s);
            if (children.Any(c => Markers.Any(m => TextNorm.Fold(c.Title).StartsWith(TextNorm.Fold(m), StringComparison.Ordinal))))
            {
                units.Add(new FunctionUnit(s, children));
            }
        }

        if (units.Count > 0)
        {
            return units;
        }

        var chapter = FunctionalChapter(doc);
        if (chapter is null)
        {
            return [];
        }

        return doc.Sections
            .Where(s => s.HeadingBlock > chapter.HeadingBlock && s.HeadingBlock < chapter.EndBlock)
            .Where(s => !doc.Sections.Any(c => c.HeadingBlock > s.HeadingBlock && c.HeadingBlock < s.EndBlock))
            .Select(s => new FunctionUnit(s, []))
            .ToList();
    }

    /// <summary>Toàn bộ văn bản của một mục kể cả mục con.</summary>
    public static string Text(DocModel doc, Section s) =>
        string.Join("\n", doc.Blocks.Skip(s.HeadingBlock).Take(s.EndBlock - s.HeadingBlock).Select(b => b switch
        {
            Paragraph p => p.DisplayText,
            Table t => string.Join("\n", t.Grid.Select(r => string.Join(" | ", r))),
            _ => "",
        }));

    public static IEnumerable<Block> AllBlocks(DocModel doc, Section s) =>
        doc.Blocks.Skip(s.HeadingBlock + 1).Take(Math.Max(0, s.EndBlock - s.HeadingBlock - 1));

    public static int Drawings(DocModel doc, Section s) => AllBlocks(doc, s).Sum(b => b switch
    {
        Paragraph p => p.Drawings.Count,
        Table t => t.Drawings,
        _ => 0,
    });

    public static bool IsNonFunctional(DocModel doc, int blockIndex)
    {
        var chapter = NonFunctionalChapter(doc);
        if (chapter is not null && blockIndex > chapter.HeadingBlock && blockIndex < chapter.EndBlock)
        {
            return true;
        }

        return doc.Sections.Where(s => s.HeadingBlock <= blockIndex && blockIndex < s.EndBlock)
            .Any(s => NonFunctionalWords.Any(w => TextNorm.Fold(s.Title).Contains(w)));
    }
}
