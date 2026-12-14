using System.Text.RegularExpressions;

namespace SrsReview.Domain;

/// <summary>Che email và số điện thoại trong trích dẫn và trong văn bản gửi AI (declaration.masking: by agent).</summary>
public static partial class Masker
{
    public static string Mask(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return s;
        }

        s = Email().Replace(s, "[EMAIL]");
        return Phone().Replace(s, "[PHONE]");
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    /// <summary>Số di động / cố định Việt Nam: 0xxxxxxxxx, +84…, cho phép dấu chấm, cách.</summary>
    [GeneratedRegex(@"(?<!\d)(?:\+?84|0)(?:[\s.-]?\d){8,10}(?!\d)")]
    private static partial Regex Phone();
}
