using System.Text.RegularExpressions;
using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Rules;

internal static class Nfr
{
    /// <summary>Dòng yêu cầu phi chức năng của SRS: mã + ô Đặc tả (nếu bảng có cột Đặc tả).</summary>
    public static IReadOnlyList<(string Code, string Spec, string Row, int Block)> SrsRows(DocModel srs)
    {
        var list = new List<(string, string, string, int)>();
        foreach (var t in srs.Tables.Where(t => SrsOutline.IsNonFunctional(srs, t.Index)))
        {
            var codeCol = Recognizers.Column(t, "Mã yêu cầu", "Mã YC", "Mã");
            if (codeCol < 0)
            {
                continue;
            }

            var specCol = Recognizers.Column(t, "Đặc tả", "Mô tả chi tiết", "Chi tiết");
            foreach (var r in t.Grid.Skip(1).Where(r => codeCol < r.Count))
            {
                var code = Codes.Normalize(r[codeCol]);
                if (Codes.IsCode(code) || Codes.IsMalformed(code) && code.Length > 2)
                {
                    list.Add((code, specCol >= 0 && specCol < r.Count ? r[specCol] : "", string.Join(" | ", r), t.Index));
                }
            }
        }

        return list;
    }
}

[Criterion("SRS-E01")]
public sealed class NfrDetailed : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (c.Urd is null || c.Trace is null)
        {
            return Ev.NeedUrd("so cột Đặc tả với yêu cầu phi chức năng của URD");
        }

        var rows = Nfr.SrsRows(c.Srs);
        if (rows.Count == 0)
        {
            var nfr = SrsOutline.NonFunctionalChapter(c.Srs);
            var where = Ev.At(nfr is null ? "Tài liệu SRS" : $"Mục {nfr.Label}", "Không có bảng yêu cầu phi chức năng có cột mã");
            return RuleOutcome.Fail("Không thấy bảng yêu cầu phi chức năng có mã", [where], [Ev.Finding("SRS-E01", "Thiếu bảng yêu cầu phi chức năng", where, FindingLevel.Major)]);
        }

        var urd = c.Trace.UrdRequirements.Where(r => r.Kind == RequirementKind.NonFunctional).ToDictionary(r => r.Code, r => r);
        var bad = new List<(string Code, string Why, int Block, string Row)>();
        foreach (var r in rows)
        {
            var spec = TextNorm.Clean(r.Spec);
            if (spec.Length == 0 || Codes.Normalize(spec) == r.Code)
            {
                bad.Add((r.Code, "cột Đặc tả trống hoặc chỉ ghi lại mã", r.Block, r.Row));
            }
            else if (urd.TryGetValue(r.Code, out var u) && Similarity.Text(spec, u.Text) >= c.Settings.CopySimilarity)
            {
                bad.Add((r.Code, "cột Đặc tả chép lại nguyên văn URD", r.Block, r.Row));
            }
        }

        if (bad.Count == 0)
        {
            return RuleOutcome.Pass($"{rows.Count} yêu cầu phi chức năng đều có đặc tả riêng, không chép lại URD", grade: EvidenceGrade.A);
        }

        var findings = bad.Take(40).Select(b => Ev.Finding("SRS-E01", $"{b.Code}: {b.Why}", Ev.At(c.Srs, b.Block, b.Row), FindingLevel.Major, grade: EvidenceGrade.A)).ToList();
        return RuleOutcome.Fail($"{bad.Count}/{rows.Count} yêu cầu phi chức năng chưa được chi tiết hoá: {Ev.List(bad.Select(b => $"{b.Code} ({b.Why})"), 6)}",
            bad.Take(10).Select(b => Ev.At(c.Srs, b.Block, b.Row)).ToList(), findings, "Chi tiết hoá cột Đặc tả: cách đáp ứng, thông số, giải pháp", EvidenceGrade.A);
    }
}

[Criterion("SRS-E02")]
public sealed class NfrCodes : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (c.Urd is null || c.Trace is null)
        {
            return Ev.NeedUrd("truy vết mã yêu cầu phi chức năng");
        }

        var rows = Nfr.SrsRows(c.Srs);
        if (rows.Count == 0)
        {
            return RuleOutcome.Human("Không thấy bảng yêu cầu phi chức năng có cột mã");
        }

        var problems = new List<(string Why, int Block, string Quote)>();
        foreach (var dup in rows.GroupBy(r => r.Code).Where(g => g.Count() > 1))
        {
            problems.Add(($"trùng mã {dup.Key}", dup.Skip(1).First().Block, dup.Skip(1).First().Row));
        }

        foreach (var r in rows.Where(r => Codes.IsMalformed(r.Code)))
        {
            problems.Add(($"mã gõ sai {r.Code}", r.Block, r.Row));
        }

        foreach (var g in rows.Select(r => (r, s: Codes.Split(r.Code))).Where(x => x.s.Number is not null).GroupBy(x => x.s.Prefix))
        {
            var seq = g.ToList();
            for (var i = 1; i < seq.Count; i++)
            {
                if (seq[i].s.Number > seq[i - 1].s.Number + 1)
                {
                    problems.Add(($"nhảy mã {seq[i - 1].r.Code} → {seq[i].r.Code}", seq[i].r.Block, seq[i].r.Row));
                }
            }
        }

        var urdCodes = c.Trace.UrdRequirements.Select(u => u.Code).ToHashSet();
        foreach (var r in rows.Where(r => !urdCodes.Contains(r.Code)))
        {
            problems.Add(($"mã {r.Code} không có trong URD", r.Block, r.Row));
        }

        if (problems.Count == 0)
        {
            return RuleOutcome.Pass($"{rows.Count} mã phi chức năng liên tục, không trùng, đều có trong URD", grade: EvidenceGrade.A);
        }

        return RuleOutcome.Fail($"{problems.Count} lỗi mã: {Ev.List(problems.Select(p => p.Why), 8)}",
            problems.Take(10).Select(p => Ev.At(c.Srs, p.Block, p.Quote)).ToList(),
            problems.Take(40).Select(p => Ev.Finding("SRS-E02", p.Why, Ev.At(c.Srs, p.Block, p.Quote), grade: EvidenceGrade.A,
                deviation: p.Why.Contains("không có trong URD") ? DeviationType.ExtraInLaterDocument : null)).ToList(),
            "Đánh lại mã liên tục theo URD", EvidenceGrade.A);
    }
}

[Criterion("SRS-E03")]
public sealed partial class NfrQuantities : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (c.Urd is null || c.Trace is null)
        {
            return Ev.NeedUrd("so thông số định lượng");
        }

        var urd = c.Trace.UrdRequirements.Where(r => r.Kind == RequirementKind.NonFunctional).ToDictionary(r => r.Code, r => r);
        var pairs = Nfr.SrsRows(c.Srs).Where(r => urd.ContainsKey(r.Code))
            .Select(r => (r.Code, Srs: r.Row, Urd: urd[r.Code].Text, r.Block))
            .Select(p => (p.Code, p.Srs, p.Urd, p.Block, Diff: Quantities(p.Urd).Where(q => Quantities(p.Srs).Any(s => s.Unit == q.Unit) && !Quantities(p.Srs).Any(s => s == q)).ToList()))
            .ToList();
        var differing = pairs.Where(p => p.Diff.Count > 0).ToList();
        if (pairs.Count == 0)
        {
            return RuleOutcome.Human("Không ghép được yêu cầu phi chức năng SRS với URD theo mã để so thông số");
        }

        if (differing.Count == 0)
        {
            return RuleOutcome.Pass($"{pairs.Count} cặp yêu cầu phi chức năng: thông số định lượng của URD đều giữ trong SRS", grade: EvidenceGrade.B);
        }

        return RuleOutcome.AskAi($"{differing.Count} cặp có thông số khác nhau cùng đơn vị",
            Ev.Clip(string.Join("\n\n", differing.Take(15).Select(d => $"## {d.Code}\nURD: {d.Urd}\nSRS: {d.Srs}")), 12000),
            differing.Take(5).Select(d => Ev.At(c.Srs, d.Block, d.Srs)).ToList());
    }

    private static IReadOnlyList<(string Value, string Unit)> Quantities(string text) =>
        Quantity().Matches(TextNorm.Fold(text)).Select(m => (m.Groups["v"].Value.Replace(',', '.'), Unit(m.Groups["u"].Value))).ToList();

    private static string Unit(string u) => u switch
    {
        "s" or "giay" => "s",
        "phut" => "min",
        "gio" or "h" => "h",
        "nguoi dung" or "user" or "users" or "ccu" => "user",
        _ => u,
    };

    [GeneratedRegex(@"(?<v>\d+(?:[.,]\d+)?)\s?(?<u>%|ms|s|giay|phut|gio|h|gb|mb|tb|tps|ccu|nguoi dung|users?|request)\b")]
    private static partial Regex Quantity();
}

[Criterion("SRS-F01")]
public sealed partial class AcceptanceCriteria : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Điều kiện nghiệm thu", "nghiệm thu");
        if (s is null)
        {
            var where = Ev.At("Chương Nội dung", "Không có mục Điều kiện nghiệm thu");
            return RuleOutcome.Fail("Không có mục Điều kiện nghiệm thu", [where], [Ev.Finding("SRS-F01", "Thiếu điều kiện nghiệm thu", where, FindingLevel.Major)]);
        }

        var text = SrsOutline.Text(c.Srs, s);
        var ev = Ev.At(c.Srs, s.HeadingBlock, Ev.Clip(text, 400));
        if (TextNorm.WordCount(text) < 10)
        {
            return RuleOutcome.Fail("Mục Điều kiện nghiệm thu để trống", [ev], [Ev.Finding("SRS-F01", "Điều kiện nghiệm thu trống", ev, FindingLevel.Major, grade: EvidenceGrade.A)], grade: EvidenceGrade.A);
        }

        if (!Threshold().IsMatch(TextNorm.Fold(text)))
        {
            return RuleOutcome.Fail("Điều kiện nghiệm thu không có ngưỡng đo được (con số, tỷ lệ, thời gian)", [ev],
                [Ev.Finding("SRS-F01", "Điều kiện nghiệm thu không đo được", ev, FindingLevel.Major)], "Ghi ngưỡng đo được cho từng điều kiện");
        }

        var focus = $"## SRS {s.Label}\n{Ev.Clip(text, 6000)}";
        if (c.Urd?.FindSection("nghiệm thu") is { } u)
        {
            focus += $"\n\n## URD {u.Label}\n{Ev.Clip(SrsOutline.Text(c.Urd, u), 6000)}";
        }

        return RuleOutcome.AskAi("Có điều kiện nghiệm thu với ngưỡng đo được", focus, [ev]);
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)?\s?(%|ms|s\b|giay|phut|gio|ngay|lan|nguoi|user|tps|ccu|gb|mb)")]
    private static partial Regex Threshold();
}

[Criterion("SRS-F02")]
public sealed class Appendix : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Phụ lục");
        if (s is null)
        {
            return RuleOutcome.NotApplicable("Tài liệu không có phụ lục");
        }

        var parts = c.Srs.Sections.Where(x => x.HeadingBlock >= s.HeadingBlock && x.HeadingBlock < s.EndBlock).ToList();
        var empty = parts.Where(x => !c.Srs.Sections.Any(y => y.HeadingBlock > x.HeadingBlock && y.HeadingBlock < x.EndBlock)
                                     && TextNorm.WordCount(c.Srs.TextOf(x)) == 0 && SrsOutline.Drawings(c.Srs, x) == 0).ToList();
        if (empty.Count == 0)
        {
            return RuleOutcome.Pass($"Phụ lục có nội dung ({parts.Count} mục)", [Ev.At(c.Srs, s.HeadingBlock, s.Label)]);
        }

        return RuleOutcome.Fail($"Mục phụ lục chỉ có tiêu đề: {Ev.List(empty.Select(e => e.Label))}",
            empty.Take(5).Select(e => Ev.At(c.Srs, e.HeadingBlock, e.Label)).ToList(),
            empty.Select(e => Ev.Finding("SRS-F02", "Phụ lục để trống", Ev.At(c.Srs, e.HeadingBlock, e.Label), grade: EvidenceGrade.A)).ToList(),
            "Bổ sung nội dung hoặc xoá mục phụ lục trống", EvidenceGrade.A);
    }
}
