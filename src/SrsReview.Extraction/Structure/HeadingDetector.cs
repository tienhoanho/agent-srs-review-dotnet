using System.Text.RegularExpressions;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Extraction.Structure;

/// <summary>
/// Nhận diện tiêu đề nhiều tín hiệu. Tiêu đề thật đến từ style / outline level. Tiêu đề "giả" là đoạn gõ sai style
/// (Normal, List Paragraph…) nhưng có số dạng mục ("2.1", "III.2.1.") và chữ đậm hoặc số nhiều cấp: vẫn được đưa vào
/// cây mục, đánh dấu <see cref="HeadingSource.Pseudo"/> để A10 báo "sai style tiêu đề" thay vì làm hỏng việc quét.
/// </summary>
internal static partial class HeadingDetector
{
    public static IReadOnlyList<Block> Apply(IReadOnlyList<Block> blocks)
    {
        var output = new List<Block>(blocks.Count);
        var lastReal = 0;
        foreach (var b in blocks)
        {
            if (b is Paragraph { IsHeading: true } real)
            {
                lastReal = real.HeadingLevel!.Value;
            }

            if (b is Paragraph { IsHeading: false, InToc: false } p && TryPseudo(p) is { } level)
            {
                // Số mục kiểu La Mã (III.7) theo đúng cây mục của tài liệu: giữ cấp theo số phần.
                // Số kiểu "1." / "2.1" trong một mục thật: lồng dưới mục đó để không cắt cụt các chương thật.
                var number = p.NumberText.Length > 0 ? p.NumberText : p.Text;
                var roman = RomanLead().IsMatch(number.TrimStart());
                var nested = roman || lastReal == 0 ? level : Math.Max(level, lastReal + 1);
                output.Add(p with { HeadingLevel = Math.Min(nested, 9), HeadingSource = HeadingSource.Pseudo });
            }
            else
            {
                output.Add(b);
            }
        }

        return output;
    }

    internal static int? TryPseudo(Paragraph p)
    {
        var text = p.Text;
        if (text.Length is < 2 or > 160 || text.EndsWith(':') || text.EndsWith(';') || TextNorm.WordCount(text) > 25)
        {
            return null;
        }

        string number;
        if (p.NumberText.Length > 0)
        {
            number = p.NumberText;
        }
        else if (ManualNumber().Match(text) is { Success: true } m)
        {
            number = m.Groups["n"].Value;
        }
        else
        {
            return null;
        }

        if (!SectionNumber().IsMatch(number))
        {
            return null;
        }

        var parts = Parts(number);
        if (parts == 0)
        {
            return null;
        }

        // Một cấp ("1.", "II.") chỉ nhận khi cả đoạn in đậm; hai cấp trở lên ("2.1") nhận khi đậm hoặc đoạn ngắn.
        var ok = p.AllBold || (parts >= 2 && TextNorm.WordCount(text) <= 15 && !text.EndsWith('.'));
        return ok ? Math.Min(parts, 9) : null;
    }

    [GeneratedRegex(@"^[IVX]+\.")]
    private static partial Regex RomanLead();

    internal static int Parts(string number) =>
        number.Trim().TrimEnd('.', ')').Split('.', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>"1", "1.2", "1.2.3.", "III.", "III.2.1".</summary>
    [GeneratedRegex(@"^(?:[IVXLC]+|\d{1,3})(?:\.\d{1,3})*\.?$")]
    private static partial Regex SectionNumber();

    [GeneratedRegex(@"^(?<n>(?:[IVXLC]+|\d{1,3})(?:\.\d{1,3})*\.?)\s+\S")]
    private static partial Regex ManualNumber();
}

/// <summary>Dựng cây mục từ các đoạn tiêu đề.</summary>
internal static partial class SectionBuilder
{
    public static IReadOnlyList<Section> Build(IReadOnlyList<Block> blocks)
    {
        var heads = blocks.OfType<Paragraph>().Where(p => p.IsHeading).ToList();
        var sections = new List<Section>(heads.Count);
        for (var i = 0; i < heads.Count; i++)
        {
            var h = heads[i];
            var level = h.HeadingLevel!.Value;
            var end = blocks.Count;
            for (var j = i + 1; j < heads.Count; j++)
            {
                if (heads[j].HeadingLevel <= level)
                {
                    end = heads[j].Index;
                    break;
                }
            }

            var (number, title) = Split(h);
            sections.Add(new Section(number, title, level, h.Index, end, h.HeadingSource));
        }

        return sections;
    }

    internal static (string Number, string Title) Split(Paragraph h)
    {
        if (h.NumberText.Length > 0)
        {
            return (h.NumberText, h.Text);
        }

        var m = Manual().Match(h.Text);
        return m.Success ? (m.Groups["n"].Value, m.Groups["t"].Value.Trim()) : ("", h.Text);
    }

    [GeneratedRegex(@"^(?<n>(?:[IVXLC]+|\d{1,3})(?:\.\d{1,3})*\.?)\s+(?<t>.+)$")]
    private static partial Regex Manual();
}
