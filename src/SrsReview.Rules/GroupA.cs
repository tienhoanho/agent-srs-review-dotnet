using System.Text.RegularExpressions;
using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Rules;

[Criterion("SRS-A01")]
public sealed class TemplateStructure : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        if (c.Srs.Sections.Count == 0)
        {
            return RuleOutcome.Fail("Không nhận ra được tiêu đề chương mục nào (không dùng style Heading)", fix: "Dùng biểu mẫu SRS hiện hành và style Heading cho tiêu đề");
        }

        if (c.Srs.FindSection("PHÂN TÍCH YÊU CẦU NGƯỜI SỬ DỤNG", "MÔ TẢ SẢN PHẨM") is { } wrong)
        {
            return RuleOutcome.Fail("Tài liệu dùng cấu trúc của loại tài liệu khác",
                [Ev.At(c.Srs, wrong.HeadingBlock, wrong.Label)], grade: EvidenceGrade.A);
        }

        var required = c.Template.Headings.Where(h => h.Required).ToList();
        if (required.Count == 0)
        {
            return RuleOutcome.Human("Chưa cấu hình cây mục của biểu mẫu SRS hiện hành");
        }

        var titles = c.Srs.Sections.Select(s => TextNorm.Fold(s.Title)).ToList();
        var missing = required
            .Where(h => !new[] { h.Title }.Concat(h.Aliases).Select(TextNorm.Fold)
                .Any(t => titles.Any(x => x.Contains(t) || Similarity.Name(x, t) >= 0.85)))
            .ToList();
        if (missing.Count == 0)
        {
            return RuleOutcome.Pass($"Đủ {required.Count} mục bắt buộc của biểu mẫu", grade: EvidenceGrade.A);
        }

        var list = Ev.List(missing.Select(m => m.Title));
        if (missing.Count * 3 > required.Count)
        {
            return RuleOutcome.Fail($"Thiếu {missing.Count}/{required.Count} mục của biểu mẫu: {list}",
                fix: "Dựng lại tài liệu trên biểu mẫu SRS hiện hành");
        }

        return RuleOutcome.AskAi($"Không thấy {missing.Count} mục của biểu mẫu theo tên: {list}",
            "Mục biểu mẫu chưa thấy: " + list + "\n\nCây mục của tài liệu:\n" +
            Ev.Clip(string.Join("\n", c.Srs.Sections.Where(s => s.Level <= 3).Select(s => new string(' ', s.Level * 2) + s.Label))));
    }
}

[Criterion("SRS-A02")]
public sealed class CoverPage : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var cover = Recognizers.Cover(c.Srs);
        if (cover.Table is null && cover.DocumentTitle is null)
        {
            return RuleOutcome.Human("Không nhận ra trang bìa theo biểu mẫu (bảng Mã số / Phiên bản / Ngày hiệu lực)");
        }

        var fields = new (string Label, Located? Value)[]
        {
            ("Tên hệ thống/sản phẩm", cover.ProductName), ("Tên tài liệu", cover.DocumentTitle),
            ("Mã số", cover.Code), ("Phiên bản", cover.Version), ("Ngày hiệu lực", cover.EffectiveDate),
        };
        var empty = fields.Where(f => string.IsNullOrWhiteSpace(f.Value?.Value)).Select(f => f.Label).ToList();
        var evidence = fields.Where(f => f.Value is { Value.Length: > 0 })
            .Select(f => Ev.At(f.Value!.Location, $"{f.Label}: {f.Value.Value}")).ToList();
        if (empty.Count == 0)
        {
            return RuleOutcome.Pass("Trang bìa đủ tên hệ thống, tên tài liệu, mã số, phiên bản, ngày hiệu lực", evidence, EvidenceGrade.A);
        }

        var where = Ev.At("Trang bìa", string.Join(", ", empty));
        return RuleOutcome.Fail($"Trang bìa để trống: {string.Join(", ", empty)}", evidence,
            [Ev.Finding("SRS-A02", $"Trang bìa thiếu {string.Join(", ", empty)}", where, FindingLevel.Major, grade: EvidenceGrade.A)],
            "Điền đủ các trường trên trang bìa", EvidenceGrade.A);
    }
}

[Criterion("SRS-A03")]
public sealed class DocumentCode : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var code = Recognizers.Cover(c.Srs).Code;
        if (code is null || code.Value.Length == 0)
        {
            var where = Ev.At("Trang bìa, dòng Mã số", "Mã số: (trống)");
            return RuleOutcome.Fail("Mã số tài liệu để trống", [where],
                [Ev.Finding("SRS-A03", "Mã số tài liệu để trống", where, FindingLevel.Major, grade: EvidenceGrade.A)],
                "Ghi mã số tài liệu theo quy tắc đặt mã", EvidenceGrade.A);
        }

        var evidence = new List<Evidence> { Ev.At(code.Location, $"Mã số: {code.Value}") };
        foreach (var (doc, key) in new[] { (c.Urd, Inputs.Urd), (c.Prd, Inputs.Prd) })
        {
            if (doc is not null && Recognizers.Cover(doc).Code is { Value.Length: > 0 } other)
            {
                evidence.Add(Ev.At(other.Location, $"Mã số: {other.Value}", key));
            }
        }

        var pattern = c.Settings.DocumentCodePattern;
        if (pattern.Length == 0)
        {
            return RuleOutcome.Human("Đã có mã số; chưa cấu hình quy tắc đặt mã nên cần người đối chiếu quy tắc và tính thống nhất trong bộ", evidence);
        }

        var bad = evidence.Where(e => !Regex.IsMatch(e.Quote["Mã số: ".Length..], pattern)).ToList();
        return bad.Count == 0
            ? RuleOutcome.Pass("Mã số đúng quy tắc đặt mã", evidence, EvidenceGrade.A)
            : RuleOutcome.Fail($"Mã số không đúng quy tắc: {Ev.List(bad.Select(b => $"{b.DocRef}: {b.Quote}"))}", evidence,
                bad.Select(b => Ev.Finding("SRS-A03", $"Mã số sai quy tắc ({b.DocRef})", b)).ToList(), grade: EvidenceGrade.A);
    }
}

[Criterion("SRS-A04")]
public sealed partial class VersionConsistency : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var cover = Recognizers.Cover(c.Srs).Version;
        var history = Recognizers.History(c.Srs);
        var last = history?.Rows.LastOrDefault();
        var values = new List<(string Where, string Raw, string Version)>();
        if (cover is not null)
        {
            values.Add((cover.Location, cover.Value, Recognizers.NormalizeVersion(cover.Value)));
        }

        if (last is not null)
        {
            var v = last.Get(history!.Columns.FirstOrDefault(x => TextNorm.Fold(x).Contains("phien ban")) ?? "");
            values.Add(($"Lịch sử thay đổi, dòng {last.Row}", v, Recognizers.NormalizeVersion(v)));
        }

        var fileVersion = Recognizers.NormalizeVersion(FileVersion().Match(c.Srs.FileName).Value);
        if (fileVersion.Length > 0)
        {
            values.Add(("Tên tệp", c.Srs.FileName, fileVersion));
        }

        var evidence = values.Select(v => Ev.At(v.Where, v.Raw)).ToList();
        if (values.Count(v => v.Version.Length > 0) < 2)
        {
            return RuleOutcome.Fail("Không đọc được phiên bản ở đủ hai vị trí (trang bìa, dòng cuối Lịch sử thay đổi, tên tệp)", evidence,
                fix: "Ghi phiên bản trên trang bìa và trong bảng Lịch sử thay đổi");
        }

        var distinct = values.Where(v => v.Version.Length > 0).Select(v => v.Version).Distinct().ToList();
        var reference = values.First(x => x.Version.Length > 0).Version;
        var allSame = values.Where(v => v.Version.Length > 0).All(v => Recognizers.SameVersion(v.Version, reference));
        var softwareVersion = c.Option("phien-ban-pm");
        if (allSame && (softwareVersion.Length == 0 || Recognizers.SameVersion(Recognizers.NormalizeVersion(softwareVersion), reference)))
        {
            return RuleOutcome.Pass($"Phiên bản thống nhất: {reference}", evidence, EvidenceGrade.A);
        }

        var summary = string.Join("; ", values.Select(v => $"{v.Where}: {v.Version}"));
        if (softwareVersion.Length > 0)
        {
            summary += $"; phiên bản phần mềm khai: {softwareVersion}";
        }

        var finding = Ev.Finding("SRS-A04", "Phiên bản không thống nhất giữa bìa, lịch sử thay đổi và tên tệp",
            evidence[0], FindingLevel.Major, DeviationType.VersionMismatch, grade: EvidenceGrade.A,
            second: evidence.Count > 1 ? evidence[1] : null);
        return RuleOutcome.Fail($"Phiên bản không thống nhất ({distinct.Count} giá trị): {summary}", evidence, [finding],
            "Cập nhật phiên bản trên bìa, thêm dòng Lịch sử thay đổi cho phiên bản hiện tại và đặt tên tệp theo phiên bản", EvidenceGrade.A);
    }

    [GeneratedRegex(@"[vV]\.?\s?\d+(?:\.\d+)+")]
    private static partial Regex FileVersion();
}

[Criterion("SRS-A05")]
public sealed class SignTableComplete : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var sign = Recognizers.Signers(c.Srs);
        if (sign is null)
        {
            var where = Ev.At("Phần đầu tài liệu", "Không có bảng ký");
            return RuleOutcome.Fail("Không có bảng ký (Soạn thảo, Xem xét, Thẩm định, Phê chuẩn)", [where],
                [Ev.Finding("SRS-A05", "Thiếu bảng ký", where, FindingLevel.Major)], "Bổ sung bảng ký theo biểu mẫu");
        }

        var problems = new List<string>();
        foreach (var role in Recognizers.Roles)
        {
            var row = sign.Rows.FirstOrDefault(r => r.Role == role);
            if (row is null)
            {
                problems.Add($"thiếu dòng {role}");
                continue;
            }

            var empty = new[] { ("họ tên", row.Names.Count > 0), ("chức danh", row.Title.Length > 0), ("ngày", row.Date.Length > 0) }
                .Where(x => !x.Item2).Select(x => x.Item1).ToList();
            if (empty.Count > 0)
            {
                problems.Add($"{role} trống {string.Join(", ", empty)}");
            }
        }

        var evidence = sign.Rows.Select(r => Ev.At(c.Srs, sign.Table.Index,
            $"{r.Role} | {string.Join(" / ", r.Names)} | {r.Title} | {r.Date}")).ToList();
        if (problems.Count == 0)
        {
            return RuleOutcome.Pass("Bảng ký đủ 4 vai trò, đủ họ tên, chức danh, ngày", evidence, EvidenceGrade.A);
        }

        return RuleOutcome.Fail($"Bảng ký chưa đủ: {Ev.List(problems)}", evidence,
            [Ev.Finding("SRS-A05", $"Bảng ký chưa đủ: {Ev.List(problems, 4)}", Ev.At(c.Srs, sign.Table.Index, Ev.List(problems)), FindingLevel.Major, grade: EvidenceGrade.A)],
            "Điền đủ họ tên, chức danh, ngày cho cả 4 vai trò", EvidenceGrade.A);
    }
}

[Criterion("SRS-A06")]
public sealed class RoleSeparation : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var sign = Recognizers.Signers(c.Srs);
        if (sign is null)
        {
            return RuleOutcome.Human("Không có bảng ký để đối chiếu vai trò");
        }

        HashSet<string> Names(string role) => sign.Rows.Where(r => r.Role == role).SelectMany(r => r.Names).Select(TextNorm.Fold).ToHashSet();
        var problems = new List<string>();
        var findings = new List<Finding>();
        var where = Ev.At(c.Srs, sign.Table.Index, string.Join(" | ", sign.Rows.Select(r => $"{r.Role}: {string.Join(" / ", r.Names)}")));
        if (Names("Soạn thảo").Overlaps(Names("Xem xét")))
        {
            problems.Add("người soạn thảo đồng thời là người xem xét");
        }

        if (Names("Thẩm định").Overlaps(Names("Phê chuẩn")))
        {
            problems.Add("người thẩm định đồng thời là người phê chuẩn");
        }

        foreach (var p in problems)
        {
            findings.Add(Ev.Finding("SRS-A06", $"Không tách vai trò: {p}", where, FindingLevel.Major, grade: EvidenceGrade.A));
        }

        // chức danh của cùng một người giữa các tài liệu trong bộ
        foreach (var (doc, key) in new[] { (c.Urd, Inputs.Urd), (c.Prd, Inputs.Prd) })
        {
            if (doc is null || Recognizers.Signers(doc) is not { } other)
            {
                continue;
            }

            foreach (var a in sign.Rows)
            {
                foreach (var b in other.Rows.Where(b => b.Names.Select(TextNorm.Fold).Intersect(a.Names.Select(TextNorm.Fold)).Any()))
                {
                    if (a.Names.Count == 1 && b.Names.Count == 1 && a.Title.Length > 0 && b.Title.Length > 0
                        && TextNorm.Fold(a.Title) != TextNorm.Fold(b.Title))
                    {
                        var msg = $"{a.Names[0]}: chức danh '{a.Title}' (SRS) khác '{b.Title}' ({key.ToUpperInvariant()})";
                        problems.Add(msg);
                        findings.Add(Ev.Finding("SRS-A06", "Chức danh không thống nhất giữa các tài liệu", Ev.At(c.Srs, sign.Table.Index, $"{a.Role} | {a.Names[0]} | {a.Title}"),
                            FindingLevel.Minor, DeviationType.ValueMismatch, FixLocation.BetweenDocuments, grade: EvidenceGrade.A,
                            second: Ev.At(doc, other.Table.Index, $"{b.Role} | {b.Names[0]} | {b.Title}", key)));
                    }
                }
            }
        }

        if (problems.Count > 0)
        {
            return RuleOutcome.Fail(Ev.List(problems), [where], findings, "Phân công người xem xét, phê chuẩn khác người soạn thảo, thẩm định; thống nhất chức danh", EvidenceGrade.A);
        }

        return RuleOutcome.Pass("Vai trò được phân tách; chức danh thống nhất giữa các tài liệu đã nộp. Thẩm quyền phê duyệt (PdM / Ban CLSP) cần người xác nhận", [where]);
    }
}

[Criterion("SRS-A07")]
public sealed class SignDates : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var sign = Recognizers.Signers(c.Srs);
        if (sign is null)
        {
            return RuleOutcome.Human("Không có bảng ký để đối chiếu ngày");
        }

        var problems = new List<string>();
        var dates = new List<(string Role, DateOnly Date)>();
        foreach (var role in Recognizers.Roles)
        {
            var row = sign.Rows.FirstOrDefault(r => r.Role == role);
            if (row is null || row.Date.Length == 0)
            {
                problems.Add($"{role}: chưa ghi ngày");
                continue;
            }

            if (Recognizers.ParseDate(row.Date) is not { } d || !Regex.IsMatch(row.Date.Trim(), @"^\d{2}/\d{2}/\d{4}$"))
            {
                problems.Add($"{role}: '{row.Date}' không đúng dd/mm/yyyy");
                if (Recognizers.ParseDate(row.Date) is { } loose)
                {
                    dates.Add((role, loose));
                }

                continue;
            }

            dates.Add((role, d));
        }

        if (Recognizers.Cover(c.Srs).EffectiveDate is { Value.Length: > 0 } eff && Recognizers.ParseDate(eff.Value) is { } effective)
        {
            dates.Add(("Ngày hiệu lực", effective));
        }

        for (var i = 1; i < dates.Count; i++)
        {
            if (dates[i].Date < dates[i - 1].Date)
            {
                problems.Add($"{dates[i - 1].Role} ({dates[i - 1].Date:dd/MM/yyyy}) sau {dates[i].Role} ({dates[i].Date:dd/MM/yyyy})");
            }
        }

        var evidence = new List<Evidence> { Ev.At(c.Srs, sign.Table.Index, string.Join(" | ", sign.Rows.Select(r => $"{r.Role}: {r.Date}"))) };
        if (problems.Count == 0)
        {
            return RuleOutcome.Pass("Ngày ký đúng định dạng và theo đúng thứ tự Soạn thảo ≤ Xem xét ≤ Thẩm định ≤ Phê chuẩn ≤ Ngày hiệu lực", evidence, EvidenceGrade.A);
        }

        return RuleOutcome.Fail(Ev.List(problems), evidence,
            [Ev.Finding("SRS-A07", "Ngày trong bảng ký thiếu, sai định dạng hoặc sai thứ tự", evidence[0], FindingLevel.Major, grade: EvidenceGrade.A)],
            "Ghi ngày dd/mm/yyyy theo thứ tự soạn thảo, xem xét, thẩm định, phê chuẩn, không muộn hơn ngày hiệu lực", EvidenceGrade.A);
    }
}

[Criterion("SRS-A08")]
public sealed class ChangeHistory : ICriterion
{
    private static readonly string[] Generic = ["cap nhat phien ban", "cap nhat", "chinh sua", "sua doi", "update", "bo sung", "nang cap"];

    public RuleOutcome Evaluate(ReviewContext c)
    {
        var h = Recognizers.History(c.Srs);
        if (h is null)
        {
            var where = Ev.At("Phần đầu tài liệu", "Không có bảng Lịch sử thay đổi");
            return RuleOutcome.Fail("Không có bảng Lịch sử thay đổi", [where],
                [Ev.Finding("SRS-A08", "Thiếu bảng Lịch sử thay đổi", where, FindingLevel.Major)], "Bổ sung bảng Lịch sử thay đổi theo biểu mẫu");
        }

        var problems = new List<string>();
        if (h.Rows.Count == 0)
        {
            problems.Add("bảng không có dòng nào");
        }

        foreach (var r in h.Rows)
        {
            var empty = h.Columns.Where(col => col.Length > 0 && !TextNorm.Fold(col).StartsWith("stt", StringComparison.Ordinal) && r.Get(col).Length == 0).ToList();
            if (empty.Count > 0)
            {
                problems.Add($"dòng {r.Row} trống {string.Join(", ", empty)}");
            }

            var content = TextNorm.Fold(r.Cells.FirstOrDefault(kv => TextNorm.Fold(kv.Key).Contains("noi dung")).Value);
            if (r != h.Rows[0] && Generic.Contains(content.TrimEnd('.')))
            {
                problems.Add($"dòng {r.Row} ghi chung chung \"{content}\"");
            }
        }

        if (h.Rows.Count > 0)
        {
            var first = TextNorm.Fold(h.Rows[0].Cells.FirstOrDefault(kv => TextNorm.Fold(kv.Key).Contains("noi dung")).Value);
            if (!first.Contains("khoi tao") && !first.Contains("tao moi"))
            {
                problems.Add("phiên bản đầu không ghi \"Khởi tạo\"");
            }
        }

        var cover = Recognizers.NormalizeVersion(Recognizers.Cover(c.Srs).Version?.Value ?? "");
        var versionCol = h.Columns.FirstOrDefault(x => TextNorm.Fold(x).Contains("phien ban")) ?? "";
        if (cover.Length > 0 && !h.Rows.Any(r => Recognizers.SameVersion(Recognizers.NormalizeVersion(r.Get(versionCol)), cover)))
        {
            problems.Add($"không có dòng cho phiên bản hiện tại {cover}");
        }

        var evidence = h.Rows.TakeLast(3).Select(r => Ev.At(c.Srs, h.Table.Index, string.Join(" | ", r.Cells.Values))).ToList();
        if (problems.Count == 0)
        {
            return RuleOutcome.Pass($"Lịch sử thay đổi có {h.Rows.Count} phiên bản, ghi đủ cột và nội dung cụ thể", evidence, EvidenceGrade.A);
        }

        return RuleOutcome.Fail(Ev.List(problems), evidence,
            [Ev.Finding("SRS-A08", "Lịch sử thay đổi ghi chưa đủ", Ev.At(c.Srs, h.Table.Index, Ev.List(problems, 4)), FindingLevel.Major, grade: EvidenceGrade.A)],
            "Ghi đủ từng phiên bản: người thực hiện, người xem xét/phê duyệt, ngày hiệu lực, nội dung thay đổi cụ thể", EvidenceGrade.A);
    }
}

[Criterion("SRS-A09")]
public sealed partial class TableOfContents : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var toc = c.Srs.Paragraphs.Where(p => p.InToc && p.Text.Length > 0).ToList();
        if (toc.Count == 0)
        {
            var where = Ev.At("Phần đầu tài liệu", "Không có mục lục");
            return RuleOutcome.Fail("Không có mục lục tự động", [where], [Ev.Finding("SRS-A09", "Thiếu mục lục", where)], "Chèn mục lục tự động (References → Table of Contents)");
        }

        var entries = toc.Select(p => (Para: p, M: Entry().Match(TextNorm.Clean(p.Text)))).Where(x => x.M.Success)
            .Select(x => (x.Para, Title: TextNorm.Fold(x.M.Groups["title"].Value), Page: int.Parse(x.M.Groups["page"].Value))).ToList();
        var headings = c.Srs.Sections.Where(s => s.Source != HeadingSource.Pseudo && s.Level <= 3).ToList();
        var tocTitles = entries.Select(e => e.Title).ToHashSet();
        var notInToc = headings.Where(s => !tocTitles.Contains(TextNorm.Fold(s.Title))).ToList();
        var headingTitles = c.Srs.Sections.Select(s => TextNorm.Fold(s.Title)).ToHashSet();
        var stale = entries.Where(e => !headingTitles.Contains(e.Title)).ToList();
        var problems = new List<string>();
        if (notInToc.Count > 0)
        {
            problems.Add($"{notInToc.Count} tiêu đề không có trong mục lục: {Ev.List(notInToc.Select(s => s.Label), 5)}");
        }

        if (stale.Count > 0)
        {
            problems.Add($"{stale.Count} dòng mục lục không còn tiêu đề tương ứng: {Ev.List(stale.Select(s => s.Para.Text), 5)}");
        }

        var pages = entries.Select(e => e.Page).ToList();
        if (pages.Count > 5 && pages.Distinct().Count() == 1)
        {
            problems.Add($"mọi dòng mục lục cùng số trang {pages[0]}: mục lục chưa được cập nhật");
        }
        else if (pages.Zip(pages.Skip(1)).Count(p => p.Second < p.First) is var down and > 0)
        {
            problems.Add($"{down} chỗ số trang giảm dần trong mục lục");
        }

        var evidence = toc.Take(3).Select(p => Ev.At(c.Srs, p.Index, p.Text)).ToList();
        if (problems.Count == 0)
        {
            return RuleOutcome.Pass($"Mục lục ({entries.Count} dòng) khớp tiêu đề trong thân tài liệu; số trang tăng dần", evidence);
        }

        return RuleOutcome.Fail(Ev.List(problems), evidence,
            [Ev.Finding("SRS-A09", "Mục lục chưa cập nhật", evidence[0], grade: EvidenceGrade.A)],
            "Cập nhật lại mục lục (Update field → Update entire table)", EvidenceGrade.A);
    }

    [GeneratedRegex(@"^(?:[IVXLC]+|\d+)?(?:[.\d]+)?\.?\s*(?<title>.+?)\s+(?<page>\d+)$")]
    private static partial Regex Entry();
}

[Criterion("SRS-A10")]
public sealed class HeadingNumbering : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var problems = new List<string>();
        var findings = new List<Finding>();
        foreach (var p in c.Srs.Sections.Where(s => s.Source == HeadingSource.Pseudo))
        {
            problems.Add($"\"{p.Label}\" trông như tiêu đề nhưng không dùng style Heading");
            findings.Add(Ev.Finding("SRS-A10", "Tiêu đề không dùng style Heading", Ev.At(c.Srs, p.HeadingBlock, p.Label)));
        }

        // anh em cùng cha: số cuối liên tục, không trùng; tên không lặp
        var groups = c.Srs.Sections.Where(s => s.Number.Length > 0 && s.Source != HeadingSource.Pseudo)
            .GroupBy(s => (Parent: Parent(s.Number), s.Level));
        foreach (var g in groups)
        {
            var list = g.ToList();
            for (var i = 1; i < list.Count; i++)
            {
                var letters = list.All(x => LastPart(x.Number) is { Length: 1 } lp && char.IsLetter(lp[0]));
                var (a, b) = (Last(list[i - 1].Number, letters), Last(list[i].Number, letters));
                if (a is null || b is null)
                {
                    continue;
                }

                if (b == a)
                {
                    problems.Add($"trùng số {list[i].Number}");
                    findings.Add(Ev.Finding("SRS-A10", $"Trùng số mục {list[i].Number}", Ev.At(c.Srs, list[i].HeadingBlock, list[i].Label)));
                }
                else if (b != a + 1)
                {
                    problems.Add($"nhảy số từ {list[i - 1].Number} sang {list[i].Number}");
                    findings.Add(Ev.Finding("SRS-A10", $"Nhảy số mục sau {list[i - 1].Number}", Ev.At(c.Srs, list[i].HeadingBlock, list[i].Label)));
                }
            }

            foreach (var dup in list.Where(s => !SrsOutline.Markers.Any(m => TextNorm.Fold(s.Title).StartsWith(TextNorm.Fold(m), StringComparison.Ordinal)))
                         .GroupBy(s => TextNorm.Fold(s.Title)).Where(x => x.Count() > 1))
            {
                problems.Add($"tiêu đề lặp \"{dup.First().Title}\" ({dup.Count()} lần)");
                findings.Add(Ev.Finding("SRS-A10", "Tiêu đề lặp lại", Ev.At(c.Srs, dup.Skip(1).First().HeadingBlock, dup.First().Label)));
            }
        }

        if (problems.Count == 0)
        {
            return RuleOutcome.Pass($"{c.Srs.Sections.Count} mục đánh số liên tục, không trùng, không lặp tiêu đề", grade: EvidenceGrade.A);
        }

        return RuleOutcome.Fail($"{problems.Count} lỗi đánh số / tiêu đề: {Ev.List(problems)}",
            findings.Take(10).Select(f => new Evidence(f.Evidence.Location, f.Evidence.Quote, true, Inputs.Srs)).ToList(), findings.Take(30).ToList(),
            "Dùng style Heading và đánh số tự động; xoá tiêu đề lặp", EvidenceGrade.A);
    }

    private static string Parent(string number)
    {
        var t = number.TrimEnd('.');
        var i = t.LastIndexOf('.');
        return i < 0 ? "" : t[..i];
    }

    private static string LastPart(string number)
    {
        var t = number.TrimEnd('.', ')');
        return t[(t.LastIndexOf('.') + 1)..];
    }

    /// <summary>Số cuối của số mục. letters: nhóm anh em đánh chữ cái (A, B, C…) nên "C" là 3, không phải La Mã 100.</summary>
    public static int? Last(string number, bool letters = false)
    {
        var part = LastPart(number);
        if (int.TryParse(part, out var n))
        {
            return n;
        }

        if (letters && part.Length == 1 && char.IsLetter(part[0]))
        {
            return char.ToLowerInvariant(part[0]) - 'a' + 1;
        }

        var roman = new Dictionary<char, int> { ['I'] = 1, ['V'] = 5, ['X'] = 10, ['L'] = 50, ['C'] = 100 };
        if (part.Length > 0 && part.All(roman.ContainsKey))
        {
            var total = 0;
            for (var i = 0; i < part.Length; i++)
            {
                var v = roman[part[i]];
                total += i + 1 < part.Length && roman[part[i + 1]] > v ? -v : v;
            }

            return total;
        }

        return part.Length == 1 && char.IsLetter(part[0]) ? char.ToLowerInvariant(part[0]) - 'a' + 1 : null;
    }
}

[Criterion("SRS-A11")]
public sealed partial class FiguresAndTables : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var captions = c.Srs.Paragraphs.Where(p => !p.InToc)
            .SelectMany(p => Caption().Matches(p.Text).Select(m => (Para: p, Kind: TextNorm.Fold(m.Groups["kind"].Value), No: m.Groups["no"].Value)))
            .ToList();
        var problems = new List<string>();
        var findings = new List<Finding>();
        foreach (var kind in captions.GroupBy(x => x.Kind))
        {
            var seen = new HashSet<string>();
            foreach (var cap in kind)
            {
                if (!seen.Add(cap.No))
                {
                    problems.Add($"trùng số {cap.Kind} {cap.No}");
                    findings.Add(Ev.Finding("SRS-A11", $"Trùng số {cap.Kind} {cap.No}", Ev.At(c.Srs, cap.Para.Index, cap.Para.Text)));
                }
            }

            var flat = kind.Where(x => int.TryParse(x.No, out _)).Select(x => (x.Para, N: int.Parse(x.No))).ToList();
            for (var i = 1; i < flat.Count; i++)
            {
                if (flat[i].N != flat[i - 1].N + 1 && flat[i].N != flat[i - 1].N)
                {
                    problems.Add($"{kind.Key} {flat[i - 1].N} → {flat[i].N}");
                    findings.Add(Ev.Finding("SRS-A11", $"Số {kind.Key} không liên tục", Ev.At(c.Srs, flat[i].Para.Index, flat[i].Para.Text)));
                }
            }
        }

        var figures = c.Srs.Paragraphs.SelectMany(p => p.Drawings.Select(d => (p, d))).Where(x => Math.Min(x.d.WidthPx, x.d.HeightPx) >= 60).ToList();
        if (figures.Count > 3 && captions.All(x => !x.Kind.StartsWith("hinh", StringComparison.Ordinal)))
        {
            problems.Add($"{figures.Count} hình nhưng không có chú thích \"Hình n\"");
        }

        var small = figures.Where(x => Math.Min(x.d.WidthPx, x.d.HeightPx) < c.Settings.MinImagePx && x.d.WidthPx > 120).ToList();
        if (problems.Count > 0)
        {
            return RuleOutcome.Fail(Ev.List(problems),
                findings.Take(10).Select(f => new Evidence(f.Evidence.Location, f.Evidence.Quote, true, Inputs.Srs)).ToList(), findings.Take(30).ToList(),
                "Chèn chú thích bằng Insert Caption để Word tự đánh số; cập nhật mục lục hình", EvidenceGrade.A);
        }

        if (small.Count > 0)
        {
            return RuleOutcome.Human($"{small.Count} hình hiển thị nhỏ (cạnh ngắn < {c.Settings.MinImagePx}px), cần người xem có đọc được không",
                small.Take(10).Select(x => Ev.At(c.Srs, x.p.Index, $"Hình {x.d.WidthPx}×{x.d.HeightPx}px {x.d.Name}")).ToList());
        }

        return RuleOutcome.Pass($"{captions.Count} chú thích hình/bảng đánh số liên tục, không trùng; {figures.Count} hình đủ kích thước");
    }

    [GeneratedRegex(@"(?:^|\s)(?<kind>Hình|Bảng|Figure|Table)\s+(?<no>\d+(?:[.\-]\d+)*)\s*[:.\-–]", RegexOptions.IgnoreCase)]
    private static partial Regex Caption();
}

[Criterion("SRS-A12")]
public sealed partial class TemplateLeftovers : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var hits = new List<(int Block, string Quote, string Why)>();
        foreach (var p in c.Srs.Paragraphs.Where(p => !p.InToc && p.Text.Length > 0))
        {
            foreach (Match m in Angle().Matches(p.Text))
            {
                hits.Add((p.Index, m.Value, "nội dung hướng dẫn trong < >"));
            }

            foreach (Match m in Square().Matches(p.Text))
            {
                hits.Add((p.Index, m.Value, VersionLabel().IsMatch(m.Value) ? "nhãn phiên bản nội bộ" : "nội dung hướng dẫn trong [ ]"));
            }

            foreach (var phrase in c.Settings.TemplateLeftovers.Where(x => p.Text.Contains(x, StringComparison.OrdinalIgnoreCase)))
            {
                hits.Add((p.Index, phrase, "cụm chữ còn sót của biểu mẫu"));
            }

            if (p.ItalicRatio > 0.9 && p.Text.Length > 40 && !p.IsHeading && Guidance().IsMatch(TextNorm.Fold(p.Text)))
            {
                hits.Add((p.Index, p.Text, "đoạn chữ nghiêng hướng dẫn"));
            }
        }

        foreach (var t in c.Srs.Tables)
        {
            var empty = t.Grid.Skip(1).Count(r => r.All(x => x.Trim().Length == 0 || Regex.IsMatch(x.Trim(), @"^\d+\.?$")));
            if (empty > 0 && t.Grid.Count > 2)
            {
                hits.Add((t.Index, $"{empty} dòng trống", "dòng trống thừa trong bảng"));
            }
        }

        if (hits.Count == 0)
        {
            return RuleOutcome.Pass("Không còn nội dung hướng dẫn, nhãn phiên bản nội bộ hay dòng trống thừa", grade: EvidenceGrade.A);
        }

        var evidence = hits.Take(15).Select(h => Ev.At(c.Srs, h.Block, h.Quote)).ToList();
        var findings = hits.Take(40).Select(h => Ev.Finding("SRS-A12", $"Còn {h.Why}", Ev.At(c.Srs, h.Block, h.Quote), grade: EvidenceGrade.A)).ToList();
        return RuleOutcome.Fail($"{hits.Count} chỗ còn sót: {Ev.List(hits.GroupBy(h => h.Why).Select(g => $"{g.Key} ({g.Count()})"))}",
            evidence, findings, "Xoá nội dung hướng dẫn, nhãn phiên bản và dòng trống thừa", EvidenceGrade.A);
    }

    [GeneratedRegex(@"<\s*\p{L}[^<>]{0,80}>")]
    private static partial Regex Angle();

    [GeneratedRegex(@"\[[^\[\]]{1,80}\]")]
    private static partial Regex Square();

    [GeneratedRegex(@"^\[\s*v\d+(\.\d+)*\s*\]$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionLabel();

    [GeneratedRegex(@"\b(mo ta|ghi ro|liet ke|neu ro|trinh bay|huong dan|vi du)\b")]
    private static partial Regex Guidance();
}

[Criterion("SRS-A13")]
public sealed class CopiedContent : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var own = TextNorm.Fold(Recognizers.Cover(c.Srs).ProductName?.Value ?? "");
        var hits = new List<Evidence>();
        foreach (var name in c.Settings.OtherProductNames.Where(n => n.Length > 2 && !own.Contains(TextNorm.Fold(n))))
        {
            var pattern = new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(TextNorm.Fold(name))}(?![\p{{L}}\p{{N}}])");
            foreach (var p in c.Srs.Paragraphs.Where(p => !p.InToc && pattern.IsMatch(TextNorm.Fold(p.Text))).Take(5))
            {
                hits.Add(Ev.At(c.Srs, p.Index, p.Text));
            }
        }

        if (hits.Count > 0)
        {
            return RuleOutcome.Fail($"Có tên sản phẩm khác trong tài liệu ({hits.Count} chỗ)", hits,
                hits.Select(h => Ev.Finding("SRS-A13", "Còn nội dung của sản phẩm khác", h, FindingLevel.Major, grade: EvidenceGrade.A)).ToList(),
                "Thay nội dung sao chép bằng nội dung của sản phẩm này", EvidenceGrade.A);
        }

        var focus = new[] { SrsOutline.NonFunctionalChapter(c.Srs), c.Srs.FindSection("Mô hình hệ thống", "Mô hình công nghệ"), c.Srs.FindSection("Phát biểu bài toán") }
            .Where(s => s is not null).Select(s => $"## {s!.Label}\n{SrsOutline.Text(c.Srs, s)}");
        return RuleOutcome.AskAi("Không thấy tên sản phẩm khác trong danh mục cấu hình",
            $"Sản phẩm của tài liệu: {Recognizers.Cover(c.Srs).ProductName?.Value}\n\n{Ev.Clip(string.Join("\n\n", focus), 12000)}");
    }
}

[Criterion("SRS-A14")]
public sealed partial class SpellingAndTerms : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var hits = new List<(int Block, string Quote, string Why)>();
        foreach (var p in c.Srs.Paragraphs.Where(p => !p.InToc))
        {
            foreach (var code in Codes.Find(p.Text).Where(Codes.IsMalformed))
            {
                hits.Add((p.Index, code, "mã bị biến dạng"));
            }

            foreach (Match m in Percent().Matches(p.Text))
            {
                if (double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 100)
                {
                    hits.Add((p.Index, m.Value, "tỷ lệ phần trăm bất thường"));
                }
            }

            foreach (Match m in DoubleWord().Matches(p.Text))
            {
                hits.Add((p.Index, m.Value, "lặp từ"));
            }
        }

        foreach (var t in c.Srs.Tables)
        {
            foreach (var code in t.Grid.SelectMany(r => r).SelectMany(x => Codes.Find(x.Replace(" / ", ""))).Where(Codes.IsMalformed).Distinct())
            {
                hits.Add((t.Index, code, "mã bị biến dạng"));
            }
        }

        if (hits.Count > 0)
        {
            return RuleOutcome.Fail($"{hits.Count} lỗi: {Ev.List(hits.Select(h => $"{h.Why} \"{h.Quote}\""))}",
                hits.Take(15).Select(h => Ev.At(c.Srs, h.Block, h.Quote)).ToList(),
                hits.Take(30).Select(h => Ev.Finding("SRS-A14", $"Lỗi {h.Why}", Ev.At(c.Srs, h.Block, h.Quote), grade: EvidenceGrade.A)).ToList(),
                "Sửa mã, số liệu và chính tả", EvidenceGrade.A);
        }

        var sample = c.Srs.Paragraphs.Where(p => !p.InToc && !p.IsHeading && p.Text.Length > 60).Take(80).Select(p => $"[#{p.Index}] {p.Text}");
        return RuleOutcome.AskAi("Luật không thấy mã biến dạng, số bất thường hay lặp từ", Ev.Clip(string.Join("\n", sample), 12000));
    }

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s?%")]
    private static partial Regex Percent();

    [GeneratedRegex(@"\b(\p{L}{2,})\s+\1\b", RegexOptions.IgnoreCase)]
    private static partial Regex DoubleWord();
}

[Criterion("SRS-A15")]
public sealed class RelatedDocuments : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Tài liệu liên quan", "Tài liệu tham khảo");
        if (s is null)
        {
            var where = Ev.At("Chương Tổng quan", "Không có mục Tài liệu liên quan");
            return RuleOutcome.Fail("Không có mục Tài liệu liên quan", [where], [Ev.Finding("SRS-A15", "Thiếu mục Tài liệu liên quan", where, FindingLevel.Major)]);
        }

        var text = c.Srs.TextOf(s);
        var folded = TextNorm.Fold(text);
        var ev = Ev.At(c.Srs, s.HeadingBlock, Ev.Clip(text.Length > 0 ? text : s.Label, 400));
        if (TextNorm.WordCount(text) < 3 || folded.StartsWith("khong co", StringComparison.Ordinal))
        {
            return RuleOutcome.Fail("Mục Tài liệu liên quan để trống hoặc ghi \"Không có\"", [ev],
                [Ev.Finding("SRS-A15", "Mục Tài liệu liên quan để trống", ev, FindingLevel.Major, grade: EvidenceGrade.A)],
                "Liệt kê văn bản pháp lý, tài liệu chiến lược sản phẩm, URD/SRS liên quan kèm số hiệu/phiên bản", EvidenceGrade.A);
        }

        var cited = LegalCitations.Find(c.Srs).Where(x => x.Block < s.HeadingBlock || x.Block >= s.EndBlock)
            .Select(x => x.Number).Distinct().Where(n => !folded.Contains(TextNorm.Fold(n))).ToList();
        if (cited.Count > 0)
        {
            return RuleOutcome.Fail($"Văn bản được viện dẫn trong thân tài liệu nhưng không có trong Tài liệu liên quan: {Ev.List(cited)}", [ev],
                [Ev.Finding("SRS-A15", "Tài liệu liên quan thiếu văn bản căn cứ", ev, grade: EvidenceGrade.A)],
                "Bổ sung các văn bản căn cứ vào mục Tài liệu liên quan", EvidenceGrade.A);
        }

        return RuleOutcome.AskAi("Mục Tài liệu liên quan có nội dung", $"## {s.Label}\n{Ev.Clip(text, 8000)}", [ev]);
    }
}

[Criterion("SRS-A16")]
public sealed partial class Glossary : ICriterion
{
    private static readonly HashSet<string> Common = ["OK", "ID", "API", "PDF", "URL", "IT", "STT", "VNPT", "II", "III", "IV", "VI", "VII", "VIII", "IX", "XI", "XII", "TT", "QĐ", "NĐ", "CP", "QH"];

    public RuleOutcome Evaluate(ReviewContext c)
    {
        var s = c.Srs.FindSection("Giải thích từ ngữ", "thuật ngữ", "chữ viết tắt", "Định nghĩa");
        if (s is null)
        {
            var where = Ev.At("Chương Tổng quan", "Không có mục Giải thích từ ngữ và chữ viết tắt");
            return RuleOutcome.Fail("Không có bảng thuật ngữ và viết tắt", [where], [Ev.Finding("SRS-A16", "Thiếu bảng thuật ngữ", where)]);
        }

        var table = c.Srs.BlocksOf(s).OfType<Table>().FirstOrDefault();
        var terms = table is null ? [] : table.Grid.Skip(1)
            .Select(r => r.FirstOrDefault(x => x.Trim().Length > 0 && !Regex.IsMatch(x.Trim(), @"^\d+\.?$"))?.Trim() ?? "")
            .Where(t => t.Length > 0).ToList();
        if (terms.Count == 0)
        {
            var ev = Ev.At(c.Srs, s.HeadingBlock, s.Label);
            return RuleOutcome.Fail("Bảng thuật ngữ trống", [ev], [Ev.Finding("SRS-A16", "Bảng thuật ngữ trống", ev, grade: EvidenceGrade.A)], grade: EvidenceGrade.A);
        }

        var body = string.Join("\n", c.Srs.Blocks
            .Where(b => (b.Index < s.HeadingBlock || b.Index >= s.EndBlock) && b is not Paragraph { InToc: true })
            .Select(b => b switch { Paragraph p => p.Text, Table t => string.Join(" ", t.Grid.SelectMany(r => r)), _ => "" }));
        var unused = terms.Where(t => !body.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        var defined = terms.Select(t => t.ToUpperInvariant()).ToHashSet();
        var undefined = Acronym().Matches(body).Select(m => m.Value).Where(a => !Common.Contains(a) && !defined.Contains(a))
            .GroupBy(a => a).Where(g => g.Count() >= 3).Select(g => g.Key).ToList();
        var problems = new List<string>();
        if (unused.Count > 0)
        {
            problems.Add($"{unused.Count} thuật ngữ không dùng trong tài liệu: {Ev.List(unused, 8)}");
        }

        if (undefined.Count > 0)
        {
            problems.Add($"{undefined.Count} viết tắt dùng nhiều lần nhưng chưa giải thích: {Ev.List(undefined, 8)}");
        }

        var evidence = new List<Evidence> { Ev.At(c.Srs, table!.Index, Ev.List(terms, 15)) };
        if (problems.Count == 0)
        {
            return RuleOutcome.Pass($"{terms.Count} thuật ngữ đều được dùng; viết tắt thường gặp đã giải thích", evidence);
        }

        return RuleOutcome.Fail(Ev.List(problems, 2), evidence,
            [Ev.Finding("SRS-A16", "Bảng thuật ngữ chưa khớp nội dung", evidence[0])],
            "Bổ sung viết tắt còn thiếu, bỏ thuật ngữ không dùng");
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}])[A-ZĐ]{2,6}(?![\p{L}\p{N}])")]
    private static partial Regex Acronym();
}

[Criterion("SRS-A17")]
public sealed class LegalReferences : ICriterion
{
    public RuleOutcome Evaluate(ReviewContext c)
    {
        var cited = LegalCitations.Find(c.Srs).ToList();
        if (cited.Count == 0)
        {
            return RuleOutcome.NotApplicable("Tài liệu không viện dẫn văn bản pháp lý, tiêu chuẩn có số hiệu");
        }

        var expired = new List<(LegalCitations.Citation C, LegalDocument D)>();
        var unknown = new List<LegalCitations.Citation>();
        foreach (var x in cited.GroupBy(x => x.Number).Select(g => g.First()))
        {
            var d = c.Settings.LegalCatalog.FirstOrDefault(d => Regex.IsMatch(x.Number, d.Pattern, RegexOptions.IgnoreCase));
            if (d is null)
            {
                unknown.Add(x);
            }
            else if (!d.InForce)
            {
                expired.Add((x, d));
            }
        }

        if (expired.Count > 0)
        {
            var findings = expired.Select(e => Ev.Finding("SRS-A17", $"{e.D.Name} đã hết hiệu lực" + (e.D.ReplacedBy is null ? "" : $", thay bằng {e.D.ReplacedBy}"),
                Ev.At(c.Srs, e.C.Block, e.C.Quote), FindingLevel.Major, grade: EvidenceGrade.A)).ToList();
            return RuleOutcome.Fail($"Viện dẫn văn bản hết hiệu lực: {Ev.List(expired.Select(e => e.D.Name + (e.D.ReplacedBy is null ? "" : $" → {e.D.ReplacedBy}")))}",
                expired.Select(e => Ev.At(c.Srs, e.C.Block, e.C.Quote)).ToList(), findings,
                "Thay bằng văn bản đang có hiệu lực", EvidenceGrade.A);
        }

        if (unknown.Count > 0)
        {
            return RuleOutcome.Human($"{unknown.Count} văn bản chưa có trong danh mục pháp lý, cần người kiểm hiệu lực: {Ev.List(unknown.Select(u => u.Number))}",
                unknown.Take(10).Select(u => Ev.At(c.Srs, u.Block, u.Quote)).ToList());
        }

        return RuleOutcome.Pass($"{cited.Count} văn bản viện dẫn đều còn hiệu lực theo danh mục", cited.Take(10).Select(x => Ev.At(c.Srs, x.Block, x.Quote)).ToList());
    }
}

/// <summary>Số hiệu văn bản pháp lý: 51/2005/QH11, 13/2023/NĐ-CP, 20/2023/QH15, 1096/QĐ-…</summary>
internal static partial class LegalCitations
{
    public sealed record Citation(string Number, int Block, string Quote);

    public static IEnumerable<Citation> Find(DocModel doc)
    {
        foreach (var b in doc.Blocks)
        {
            var text = b switch
            {
                Paragraph { InToc: false } p => p.Text,
                Table t => string.Join(" | ", t.Grid.SelectMany(r => r)),
                _ => "",
            };
            foreach (Match m in Number().Matches(text))
            {
                var start = Math.Max(0, m.Index - 60);
                yield return new Citation(m.Value.Replace(" ", ""), b.Index, text.Substring(start, Math.Min(text.Length - start, 200)));
            }
        }
    }

    [GeneratedRegex(@"\b\d{1,4}\s?/\s?\d{4}\s?/\s?(?:QH\d{1,2}|NĐ-CP|ND-CP|TT-[A-ZĐ]+|QĐ-[A-ZĐ]+|QD-[A-Z]+|L-CTN|UBTVQH\d+)\b")]
    private static partial Regex Number();
}
