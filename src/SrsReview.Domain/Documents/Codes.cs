using System.Text.RegularExpressions;

namespace SrsReview.Domain.Documents;

/// <summary>Mã yêu cầu (UR01, UR.QTDV.01, SMARTCA.APP.01, URD5.1.1, YC_21, SR-ORG-01, MT01…).</summary>
public static partial class Codes
{
    private static readonly HashSet<string> Roman = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    /// <summary>Chuẩn hoá ô mã: bỏ khoảng trắng và " / " (mã bị tách dòng trong ô), chữ hoa.</summary>
    public static string Normalize(string cell)
    {
        var s = cell.Replace(" / ", "").Replace("\n", "");
        s = Spaces().Replace(s, "");
        return s.Trim().TrimEnd(':', ',', ';', '.').ToUpperInvariant();
    }

    /// <summary>Ô có phải một mã yêu cầu không (sau chuẩn hoá).</summary>
    public static bool IsCode(string normalized) =>
        normalized.Length is >= 3 and <= 40 && CodeRe().IsMatch(normalized) && !IsSectionNumber(normalized);

    /// <summary>Mã có dấu hiệu gõ sai: "..", "._", kết thúc bằng dấu.</summary>
    public static bool IsMalformed(string normalized) =>
        normalized.Contains("..") || normalized.Contains("._") || normalized.Contains("_.") || normalized.Contains("--");

    /// <summary>Mọi chuỗi trông như mã trong một đoạn văn bản.</summary>
    public static IEnumerable<string> Find(string text)
    {
        foreach (Match m in TokenRe().Matches(text))
        {
            var v = m.Value.TrimEnd('.', '_', '-').ToUpperInvariant();
            if (IsCode(v))
            {
                yield return v;
            }
        }
    }

    /// <summary>Tiền tố và số cuối của mã (UR.QTDV.03 → ("UR.QTDV.", 3)), dùng để dò nhảy số.</summary>
    public static (string Prefix, int? Number) Split(string code)
    {
        var m = TailRe().Match(code);
        return m.Success ? (code[..m.Index], int.Parse(m.Value)) : (code, null);
    }

    private static bool IsSectionNumber(string s)
    {
        var head = s.Split('.', '-', '_')[0];
        return Roman.Contains(head) || char.IsDigit(s[0]);
    }

    [GeneratedRegex(@"^[A-Z][A-Z0-9]*(?:[._\-]{1,2}[A-Z0-9]+)*\d$")]
    private static partial Regex CodeRe();

    [GeneratedRegex(@"(?<![\p{L}\p{N}._-])[A-Z]{2}[A-Z0-9]*(?:[._\-]{1,2}[A-Z0-9]+)*(?![\p{L}\p{N}])")]
    private static partial Regex TokenRe();

    [GeneratedRegex(@"\d+$")]
    private static partial Regex TailRe();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>Độ giống tên: Dice trên tập từ đã bỏ dấu và bỏ hư từ; một tên chứa trọn tên kia được cộng điểm.</summary>
public static class Similarity
{
    private static readonly HashSet<string> Stop =
    [
        "va", "cua", "cac", "nhung", "cho", "theo", "the", "voi", "trong", "tren", "duoc", "la", "mot", "khi", "de", "tu",
        "chuc", "nang", "yeu", "cau", "he", "thong", "quan", "ly", "nguoi", "dung",
    ];

    public static IReadOnlySet<string> Bag(string s) => TextNorm.Words(s).Where(w => !Stop.Contains(w)).ToHashSet();

    public static double Name(string a, string b)
    {
        var x = Bag(a);
        var y = Bag(b);
        if (x.Count == 0 || y.Count == 0)
        {
            return TextNorm.Fold(a) == TextNorm.Fold(b) && a.Length > 0 ? 1 : 0;
        }

        var common = x.Intersect(y).Count();
        var dice = 2.0 * common / (x.Count + y.Count);
        var small = Math.Min(x.Count, y.Count);
        return common == small && small >= 2 ? Math.Max(dice, 0.9) : dice;
    }

    /// <summary>Độ giống văn bản dài (E01 chép lại URD): Dice trên tập từ đầy đủ.</summary>
    public static double Text(string a, string b)
    {
        var x = TextNorm.Words(a).ToHashSet();
        var y = TextNorm.Words(b).ToHashSet();
        return x.Count == 0 || y.Count == 0 ? 0 : 2.0 * x.Intersect(y).Count() / (x.Count + y.Count);
    }
}
