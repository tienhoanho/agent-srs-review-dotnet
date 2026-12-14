using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Rules;

[Criterion("SRS-B01")]
public sealed class PurposeAndScope : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var purpose = c.Srs.FindSection("Mục đích");
        var scope = c.Srs.FindSection("Phạm vi");
        var missing = new[] { ("Mục đích", purpose), ("Phạm vi", scope) }
            .Where(x => x.Item2 is null || TextNorm.WordCount(c.Srs.TextOf(x.Item2)) < 5).Select(x => x.Item1).ToList();
        if (missing.Count > 0)
        {
            var where = Ev.At("Chương Tổng quan", $"{string.Join(", ", missing)}: trống hoặc không có");
            return RuleOutcome.Fail($"Mục {string.Join(", ", missing)} không có hoặc để trống", [where],
                [Ev.Finding("SRS-B01", $"Thiếu nội dung {string.Join(", ", missing)}", where)], grade: EvidenceGrade.A);
        }

        var text = c.Srs.TextOf(purpose!) + "\n" + c.Srs.TextOf(scope!);
        var ev = new List<Evidence> { Ev.At(c.Srs, purpose!.HeadingBlock, Ev.Clip(c.Srs.TextOf(purpose), 400)), Ev.At(c.Srs, scope!.HeadingBlock, Ev.Clip(c.Srs.TextOf(scope), 400)) };
        var folded = TextNorm.Fold(text);
        if (folded.Contains("thiet ke") && folded.Contains("kiem thu"))
        {
            return RuleOutcome.AskAi("Có mục đích, phạm vi; có nêu làm cơ sở thiết kế và kiểm thử",
                $"## {purpose.Label}\n{c.Srs.TextOf(purpose)}\n\n## {scope.Label}\n{c.Srs.TextOf(scope)}", ev);
        }

        return RuleOutcome.AskAi("Mục đích chưa nêu rõ tài liệu là cơ sở cho thiết kế và kịch bản kiểm thử",
            $"## {purpose.Label}\n{c.Srs.TextOf(purpose)}\n\n## {scope.Label}\n{c.Srs.TextOf(scope)}", ev);
    }
}

[Criterion("SRS-B02")]
public sealed class UrdReference : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Tài liệu liên quan", "Tài liệu tham khảo");
        if (s is null)
        {
            var where = Ev.At("Chương Tổng quan", "Không có mục Tài liệu liên quan");
            return RuleOutcome.Fail("Không có mục Tài liệu liên quan nên không dẫn chiếu URD", [where],
                [Ev.Finding("SRS-B02", "Không dẫn chiếu URD", where, FindingLevel.Major)]);
        }

        var lines = c.Srs.BlocksOf(s).SelectMany(b => b switch
        {
            Paragraph p => [(b.Index, p.Text)],
            Table t => t.Grid.Select(r => (b.Index, string.Join(" | ", r))),
            _ => [],
        }).Where(x => TextNorm.Fold(x.Item2) is var f && (f.Contains("urd") || f.Contains("yeu cau nguoi su dung"))).ToList();
        if (lines.Count == 0)
        {
            var where = Ev.At(c.Srs, s.HeadingBlock, Ev.Clip(c.Srs.TextOf(s), 300));
            return RuleOutcome.Fail("Mục Tài liệu liên quan không dẫn chiếu URD", [where],
                [Ev.Finding("SRS-B02", "Không dẫn chiếu URD", where, FindingLevel.Major, grade: EvidenceGrade.A)],
                "Bổ sung URD tương ứng (tên, phiên bản)", EvidenceGrade.A);
        }

        var ev = lines.Select(l => Ev.At(c.Srs, l.Index, l.Item2)).ToList();
        var versions = lines.Select(l => Recognizers.NormalizeVersion(l.Item2)).Where(v => v.Length > 0).ToList();
        if (versions.Count == 0)
        {
            return RuleOutcome.Fail("Có dẫn chiếu URD nhưng không ghi phiên bản", ev,
                [Ev.Finding("SRS-B02", "Dẫn chiếu URD thiếu phiên bản", ev[0], grade: EvidenceGrade.A)], "Ghi phiên bản URD", EvidenceGrade.A);
        }

        if (c.Urd is not null && Recognizers.NormalizeVersion(Recognizers.Cover(c.Urd).Version?.Value ?? "") is { Length: > 0 } urdVersion
            && !versions.Any(v => Recognizers.SameVersion(v, urdVersion)))
        {
            return RuleOutcome.Fail($"SRS dẫn chiếu URD phiên bản {string.Join(", ", versions)} nhưng URD nộp kèm là {urdVersion}", ev,
                [Ev.Finding("SRS-B02", "Phiên bản URD dẫn chiếu không khớp URD nộp kèm", ev[0], FindingLevel.Major, DeviationType.VersionMismatch, FixLocation.BetweenDocuments, grade: EvidenceGrade.A)],
                "Cập nhật phiên bản URD trong Tài liệu liên quan", EvidenceGrade.A);
        }

        return RuleOutcome.Pass($"Dẫn chiếu URD phiên bản {versions[0]}", ev, c.Urd is null ? EvidenceGrade.B : EvidenceGrade.A);
    }
}

[Criterion("SRS-C01")]
public sealed class ProblemStatement : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Phát biểu bài toán");
        if (s is null)
        {
            var where = Ev.At("Chương Tổng quan hệ thống", "Không có mục Phát biểu bài toán");
            return RuleOutcome.Fail("Không có mục Phát biểu bài toán", [where], [Ev.Finding("SRS-C01", "Thiếu Phát biểu bài toán", where)]);
        }

        var text = SrsOutline.Text(c.Srs, s);
        var ev = Ev.At(c.Srs, s.HeadingBlock, Ev.Clip(text, 400));
        if (TextNorm.WordCount(text) < 30)
        {
            return RuleOutcome.Fail("Phát biểu bài toán quá ngắn (dưới 30 từ)", [ev], [Ev.Finding("SRS-C01", "Phát biểu bài toán sơ sài", ev, grade: EvidenceGrade.A)], grade: EvidenceGrade.A);
        }

        return RuleOutcome.AskAi("Có phát biểu bài toán", $"Sản phẩm: {Recognizers.Cover(c.Srs).ProductName?.Value}\n\n{Ev.Clip(text, 8000)}", [ev]);
    }
}

[Criterion("SRS-C02")]
public sealed class GoalsMatchUrd : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (c.Urd is null || c.Trace is null)
        {
            return Ev.NeedUrd("đối chiếu mục tiêu hệ thống");
        }

        var s = c.Srs.FindSection("Mục tiêu và phạm vi", "Mục tiêu");
        if (s is null)
        {
            var where = Ev.At("Chương Tổng quan hệ thống", "Không có mục Mục tiêu và phạm vi hệ thống");
            return RuleOutcome.Fail("SRS không có mục Mục tiêu và phạm vi hệ thống", [where], [Ev.Finding("SRS-C02", "Thiếu mục tiêu hệ thống", where, FindingLevel.Major)]);
        }

        var goals = c.Trace.UrdRequirements.Where(r => r.Kind == RequirementKind.Goal).ToList();
        var srsText = SrsOutline.Text(c.Srs, s);
        var ev = Ev.At(c.Srs, s.HeadingBlock, Ev.Clip(srsText, 400));
        if (goals.Count == 0)
        {
            var urdGoal = c.Urd.FindSection("Mục tiêu");
            return urdGoal is null
                ? RuleOutcome.Human("URD không có bảng mã mục tiêu để đối chiếu", [ev])
                : RuleOutcome.Human("URD không có mã mục tiêu; cần người so nội dung mục tiêu hai tài liệu",
                    [ev, Ev.At(c.Urd, urdGoal.HeadingBlock, Ev.Clip(SrsOutline.Text(c.Urd, urdGoal), 400), Inputs.Urd)]);
        }

        var srsWords = TextNorm.Words(srsText).ToHashSet();
        double Covered(string name) => Similarity.Bag(name) is { Count: > 0 } bag ? (double)bag.Count(srsWords.Contains) / bag.Count : 0;
        var missing = goals.Where(g => !srsText.Contains(g.Code, StringComparison.OrdinalIgnoreCase) && Covered(g.Name) < 0.7).ToList();
        if (missing.Count == 0)
        {
            return RuleOutcome.Pass($"Đủ {goals.Count} mục tiêu của URD", [ev], EvidenceGrade.A);
        }

        var findings = missing.Select(m => Ev.Finding("SRS-C02", $"Mục tiêu {m.Code} của URD không có trong SRS", Ev.At(m.Location, $"{m.Code} {m.Name}", Inputs.Urd),
            FindingLevel.Major, DeviationType.MissingInLaterDocument, grade: EvidenceGrade.A)).ToList();
        return RuleOutcome.Fail($"Thiếu {missing.Count}/{goals.Count} mục tiêu URD: {Ev.List(missing.Select(m => m.Code))}", [ev], findings,
            "Bổ sung mục tiêu (mã, nội dung) như URD", EvidenceGrade.A);
    }
}

[Criterion("SRS-C03")]
public sealed class FunctionalDecomposition : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        foreach (var p in c.Srs.Paragraphs.Where(p => !p.InToc && TextNorm.Fold(p.Text).Contains("phan ra chuc nang")))
        {
            var near = c.Srs.Blocks.Skip(Math.Max(0, p.Index - 3)).Take(10)
                .Sum(b => b switch { Paragraph x => x.Drawings.Count, Table t => t.Drawings, _ => 0 });
            if (near > 0)
            {
                return RuleOutcome.Pass("Có mô hình phân rã chức năng (hình)", [Ev.At(c.Srs, p.Index, p.Text)], EvidenceGrade.A);
            }
        }

        var model = c.Srs.FindSection("Mô hình hệ thống", "Mô hình phân rã", "Sơ đồ chức năng");
        if (model is not null && SrsOutline.Drawings(c.Srs, model) > 0)
        {
            return RuleOutcome.Pass("Mục mô hình hệ thống có hình; không thấy chú thích \"phân rã chức năng\" nên xếp hạng B",
                [Ev.At(c.Srs, model.HeadingBlock, model.Label)]);
        }

        var where = Ev.At(model is null ? "Chương Tổng quan hệ thống" : $"Mục {model.Label}", "Không có hình mô hình phân rã chức năng");
        return RuleOutcome.Fail("Không có mô hình phân rã chức năng", [where],
            [Ev.Finding("SRS-C03", "Thiếu mô hình phân rã chức năng", where, FindingLevel.Major)], "Bổ sung sơ đồ phân rã chức năng");
    }
}

[Criterion("SRS-C04")]
public sealed class SoftwareModel : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Mô hình phần mềm", "Mô hình ứng dụng") ?? c.Srs.FindSection("Mô hình hệ thống");
        if (s is null)
        {
            var where = Ev.At("Chương Tổng quan hệ thống", "Không có mô hình phần mềm");
            return RuleOutcome.Fail("Không có mục mô hình phần mềm", [where], [Ev.Finding("SRS-C04", "Thiếu mô hình phần mềm", where)]);
        }

        var text = SrsOutline.Text(c.Srs, s);
        var f = TextNorm.Fold(text);
        if (!new[] { "web", "mobile", "desktop", "client" }.Any(f.Contains))
        {
            var where = Ev.At(c.Srs, s.HeadingBlock, s.Label);
            return RuleOutcome.Fail("Không nêu loại mô hình phần mềm (Web, Mobile, Desktop, Client/Server)", [where],
                [Ev.Finding("SRS-C04", "Chưa chọn loại mô hình phần mềm", where)]);
        }

        return RuleOutcome.AskAi("Có nêu loại mô hình phần mềm", Ev.Clip(text, 8000), [Ev.At(c.Srs, s.HeadingBlock, s.Label)]);
    }
}

[Criterion("SRS-C05")]
public sealed class TechnologyModel : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Mô hình công nghệ", "Kiến trúc công nghệ", "Mô hình kiến trúc");
        if (s is null)
        {
            var where = Ev.At("Chương Tổng quan hệ thống", "Không có mô hình công nghệ");
            return RuleOutcome.Fail("Không có mục mô hình công nghệ", [where], [Ev.Finding("SRS-C05", "Thiếu mô hình công nghệ", where, FindingLevel.Major)]);
        }

        var focus = $"## SRS {s.Label}\n{Ev.Clip(SrsOutline.Text(c.Srs, s), 6000)}";
        if (c.Srs.FindSection("ràng buộc thiết kế") is { } d)
        {
            focus += $"\n\n## SRS {d.Label}\n{Ev.Clip(SrsOutline.Text(c.Srs, d), 3000)}";
        }

        if (c.Prd?.FindSection("công nghệ", "kiến trúc") is { } p)
        {
            focus += $"\n\n## PRD {p.Label}\n{Ev.Clip(SrsOutline.Text(c.Prd, p), 3000)}";
        }

        return RuleOutcome.AskAi("Có mô hình công nghệ", focus, [Ev.At(c.Srs, s.HeadingBlock, s.Label)]);
    }
}

[Criterion("SRS-C06")]
public sealed class IntegrationModel : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Mô hình kết nối", "Mô hình tích hợp", "kết nối, tích hợp", "Tích hợp");
        if (s is not null && (SrsOutline.Drawings(c.Srs, s) > 0 || c.Srs.BlocksOf(s).OfType<Table>().Any()))
        {
            return RuleOutcome.Pass("Có mô hình kết nối, tích hợp", [Ev.At(c.Srs, s.HeadingBlock, s.Label)]);
        }

        var mentions = c.Srs.Paragraphs.Where(p => !p.InToc && TextNorm.Fold(p.Text) is var f && (f.Contains("tich hop") || f.Contains("ket noi voi") || f.Contains("api"))).Take(5).ToList();
        if (mentions.Count == 0)
        {
            return RuleOutcome.NotApplicable("Tài liệu không nhắc tới tích hợp với hệ thống bên ngoài");
        }

        return RuleOutcome.AskAi("Tài liệu nhắc tới tích hợp nhưng không thấy mục mô hình kết nối có hình",
            string.Join("\n", mentions.Select(m => $"[#{m.Index}] {m.Text}")), mentions.Select(m => Ev.At(c.Srs, m.Index, m.Text)).ToList());
    }
}
