using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Rules;

internal static class Units
{
    public static RuleOutcome? NoUnits(ReviewContext c, string code, out IReadOnlyList<FunctionUnit> units)
    {
        units = SrsOutline.Functions(c.Srs);
        if (units.Count > 0)
        {
            return null;
        }

        var where = Ev.At("Chương Đặc tả yêu cầu chức năng", "Không nhận ra chức năng nào");
        return RuleOutcome.Fail("Không nhận ra chức năng nào trong chương Đặc tả yêu cầu chức năng", [where],
            [Ev.Finding(code, "Không có đặc tả chức năng", where, FindingLevel.Major)]);
    }

    public static Evidence At(ReviewContext c, FunctionUnit u, string quote) => Ev.At(c.Srs, u.Section.HeadingBlock, quote);

    public static RuleOutcome FailUnits(string code, string what, ReviewContext c, IReadOnlyList<FunctionUnit> bad, int total, string fix,
        FindingLevel level = FindingLevel.Major) =>
        RuleOutcome.Fail($"{bad.Count}/{total} chức năng {what}: {Ev.List(bad.Select(b => b.Section.Label))}",
            bad.Take(10).Select(b => At(c, b, b.Section.Label)).ToList(),
            bad.Take(40).Select(b => Ev.Finding(code, $"Chức năng {what}", At(c, b, b.Section.Label), level, grade: EvidenceGrade.A)).ToList(),
            fix, EvidenceGrade.A);

    /// <summary>Bảng tình huống sử dụng: có cột hành động / hoạt động / tác nhân, hoặc cột "Bước" (so nguyên ô, tránh "Bắt buộc").</summary>
    public static bool IsUseCaseTable(Table t)
    {
        var h = t.Header.Select(TextNorm.Fold).ToList();
        return h.Count >= 3 && h.Any(x => x.StartsWith("hanh dong", StringComparison.Ordinal) || x.StartsWith("hoat dong", StringComparison.Ordinal)
                                          || x.StartsWith("tac nhan", StringComparison.Ordinal) || x == "buoc");
    }
}

[Criterion("SRS-D01")]
public sealed class FunctionSummary : ICriterion
{
    private static readonly (string Name, string[] Words)[] Parts =
    [
        ("đối tượng sử dụng", ["doi tuong", "tac nhan", "nguoi dung", "actor", "vai tro"]),
        ("mục đích", ["muc dich", "cho phep", "giup", "nham"]),
        ("đầu vào", ["dau vao", "input", "nhap"]),
        ("đầu ra", ["dau ra", "ket qua", "output", "hien thi"]),
    ];

    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (Units.NoUnits(c, "SRS-D01", out var units) is { } none)
        {
            return none;
        }

        var missing = units.Where(u => u.Child("Mô tả tóm tắt") is not { } s || TextNorm.WordCount(c.Srs.TextOf(s)) < 5).ToList();
        if (missing.Count > 0)
        {
            return Units.FailUnits("SRS-D01", "không có Mô tả tóm tắt", c, missing, units.Count, "Viết Mô tả tóm tắt: đối tượng, mục đích, đầu vào, đầu ra");
        }

        var partial = units.Select(u => (U: u, Text: c.Srs.TextOf(u.Child("Mô tả tóm tắt")!)))
            .Select(x => (x.U, x.Text, Lacks: Parts.Where(p => !p.Words.Any(TextNorm.Fold(x.Text).Contains)).Select(p => p.Name).ToList()))
            .Where(x => x.Lacks.Count > 0).ToList();
        if (partial.Count == 0)
        {
            return RuleOutcome.Pass($"{units.Count} chức năng đều có Mô tả tóm tắt nêu đối tượng, mục đích, đầu vào, đầu ra", grade: EvidenceGrade.B);
        }

        return RuleOutcome.AskAi($"{partial.Count}/{units.Count} mô tả tóm tắt không thấy từ khoá của một số phần",
            Ev.Clip(string.Join("\n\n", partial.Take(15).Select(p => $"## {p.U.Section.Label} (không thấy: {string.Join(", ", p.Lacks)})\n{p.Text}")), 12000),
            partial.Take(5).Select(p => Units.At(c, p.U, p.U.Section.Label)).ToList());
    }
}

[Criterion("SRS-D02")]
public sealed class TraceTablePerFunction : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (Units.NoUnits(c, "SRS-D02", out var units) is { } none)
        {
            return none;
        }

        var bad = units.Where(u =>
        {
            var blocks = SrsOutline.AllBlocks(c.Srs, u.Section).ToList();
            var hasTable = blocks.OfType<Table>().Any(t => Recognizers.HeaderHas(t, ["Mã UC", "Mã yêu cầu", "URD", "Mã YC", "SR ID"]));
            var hasHeading = blocks.OfType<Paragraph>().Any(p => TextNorm.Fold(p.Text).Contains("yeu cau dap ung"));
            var hasCode = c.Trace is not null && c.Trace.Links.Any(l => l.Method == MatchMethod.ExactCode && l.Srs.BlockIndex == u.Section.HeadingBlock);
            return !(hasTable || hasHeading && hasCode);
        }).ToList();
        if (bad.Count == 0)
        {
            return RuleOutcome.Pass($"{units.Count} chức năng đều có bảng yêu cầu đáp ứng truy vết về URD", grade: EvidenceGrade.A);
        }

        return Units.FailUnits("SRS-D02", "không có bảng \"Các yêu cầu đáp ứng\" (Mã UC ↔ Mã yêu cầu URD)", c, bad, units.Count,
            "Thêm bảng Các yêu cầu đáp ứng cho từng chức năng");
    }
}

[Criterion("SRS-D03")]
public sealed class UrdCoverage : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (c.Urd is null || c.Trace is null)
        {
            return Ev.NeedUrd("đối chiếu hai chiều danh sách yêu cầu");
        }

        var t = c.Trace;
        var urd = t.UrdRequirements.Where(r => r.Kind == RequirementKind.Functional).ToList();
        if (urd.Count == 0)
        {
            return RuleOutcome.Human("Không tìm thấy bảng mã yêu cầu chức năng trong URD (cột Mã yêu cầu / Mã YC)");
        }

        var missing = t.MissingInSrs(RequirementKind.Functional).ToList();
        var extra = t.ExtraInSrs(RequirementKind.Functional).ToList();
        var findings = missing.Select(m => Ev.Finding("SRS-D03", $"Yêu cầu {m.Code} của URD chưa được đặc tả trong SRS",
                Ev.At(m.Location, $"{m.Code} {m.Name}", Inputs.Urd), FindingLevel.Major, DeviationType.MissingInLaterDocument, grade: EvidenceGrade.A)
                with { MatchStatus = MatchStatus.NotMatched, PairedBy = PairedBy.Rule })
            .Concat(extra.Select(e => Ev.Finding("SRS-D03", $"Chức năng {e.Code} của SRS không có yêu cầu URD tương ứng",
                Ev.At(e.Location, $"{e.Code} {e.Name}"), FindingLevel.Major, DeviationType.ExtraInLaterDocument, grade: EvidenceGrade.B)
                with { MatchStatus = MatchStatus.NotMatched, PairedBy = PairedBy.Rule }))
            .ToList();
        var linked = t.Links.Count(l => l.Urd.Kind == RequirementKind.Functional);
        var byCode = t.Links.Count(l => l.Urd.Kind == RequirementKind.Functional && l.Method == MatchMethod.ExactCode);
        var summary = $"URD {urd.Count} yêu cầu chức năng: {linked} khớp ({byCode} theo mã), {t.Pending.Count} chờ xác nhận, {missing.Count} thiếu; SRS thừa {extra.Count}";
        if (missing.Count > 0 || extra.Count > 0)
        {
            var ev = findings.Take(10).Select(f => new Evidence(f.Evidence.Location, f.Evidence.Quote, true, f.Evidence.DocRef)).ToList();
            return RuleOutcome.Fail($"{summary}. Thiếu: {Ev.List(missing.Select(m => m.Code))}. Thừa: {Ev.List(extra.Select(e => e.Code))}", ev, findings,
                "Đặc tả đủ mọi yêu cầu URD; bỏ hoặc bổ sung yêu cầu URD cho chức năng thừa", EvidenceGrade.A);
        }

        if (t.Pending.Count > 0)
        {
            return RuleOutcome.Human($"{summary}. Cặp ghép theo tên cần người xác nhận: {Ev.List(t.Pending.Select(p => $"{p.Urd.Key} ↔ {p.Srs.Name} ({p.Score:0.00})"))}",
                findings: t.Pending.Select(p => Ev.Finding("SRS-D03", $"Cần xác nhận {p.Urd.Key} ↔ {p.Srs.Name}", Ev.At(p.Srs.Location, p.Srs.Name), FindingLevel.Info,
                    fix: FixLocation.ProjectConfirm, grade: EvidenceGrade.C, second: Ev.At(p.Urd.Location, $"{p.Urd.Key} {p.Urd.Name}", Inputs.Urd))
                    with { Direction = Direction.DocToDoc, MatchStatus = MatchStatus.MatchedPending, PairedBy = PairedBy.Rule }).ToList());
        }

        var grade = byCode == linked ? EvidenceGrade.A : EvidenceGrade.B;
        return RuleOutcome.Pass(summary, t.Links.Take(5).Select(l => Ev.At(l.Srs.Location, l.Srs.Name)).ToList(), grade);
    }
}

[Criterion("SRS-D04")]
public sealed class UserInterface : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (Units.NoUnits(c, "SRS-D04", out var units) is { } none)
        {
            return none;
        }

        var bad = units.Where(u => u.Child("Yêu cầu giao diện", "Giao diện") is not { } s || SrsOutline.Drawings(c.Srs, s) == 0)
            .Where(u => SrsOutline.Drawings(c.Srs, u.Section) == 0 || u.Child("Yêu cầu giao diện", "Giao diện") is null)
            .ToList();
        if (bad.Count == 0)
        {
            return RuleOutcome.Pass($"{units.Count} chức năng đều có Yêu cầu giao diện kèm hình", grade: EvidenceGrade.B);
        }

        return Units.FailUnits("SRS-D04", "không có Yêu cầu giao diện kèm hình mockup / luồng màn hình", c, bad, units.Count,
            "Bổ sung sơ đồ luồng màn hình và hình giao diện cho từng thao tác");
    }
}

[Criterion("SRS-D05")]
public sealed class UseCaseFlows : ICriterion
{
    private static readonly string[] Alternate = ["thay the", "ngoai le", "loi", "khong thanh cong", "huy", "khong hop le", "khong co quyen", "that bai"];

    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (Units.NoUnits(c, "SRS-D05", out var units) is { } none)
        {
            return none;
        }

        var withoutUc = units.Where(u => !SrsOutline.AllBlocks(c.Srs, u.Section).OfType<Table>().Any(Units.IsUseCaseTable)).ToList();
        if (withoutUc.Count > 0)
        {
            return Units.FailUnits("SRS-D05", "không có bảng tình huống sử dụng", c, withoutUc, units.Count,
                "Bổ sung tình huống sử dụng: luồng chính và luồng thay thế/lỗi");
        }

        var noAlt = units.Where(u => !Alternate.Any(TextNorm.Fold(SrsOutline.Text(c.Srs, u.Section)).Contains)).ToList();
        if (noAlt.Count == 0)
        {
            return RuleOutcome.Pass($"{units.Count} chức năng có tình huống sử dụng và có nhắc luồng thay thế/lỗi", grade: EvidenceGrade.B);
        }

        return RuleOutcome.AskAi($"{noAlt.Count}/{units.Count} chức năng không thấy từ khoá luồng thay thế/lỗi",
            Ev.Clip(string.Join("\n\n", noAlt.Take(8).Select(u => $"## {u.Section.Label}\n{Ev.Clip(SrsOutline.Text(c.Srs, u.Section), 1500)}")), 12000),
            noAlt.Take(5).Select(u => Units.At(c, u, u.Section.Label)).ToList());
    }
}

[Criterion("SRS-D06")]
public sealed class UseCaseColumns : ICriterion
{
    private static readonly (string Name, string[] Aliases)[] Columns =
    [
        ("Tác nhân", ["tac nhan", "actor", "nguoi thuc hien", "doi tuong"]),
        ("Hành động", ["hanh dong", "hoat dong", "mo ta"]),
        ("Thông tin đầu vào", ["dau vao", "input"]),
        ("Thông tin đầu ra", ["dau ra", "output", "ket qua"]),
    ];

    public RuleOutcome Evaluate(ReviewContext c)
    {
        var chapter = SrsOutline.FunctionalChapter(c.Srs);
        var tables = c.Srs.Tables.Where(Units.IsUseCaseTable)
            .Where(t => chapter is null || t.Index > chapter.HeadingBlock && t.Index < chapter.EndBlock).ToList();
        if (tables.Count == 0)
        {
            var where = Ev.At("Chương Đặc tả yêu cầu chức năng", "Không có bảng tình huống sử dụng");
            return RuleOutcome.Fail("Không có bảng tình huống sử dụng (Tác nhân / Hành động)", [where],
                [Ev.Finding("SRS-D06", "Thiếu bảng tình huống sử dụng", where, FindingLevel.Major)]);
        }

        var bad = tables.Select(t => (T: t, Lacks: Columns.Where(col => !t.Header.Select(TextNorm.Fold).Any(h => col.Aliases.Any(h.Contains))).Select(x => x.Name).ToList()))
            .Where(x => x.Lacks.Count > 0).ToList();
        if (bad.Count == 0)
        {
            return RuleOutcome.Pass($"{tables.Count} bảng tình huống sử dụng đủ cột Tác nhân, Hành động, Thông tin đầu vào, đầu ra", grade: EvidenceGrade.A);
        }

        var findings = bad.Take(40).Select(b => Ev.Finding("SRS-D06", $"Bảng tình huống thiếu cột {string.Join(", ", b.Lacks)}",
            Ev.At(c.Srs, b.T.Index, string.Join(" | ", b.T.Header)), grade: EvidenceGrade.A)).ToList();
        return RuleOutcome.Fail($"{bad.Count}/{tables.Count} bảng tình huống thiếu cột: {Ev.List(bad.Select(b => $"{c.Srs.Locate(b.T.Index)} thiếu {string.Join(", ", b.Lacks)}"), 5)}",
            bad.Take(10).Select(b => Ev.At(c.Srs, b.T.Index, string.Join(" | ", b.T.Header))).ToList(), findings,
            "Dùng bảng tình huống của biểu mẫu với đủ 4 cột", EvidenceGrade.A);
    }
}

[Criterion("SRS-D07")]
public sealed class BusinessRules : ICriterion
{
    private static readonly string[] Kinds = ["kiem tra", "bat buoc", "thong bao", "phan quyen", "quyen", "dinh dang", "toi da", "toi thieu", "hop le", "quy tac"];

    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (Units.NoUnits(c, "SRS-D07", out var units) is { } none)
        {
            return none;
        }

        var weak = units.Select(u => (U: u, Text: SrsOutline.Text(c.Srs, u.Section)))
            .Select(x => (x.U, x.Text, Hits: Kinds.Count(TextNorm.Fold(x.Text).Contains)))
            .OrderBy(x => x.Hits).ToList();
        var thin = weak.Where(x => x.Hits < 2).ToList();
        return RuleOutcome.AskAi(
            $"{thin.Count}/{units.Count} chức năng ít nhắc quy tắc nghiệp vụ, kiểm tra dữ liệu, thông báo, phân quyền",
            Ev.Clip(string.Join("\n\n", weak.Take(6).Select(x => $"## {x.U.Section.Label}\n{Ev.Clip(x.Text, 2000)}")), 12000),
            weak.Take(5).Select(x => Units.At(c, x.U, x.U.Section.Label)).ToList());
    }
}

[Criterion("SRS-D08")]
public sealed class NoThinFunctions : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (Units.NoUnits(c, "SRS-D08", out var units) is { } none)
        {
            return none;
        }

        var min = c.Settings.MinFunctionWords;
        var thin = units.Where(u => TextNorm.WordCount(SrsOutline.Text(c.Srs, u.Section)) < min).ToList();
        if (thin.Count == 0)
        {
            return RuleOutcome.Pass($"{units.Count} chức năng đều có nội dung từ {min} từ trở lên", grade: EvidenceGrade.A);
        }

        return Units.FailUnits("SRS-D08", $"chỉ có tiêu đề hoặc dưới {min} từ", c, thin, units.Count, "Đặc tả đầy đủ các chức năng sơ sài");
    }
}

[Criterion("SRS-D09")]
public sealed class NamesMatchUrd : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (c.Urd is null || c.Trace is null)
        {
            return Ev.NeedUrd("đối chiếu tên chức năng và tác nhân");
        }

        var renamed = c.Trace.Links.Where(l => l.Method == MatchMethod.ExactCode && l.Urd.Kind == RequirementKind.Functional
                                               && l.Urd.Name.Length > 0 && l.Srs.Name.Length > 0
                                               && Similarity.Name(l.Urd.Name, l.Srs.Name) < c.Settings.NameMatchReview)
            .Where(l => !TextNorm.Fold(l.Srs.Text).Contains(TextNorm.Fold(l.Urd.Name)))
            .ToList();
        var urdActors = Actors(c.Urd, ["Đối tượng", "Tác nhân", "Người sử dụng"]);
        var srsActors = Actors(c.Srs, ["Tác nhân"]);
        var strange = srsActors.Where(a => urdActors.Count > 0 && !urdActors.Any(u => Similarity.Name(u, a) >= 0.8 || TextNorm.Fold(u).Contains(TextNorm.Fold(a))))
            .Take(15).ToList();
        var findings = renamed.Take(40).Select(l => Ev.Finding("SRS-D09", $"Tên chức năng {l.Urd.Code} khác URD",
                Ev.At(l.Srs.Location, l.Srs.Name), FindingLevel.Minor, DeviationType.ValueMismatch, FixLocation.BetweenDocuments, grade: EvidenceGrade.A,
                second: Ev.At(l.Urd.Location, l.Urd.Name, Inputs.Urd)))
            .ToList();
        if (renamed.Count == 0 && strange.Count == 0)
        {
            return RuleOutcome.Pass($"Tên chức năng khớp URD; tác nhân trong SRS đều có trong URD ({urdActors.Count} tác nhân URD)", grade: urdActors.Count > 0 ? EvidenceGrade.A : EvidenceGrade.B);
        }

        var parts = new List<string>();
        if (renamed.Count > 0)
        {
            parts.Add($"{renamed.Count} chức năng đổi tên so với URD: {Ev.List(renamed.Select(r => $"{r.Urd.Code} \"{r.Urd.Name}\" ↔ \"{r.Srs.Name}\""), 5)}");
        }

        if (strange.Count > 0)
        {
            parts.Add($"tác nhân không có trong URD: {Ev.List(strange)}");
        }

        return RuleOutcome.Fail(string.Join("; ", parts), findings.Take(10).Select(f => new Evidence(f.Evidence.Location, f.Evidence.Quote, true, Inputs.Srs)).ToList(),
            findings, "Thống nhất tên chức năng và tác nhân với URD", EvidenceGrade.A);
    }

    private static HashSet<string> Actors(DocModel doc, string[] headers)
    {
        var set = new HashSet<string>();
        foreach (var t in doc.Tables)
        {
            var col = Recognizers.Column(t, headers);
            if (col < 0)
            {
                continue;
            }

            foreach (var row in t.Grid.Skip(1).Where(r => col < r.Count))
            {
                foreach (var a in row[col].Split([" / ", ",", ";", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (a.Length is > 1 and < 60 && TextNorm.WordCount(a) <= 6)
                    {
                        set.Add(TextNorm.Clean(a));
                    }
                }
            }
        }

        return set;
    }
}

[Criterion("SRS-D10")]
public sealed class ChangeMarkers : ICriterion
{
    private static readonly string[] Markers = ["them moi", "sua doi", "giu nguyen", "loai bo", "bo sung moi", "cap nhat"];

    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (Units.NoUnits(c, "SRS-D10", out var units) is { } none)
        {
            return none;
        }

        bool Marked(FunctionUnit u) =>
            Markers.Any(TextNorm.Fold(u.Section.Title).Contains)
            || c.Srs.Blocks.Skip(u.Section.HeadingBlock + 1).Take(3).OfType<Paragraph>().Any(p => Markers.Any(TextNorm.Fold(p.Text).Contains))
            || c.Srs.Tables.Any(t => Recognizers.HeaderHas(t, ["Trạng thái", "Thay đổi", "Loại thay đổi"]) && t.Grid.Any(r => r.Any(x => TextNorm.Fold(x).Contains(TextNorm.Fold(u.Section.Title)))));
        var unmarked = units.Where(u => !Marked(u)).ToList();
        if (unmarked.Count == 0)
        {
            return RuleOutcome.Pass($"{units.Count} chức năng đều đánh dấu Thêm mới / Sửa đổi / Giữ nguyên / Loại bỏ");
        }

        if (unmarked.Count == units.Count)
        {
            return Units.FailUnits("SRS-D10", "không đánh dấu Thêm mới / Sửa đổi / Giữ nguyên / Loại bỏ", c, unmarked, units.Count,
                "Đánh dấu trạng thái thay đổi của từng chức năng so với phiên bản trước");
        }

        return RuleOutcome.AskAi($"{unmarked.Count}/{units.Count} chức năng không thấy nhãn thay đổi",
            Ev.List(unmarked.Select(u => u.Section.Label), 40), unmarked.Take(5).Select(u => Units.At(c, u, u.Section.Label)).ToList());
    }
}

[Criterion("SRS-D11")]
public sealed class VersionChangeRule : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var current = Recognizers.NormalizeVersion(Recognizers.Cover(c.Srs).Version?.Value ?? "");
        var previous = c.SrsPrevious is null ? Recognizers.NormalizeVersion(c.Option("phien-ban-truoc"))
            : Recognizers.NormalizeVersion(Recognizers.Cover(c.SrsPrevious).Version?.Value ?? "");
        if (previous.Length == 0)
        {
            return RuleOutcome.Missing1(Inputs.SrsPrevious, "SRS phiên bản trước", "Cần SRS phiên bản trước để xác định mức thay đổi x/y/z");
        }

        if (current.Length == 0)
        {
            return RuleOutcome.Human("Không đọc được phiên bản trên bìa SRS");
        }

        var ev = new List<Evidence> { Ev.At("Trang bìa, dòng Phiên bản", current), Ev.At("Trang bìa, dòng Phiên bản", previous, Inputs.SrsPrevious) };
        if (Recognizers.CompareVersion(current, previous) <= 0)
        {
            return RuleOutcome.Fail($"Phiên bản SRS ({current}) không lớn hơn phiên bản trước ({previous})", ev,
                [Ev.Finding("SRS-D11", "Phiên bản SRS chưa được nâng", ev[0], FindingLevel.Major, DeviationType.ChangeLevelMisdeclared, grade: EvidenceGrade.A)],
                grade: EvidenceGrade.A);
        }

        var level = Level(previous, current);
        var history = Recognizers.History(c.Srs);
        var last = history?.Rows.LastOrDefault();
        var content = last is null ? "" : string.Join(" | ", last.Cells.Values);
        return RuleOutcome.AskAi($"Phiên bản {previous} → {current}: mức thay đổi {level}",
            $"Mức thay đổi theo số phiên bản: {level} (x: không tương thích, y: tính năng mới/cải tiến logic, z: sửa lỗi)\n"
            + $"Phiên bản phần mềm khai: {c.Option("phien-ban-pm", "(không khai)")}\nDòng lịch sử thay đổi mới nhất: {content}", ev);
    }

    private static string Level(string a, string b)
    {
        var x = a.Split('.');
        var y = b.Split('.');
        return x.ElementAtOrDefault(0) != y.ElementAtOrDefault(0) ? "x" : x.ElementAtOrDefault(1) != y.ElementAtOrDefault(1) ? "y" : "z";
    }
}
