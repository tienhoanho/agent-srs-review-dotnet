using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml.Wordprocessing;

namespace SrsReview.Extraction.Ooxml;

/// <summary>
/// Dựng lại chuỗi số tự động như Word hiển thị (Open XML SDK không làm việc này):
/// num → abstractNum, startOverride, lvlText (%1.%2), numFmt (decimal, decimalZero, La Mã, chữ cái), isLgl.
/// Bộ đếm giữ theo abstractNum để các num cùng abstractNum đánh số nối tiếp, trừ khi num có startOverride.
/// Gọi <see cref="Next"/> đúng thứ tự tài liệu (kể cả đoạn trong ô bảng).
/// </summary>
internal sealed class NumberingEngine
{
    private sealed record Level(int Start, string Format, string Text, bool IsLegal, string? PStyle);

    private sealed record NumDef(int AbstractId, IReadOnlyDictionary<int, int> StartOverrides, IReadOnlyDictionary<int, Level> LevelOverrides);

    private readonly Dictionary<int, Dictionary<int, Level>> _abstracts = [];
    private readonly Dictionary<int, NumDef> _nums = [];
    private readonly Dictionary<int, int[]> _counters = [];
    private readonly HashSet<int> _numsSeen = [];

    public NumberingEngine(Numbering? numbering)
    {
        if (numbering is null)
        {
            return;
        }

        foreach (var an in numbering.Elements<AbstractNum>())
        {
            if (an.AbstractNumberId?.Value is not { } aid)
            {
                continue;
            }

            _abstracts[aid] = an.Elements<DocumentFormat.OpenXml.Wordprocessing.Level>()
                .Where(l => l.LevelIndex?.Value is not null)
                .ToDictionary(l => l.LevelIndex!.Value, ToLevel);
        }

        foreach (var n in numbering.Elements<NumberingInstance>())
        {
            if (n.NumberID?.Value is not { } nid || n.AbstractNumId?.Val?.Value is not { } aid)
            {
                continue;
            }

            var starts = new Dictionary<int, int>();
            var levels = new Dictionary<int, Level>();
            foreach (var o in n.Elements<LevelOverride>())
            {
                if (o.LevelIndex?.Value is not { } li)
                {
                    continue;
                }

                if (o.StartOverrideNumberingValue?.Val?.Value is { } sv)
                {
                    starts[li] = sv;
                }

                if (o.Level is { } lvl)
                {
                    levels[li] = ToLevel(lvl);
                }
            }

            _nums[nid] = new NumDef(aid, starts, levels);
        }
    }

    private static Level ToLevel(DocumentFormat.OpenXml.Wordprocessing.Level l) => new(
        l.StartNumberingValue?.Val?.Value ?? 1,
        l.NumberingFormat?.Val?.InnerText ?? "decimal",
        l.LevelText?.Val?.Value ?? "",
        l.IsLegalNumberingStyle is { } lg && (lg.Val?.Value ?? true),
        l.ParagraphStyleIdInLevel?.Val?.Value);

    /// <summary>Có numId hợp lệ và mức đó không phải bullet / none.</summary>
    public bool IsNumbered(int numId, int ilvl) =>
        LevelOf(numId, ilvl) is { } l && l.Format is not ("bullet" or "none");

    private Level? LevelOf(int numId, int ilvl)
    {
        if (!_nums.TryGetValue(numId, out var def))
        {
            return null;
        }

        if (def.LevelOverrides.TryGetValue(ilvl, out var o))
        {
            return o;
        }

        return _abstracts.TryGetValue(def.AbstractId, out var lv) && lv.TryGetValue(ilvl, out var l) ? l : null;
    }

    /// <summary>Tăng bộ đếm cho (numId, ilvl) và trả chuỗi số hiển thị; "" nếu không đánh số (numId 0, bullet).</summary>
    public string Next(int numId, int ilvl)
    {
        if (numId == 0 || !_nums.TryGetValue(numId, out var def) || !_abstracts.ContainsKey(def.AbstractId))
        {
            return "";
        }

        ilvl = Math.Clamp(ilvl, 0, 8);
        if (!_counters.TryGetValue(def.AbstractId, out var c))
        {
            c = new int[9];
            for (var i = 0; i < 9; i++)
            {
                c[i] = (LevelOf(numId, i)?.Start ?? 1) - 1;
            }

            _counters[def.AbstractId] = c;
        }

        if (_numsSeen.Add(numId) && def.StartOverrides.Count > 0)
        {
            foreach (var (li, start) in def.StartOverrides)
            {
                if (li is >= 0 and < 9)
                {
                    c[li] = start - 1;
                }
            }
        }

        var level = LevelOf(numId, ilvl);
        if (level is null)
        {
            return "";
        }

        c[ilvl]++;
        for (var deeper = ilvl + 1; deeper < 9; deeper++)
        {
            c[deeper] = (LevelOf(numId, deeper)?.Start ?? 1) - 1;
        }

        if (level.Format is "bullet" or "none")
        {
            return "";
        }

        var sb = new StringBuilder();
        var text = level.Text;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 1 < text.Length && text[i + 1] is >= '1' and <= '9')
            {
                var idx = text[i + 1] - '1';
                var lv = LevelOf(numId, idx);
                var value = idx <= ilvl ? Math.Max(c[idx], lv?.Start ?? 1) : lv?.Start ?? 1;
                var fmt = level.IsLegal ? "decimal" : lv?.Format ?? "decimal";
                sb.Append(Format(value, fmt));
                i++;
            }
            else
            {
                sb.Append(text[i]);
            }
        }

        return sb.ToString().Trim();
    }

    internal static string Format(int value, string fmt) => fmt switch
    {
        "decimalZero" => value < 10 ? "0" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture),
        "upperRoman" => Roman(value),
        "lowerRoman" => Roman(value).ToLowerInvariant(),
        "upperLetter" => Letter(value),
        "lowerLetter" => Letter(value).ToLowerInvariant(),
        "bullet" or "none" => "",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    private static string Roman(int n)
    {
        if (n <= 0)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        (int, string)[] map = [(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"),
            (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")];
        var sb = new StringBuilder();
        foreach (var (v, s) in map)
        {
            while (n >= v)
            {
                sb.Append(s);
                n -= v;
            }
        }

        return sb.ToString();
    }

    /// <summary>Word lặp chữ: 27 → AA, 28 → BB.</summary>
    private static string Letter(int n)
    {
        if (n <= 0)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        var ch = (char)('A' + (n - 1) % 26);
        return new string(ch, (n - 1) / 26 + 1);
    }
}
