using System.Globalization;
using System.Text.RegularExpressions;

namespace SrsReview.Domain.Documents;

/// <summary>Một giá trị đọc được từ tài liệu kèm vị trí (chỉ số khối) để trích dẫn.</summary>
public sealed record Located(string Value, int Block, string Location);

/// <summary>Bảng bìa: Mã số, Phiên bản, Ngày hiệu lực + dòng tên hệ thống / tên tài liệu phía trên.</summary>
public sealed record CoverInfo(Located? ProductName, Located? DocumentTitle, Located? Code, Located? Version, Located? EffectiveDate, Table? Table);

/// <summary>Một hàng bảng ký: vai trò, họ tên (có thể nhiều người), chức danh, ngày.</summary>
public sealed record Signer(string Role, IReadOnlyList<string> Names, string Title, string Date, int Row);

public sealed record SignTable(Table Table, IReadOnlyList<Signer> Rows);

public sealed record HistoryRow(int Row, IReadOnlyDictionary<string, string> Cells)
{
    public string Get(string column) => Cells.TryGetValue(column, out var v) ? v : "";
}

public sealed record HistoryTable(Table Table, IReadOnlyList<string> Columns, IReadOnlyList<HistoryRow> Rows, int EmptyRows);

/// <summary>Nhận diện các phần cố định của biểu mẫu VNPT (bìa, bảng ký, lịch sử thay đổi, bảng theo tiêu đề cột).</summary>
public static partial class Recognizers
{
    public static readonly string[] Roles = ["Soạn thảo", "Xem xét", "Thẩm định", "Phê chuẩn"];

    public static CoverInfo Cover(DocModel doc)
    {
        var front = doc.FrontMatter.ToList();
        var table = front.OfType<Table>().FirstOrDefault(t => t.Grid.Any(r => r.Count > 0 && Is(r[0], "Mã số")));
        Located? Field(string label)
        {
            if (table is null)
            {
                return null;
            }

            var row = table.Grid.FirstOrDefault(r => r.Count > 0 && Is(r[0], label));
            var value = row?.Skip(1).FirstOrDefault(c => c.Trim().Length > 0)?.Trim() ?? "";
            return new Located(value, table.Index, $"Trang bìa, dòng {label}");
        }

        Located? title = null, product = null;
        var titlePara = front.OfType<Paragraph>().FirstOrDefault(p => DocTitles.Any(t => TextNorm.Fold(p.Text).Contains(TextNorm.Fold(t))));
        if (titlePara is not null)
        {
            title = new Located(titlePara.Text, titlePara.Index, "Trang bìa, tên tài liệu");
            var prod = front.OfType<Paragraph>().LastOrDefault(p => p.Index < titlePara.Index && p.Text.Length > 0 && !p.InToc);
            if (prod is not null)
            {
                product = new Located(prod.Text, prod.Index, "Trang bìa, tên hệ thống");
            }
        }

        return new CoverInfo(product, title, Field("Mã số"), Field("Phiên bản"), Field("Ngày hiệu lực"), table);
    }

    private static readonly string[] DocTitles =
        ["ĐẶC TẢ YÊU CẦU PHẦN MỀM", "PHÂN TÍCH YÊU CẦU NGƯỜI SỬ DỤNG", "YÊU CẦU NGƯỜI SỬ DỤNG", "ĐẶC TẢ CHI TIẾT", "MÔ TẢ SẢN PHẨM", "SẢN PHẨM"];

    public static SignTable? Signers(DocModel doc)
    {
        var t = doc.FrontMatter.OfType<Table>().FirstOrDefault(t => t.Grid.Count(r => r.Count > 0 && Roles.Any(role => Is(r[0], role))) >= 2);
        if (t is null)
        {
            return null;
        }

        var header = t.Header.Select(TextNorm.Fold).ToList();
        int Col(string name, int fallback)
        {
            var i = header.FindIndex(h => h.Contains(TextNorm.Fold(name)));
            return i >= 0 ? i : fallback;
        }

        int name = Col("Họ và tên", 1), title = Col("Chức danh", 2), date = Col("Ngày", 3);
        var rows = new List<Signer>();
        for (var i = 0; i < t.Grid.Count; i++)
        {
            var r = t.Grid[i];
            if (r.Count == 0 || Roles.FirstOrDefault(role => Is(r[0], role)) is not { } role)
            {
                continue;
            }

            string At(int c) => c < r.Count ? r[c].Trim() : "";
            var names = At(name).Split([" / ", ",", ";", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(n => n.Length > 0).ToList();
            rows.Add(new Signer(role, names, At(title), At(date), i));
        }

        return new SignTable(t, rows);
    }

    public static HistoryTable? History(DocModel doc)
    {
        var t = FindTable(doc, ["Phiên bản"], ["Nội dung thay đổi", "Nội dung"]);
        if (t is null)
        {
            return null;
        }

        var cols = t.Header.Select(h => h.Trim()).ToList();
        var rows = new List<HistoryRow>();
        var empty = 0;
        for (var i = 1; i < t.Grid.Count; i++)
        {
            var r = t.Grid[i];
            if (r.Skip(1).All(c => c.Trim().Length == 0))
            {
                empty++;
                continue;
            }

            var cells = new Dictionary<string, string>();
            for (var c = 0; c < cols.Count && c < r.Count; c++)
            {
                cells.TryAdd(cols[c], r[c].Trim());
            }

            rows.Add(new HistoryRow(i, cells));
        }

        return new HistoryTable(t, cols, rows, empty);
    }

    /// <summary>Bảng đầu tiên có tiêu đề cột chứa mọi nhóm từ khoá (mỗi nhóm: một trong các từ).</summary>
    public static Table? FindTable(DocModel doc, params string[][] keywordGroups) => FindTables(doc, keywordGroups).FirstOrDefault();

    public static IEnumerable<Table> FindTables(DocModel doc, params string[][] keywordGroups) =>
        doc.Tables.Where(t => HeaderHas(t, keywordGroups));

    public static bool HeaderHas(Table t, params string[][] keywordGroups)
    {
        var header = t.Header.Select(TextNorm.Fold).ToList();
        return header.Count > 0 && keywordGroups.All(g => g.Any(k => header.Any(h => h.Contains(TextNorm.Fold(k)))));
    }

    public static int Column(Table t, params string[] names)
    {
        var header = t.Header.Select(TextNorm.Fold).ToList();
        foreach (var n in names)
        {
            var i = header.FindIndex(h => h == TextNorm.Fold(n));
            if (i >= 0)
            {
                return i;
            }
        }

        foreach (var n in names)
        {
            var i = header.FindIndex(h => h.Contains(TextNorm.Fold(n)));
            if (i >= 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>So nhãn đầu dòng (bỏ dấu, bỏ ":").</summary>
    public static bool Is(string cell, string label) =>
        TextNorm.Fold(cell).TrimEnd(':', ' ').Equals(TextNorm.Fold(label), StringComparison.Ordinal);

    public static DateOnly? ParseDate(string s)
    {
        var m = DateRe().Match(s);
        if (!m.Success)
        {
            return null;
        }

        var text = $"{int.Parse(m.Groups[1].Value):00}/{int.Parse(m.Groups[2].Value):00}/{m.Groups[3].Value}";
        return DateOnly.TryParseExact(text, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    /// <summary>"v2.8", "V 2.8", "v.1.11.0", "1.11.0" → "2.8", "1.11.0". Rỗng nếu không có số phiên bản.</summary>
    public static string NormalizeVersion(string s)
    {
        var m = VersionRe().Match(s);
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>So hai phiên bản theo số; "2.8" = "2.8.0".</summary>
    public static bool SameVersion(string a, string b)
    {
        int[] P(string v) => v.Split('.').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
        var x = P(a);
        var y = P(b);
        var len = Math.Max(x.Length, y.Length);
        for (var i = 0; i < len; i++)
        {
            if ((i < x.Length ? x[i] : 0) != (i < y.Length ? y[i] : 0))
            {
                return false;
            }
        }

        return a.Length > 0 && b.Length > 0;
    }

    public static int CompareVersion(string a, string b)
    {
        int[] P(string v) => v.Split('.').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
        var x = P(a);
        var y = P(b);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }

    [GeneratedRegex(@"(\d{1,2})\s*[/.-]\s*(\d{1,2})\s*[/.-]\s*(\d{4})")]
    private static partial Regex DateRe();

    [GeneratedRegex(@"(?:^|[^\d])[vV]?\.?\s*(\d+(?:\.\d+)+)")]
    private static partial Regex VersionRe();
}
