using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.CrossCheck;

/// <summary>Lấy danh sách yêu cầu có mã từ bảng của tài liệu (URD hoặc phần phi chức năng của SRS).</summary>
public static class RequirementExtractor
{
    private static readonly string[] CodeHeaders = ["Mã yêu cầu", "Mã YC", "Mã mục tiêu", "Mã UC", "SR ID", "Mã"];
    private static readonly string[] NameHeaders = ["Tên yêu cầu", "Tên chức năng", "Yêu cầu", "Mục tiêu", "Tên", "Nội dung", "Mô tả"];

    public static IReadOnlyList<RequirementRef> FromTables(DocModel doc)
    {
        var list = new List<RequirementRef>();
        var seen = new HashSet<string>();
        foreach (var t in doc.Tables)
        {
            var header = t.Header.Select(TextNorm.Fold).ToList();
            if (header.Any(h => h.Contains("ma buoc")))
            {
                continue; // bảng bước thực hiện (FE01, BE01.01) không phải yêu cầu
            }

            var codeCol = Recognizers.Column(t, CodeHeaders);
            if (codeCol < 0)
            {
                continue;
            }

            var nameCol = NameColumn(t, codeCol);
            var goal = header[codeCol].Contains("muc tieu");
            foreach (var row in t.Grid.Skip(1))
            {
                if (codeCol >= row.Count)
                {
                    continue;
                }

                var code = Codes.Normalize(row[codeCol]);
                if (!Codes.IsCode(code) || !seen.Add(code))
                {
                    continue;
                }

                var name = nameCol >= 0 && nameCol < row.Count ? TextNorm.Clean(row[nameCol]) : "";
                var kind = goal || code.StartsWith("MT", StringComparison.Ordinal) ? RequirementKind.Goal
                    : SrsOutline.IsNonFunctional(doc, t.Index) ? RequirementKind.NonFunctional
                    : RequirementKind.Functional;
                list.Add(new RequirementRef(code, name, doc.Locate(t.Index), kind, t.Index,
                    string.Join(" | ", row.Where((_, i) => i != codeCol))));
            }
        }

        return list;
    }

    private static int NameColumn(Table t, int codeCol)
    {
        var header = t.Header.Select(TextNorm.Fold).ToList();
        foreach (var n in NameHeaders.Select(TextNorm.Fold))
        {
            var i = header.FindIndex(h => h.StartsWith(n, StringComparison.Ordinal) && !h.StartsWith("ma", StringComparison.Ordinal));
            if (i >= 0 && i != codeCol)
            {
                return i;
            }
        }

        return codeCol + 1 < header.Count ? codeCol + 1 : -1;
    }

    /// <summary>Chức năng của SRS: mỗi đơn vị chức năng là một yêu cầu; mã lấy từ tiêu đề nếu có.</summary>
    public static IReadOnlyList<RequirementRef> SrsFunctions(DocModel doc) => SrsOutline.Functions(doc)
        .Select(u =>
        {
            var code = Codes.Find(u.Section.Title).FirstOrDefault() ?? "";
            return new RequirementRef(code, u.Section.Title, $"Mục {u.Section.Label}", RequirementKind.Functional, u.Section.HeadingBlock,
                SrsOutline.Text(doc, u.Section));
        })
        .ToList();
}
