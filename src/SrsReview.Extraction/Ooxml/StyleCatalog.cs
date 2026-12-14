using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Wordprocessing;

namespace SrsReview.Extraction.Ooxml;

/// <summary>Thông tin một style đã giải theo chuỗi basedOn.</summary>
internal sealed record StyleInfo(string Id, string Name, int? OutlineLevel, int? NumId, int? Ilvl, bool Bold, bool Italic);

/// <summary>styles.xml: tên style, outline level, numPr kế thừa, đậm/nghiêng mặc định.</summary>
internal sealed partial class StyleCatalog
{
    private readonly Dictionary<string, Style> _raw = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StyleInfo> _resolved = new(StringComparer.Ordinal);
    private readonly string _defaultParagraphStyle = "";

    public StyleCatalog(Styles? styles)
    {
        if (styles is null)
        {
            return;
        }

        foreach (var s in styles.Elements<Style>())
        {
            if (s.StyleId?.Value is { } id)
            {
                _raw[id] = s;
                if (s.Type?.Value == StyleValues.Paragraph && s.Default?.Value == true)
                {
                    _defaultParagraphStyle = id;
                }
            }
        }
    }

    public string DefaultParagraphStyle => _defaultParagraphStyle;

    public StyleInfo Get(string? styleId)
    {
        var id = string.IsNullOrEmpty(styleId) ? _defaultParagraphStyle : styleId;
        if (_resolved.TryGetValue(id, out var hit))
        {
            return hit;
        }

        var info = Resolve(id, 0);
        _resolved[id] = info;
        return info;
    }

    private StyleInfo Resolve(string id, int depth)
    {
        if (depth > 20 || !_raw.TryGetValue(id, out var s))
        {
            return new StyleInfo(id, id, null, null, null, false, false);
        }

        var parent = s.BasedOn?.Val?.Value is { } b && b != id ? Resolve(b, depth + 1) : null;
        var ppr = s.StyleParagraphProperties;
        var rpr = s.StyleRunProperties;
        var name = s.StyleName?.Val?.Value ?? id;

        int? outline = ppr?.OutlineLevel?.Val?.Value is { } ol ? ol : parent?.OutlineLevel;
        if (outline is null && HeadingName().Match(name) is { Success: true } m)
        {
            outline = int.Parse(m.Groups[1].Value) - 1;
        }

        var numPr = ppr?.NumberingProperties;
        int? numId = numPr?.NumberingId?.Val?.Value is { } n ? n : parent?.NumId;
        int? ilvl = numPr?.NumberingLevelReference?.Val?.Value is { } l ? l : (numPr is null ? parent?.Ilvl : 0);
        var bold = rpr?.Bold is { } bo ? bo.Val?.Value ?? true : parent?.Bold ?? false;
        var italic = rpr?.Italic is { } it ? it.Val?.Value ?? true : parent?.Italic ?? false;
        return new StyleInfo(id, name, outline is >= 0 and <= 8 ? outline : null, numId, ilvl, bold, italic);
    }

    /// <summary>"heading 1", "Heading 2", "Tiêu đề 3"…</summary>
    [GeneratedRegex(@"^(?:heading|tiêu đề|tieu de)\s*([1-9])$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingName();
}
