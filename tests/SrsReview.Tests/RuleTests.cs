using SrsReview.Application;
using SrsReview.Domain;

namespace SrsReview.Tests;

public class RuleTests
{
    private static RuleOutcome Run(string code, ReviewContext c) => Fixtures.Registry[code].Evaluate(c);

    [Fact]
    public void Registry_matches_yaml_41_criteria()
    {
        Assert.Equal(41, Fixtures.Criteria.Items.Count);
        Assert.Equal(41, Fixtures.Registry.Count);
    }

    [Fact]
    public void A04_passes_when_cover_history_and_file_agree()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN")));
        Assert.Equal(Verdict.Pass, Run("SRS-A04", c).Verdict);
    }

    [Fact]
    public void A04_fails_when_history_is_stale()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front(historyVersion: "1.1").Heading(1, "TỔNG QUAN")));
        var o = Run("SRS-A04", c);
        Assert.Equal(Verdict.Fail, o.Verdict);
        Assert.Contains(o.Findings, f => f.DeviationType == DeviationType.VersionMismatch);
    }

    [Fact]
    public void A07_fails_when_approval_after_effective_date()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front(approveDate: "20/01/2026").Heading(1, "TỔNG QUAN")));
        Assert.Equal(Verdict.Fail, Run("SRS-A07", c).Verdict);
    }

    [Fact]
    public void A12_finds_template_leftovers()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN").Para("Hệ thống <Tên hệ thống> cho phép [v4.3] tra cứu")));
        var o = Run("SRS-A12", c);
        Assert.Equal(Verdict.Fail, o.Verdict);
        Assert.True(o.Findings.Count >= 2);
    }

    [Fact]
    public void A17_flags_superseded_law()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN").Para("Tuân thủ Luật Giao dịch điện tử số 51/2005/QH11")));
        var o = Run("SRS-A17", c);
        Assert.Equal(Verdict.Fail, o.Verdict);
        Assert.Contains("20/2023/QH15", o.Reason);
    }

    [Fact]
    public void D03_reports_missing_and_needs_urd()
    {
        var srs = Fixtures.Parse(new DocxBuilder().Front()
            .Heading(1, "NỘI DUNG").Heading(2, "ĐẶC TẢ YÊU CẦU CHỨC NĂNG HỆ THỐNG")
            .Heading(3, "Tra cứu hồ sơ").Para("Đáp ứng UR01: người dùng tra cứu hồ sơ theo mã."));
        var urd = Fixtures.Parse(new DocxBuilder().Heading(1, "YÊU CẦU CHỨC NĂNG")
            .Table(["STT", "Mã yêu cầu", "Tên yêu cầu"], ["1", "UR01", "Tra cứu hồ sơ"], ["2", "UR02", "Xuất báo cáo thống kê"]), "urd.docx");

        Assert.Equal(Verdict.NotReviewed, Run("SRS-D03", Fixtures.Context(srs)).Verdict);
        var o = Run("SRS-D03", Fixtures.Context(srs, urd));
        Assert.Equal(Verdict.Fail, o.Verdict);
        Assert.Contains(o.Findings, f => f.DeviationType == DeviationType.MissingInLaterDocument && f.Title.Contains("UR02"));
        Assert.DoesNotContain(o.Findings, f => f.Title.Contains("UR01"));
    }

    [Fact]
    public void Upgrade_only_criteria_are_na_for_new_projects()
    {
        var def = Fixtures.Criteria["SRS-D10"];
        Assert.Equal(Applicability.Upgrade, def.Applies);
    }
}
