using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SrsReview.Domain;

/// <summary>Chuẩn hoá tiếng Việt trước mọi phép so khớp.</summary>
public static partial class TextNorm
{
    /// <summary>NFC + gộp khoảng trắng.</summary>
    public static string Clean(string? s) =>
        s is null ? "" : Spaces().Replace(s.Normalize(NormalizationForm.FormC).Replace(' ', ' '), " ").Trim();

    /// <summary>Bỏ dấu, đ → d, chữ thường, gộp khoảng trắng: dùng để so tên.</summary>
    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return "";
        }

        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(ch switch { 'đ' => 'd', 'Đ' => 'd', _ => char.ToLowerInvariant(ch) });
        }

        return Spaces().Replace(sb.ToString(), " ").Trim();
    }

    /// <summary>Tách từ (đã Fold) bỏ dấu câu.</summary>
    public static IReadOnlyList<string> Words(string? s) =>
        WordRe().Matches(Fold(s)).Select(m => m.Value).ToList();

    public static int WordCount(string? s) => WordRe().Matches(s ?? "").Count;

    /// <summary>Trích dẫn có xuất hiện trong văn bản không (so sau khi Fold, bỏ khoảng trắng thừa).</summary>
    public static bool Contains(string haystackFolded, string quote)
    {
        var q = Fold(quote);
        return q.Length > 0 && haystackFolded.Contains(q, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRe();
}
