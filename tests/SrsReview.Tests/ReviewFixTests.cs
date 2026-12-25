using System.Text.Json;
using SrsReview.Ai;
using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Reporting;
using SrsReview.Rules;

namespace SrsReview.Tests;

/// <summary>Các lỗi tìm thấy khi code review.</summary>
public class ReviewFixTests
{
    [Fact]
    public void A10_reads_letter_headings_as_letters() => Assert.Equal(3, HeadingNumbering.Last("C.", letters: true));

    [Fact]
    public void D03_does_not_flag_trace_table_rows_as_extra()
    {
        var srs = Fixtures.Parse(new DocxBuilder().Front()
            .Heading(1, "NỘI DUNG").Heading(2, "ĐẶC TẢ YÊU CẦU CHỨC NĂNG HỆ THỐNG")
            .Heading(3, "Tra cứu hồ sơ").Para("Người dùng tra cứu hồ sơ theo mã hồ sơ.")
            .Table(["Mã UC", "Mã yêu cầu"], ["UC01", "UR01"]));
        var urd = Fixtures.Parse(new DocxBuilder().Heading(1, "YÊU CẦU CHỨC NĂNG")
            .Table(["STT", "Mã yêu cầu", "Tên yêu cầu"], ["1", "UR01", "Tra cứu hồ sơ"]), "urd.docx");
        var o = Fixtures.Registry["SRS-D03"].Evaluate(Fixtures.Context(srs, urd));
        Assert.DoesNotContain(o.Findings, f => f.DeviationType == DeviationType.ExtraInLaterDocument && f.Title.Contains("UR01"));
    }

    [Fact]
    public void Ai_quote_with_masked_email_is_valid()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN").Para("Liên hệ hotro@example.vn để hỗ trợ.")));
        var json = JsonDocument.Parse("""{"verdict":"fail","reason":"x","evidence":[{"location":"Tổng quan","quote":"Liên hệ [EMAIL] để hỗ trợ"}],"fixSuggestion":""}""").RootElement;
        var item = AiReviewer.Merge(c, new PendingAi(Fixtures.Criteria["SRS-C01"], RuleOutcome.AskAi("r", "f")), json,
            TextNorm.Fold(Masker.Mask(c.Srs.FullText)), "m");
        Assert.Equal(Verdict.Fail, item.Verdict);
    }

    [Fact]
    public void Ai_answer_with_wrong_types_does_not_throw()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN")));
        var json = JsonDocument.Parse("""{"verdict":1,"reason":null,"evidence":[1,"x"]}""").RootElement;
        var item = AiReviewer.Merge(c, new PendingAi(Fixtures.Criteria["SRS-C01"], RuleOutcome.AskAi("r", "f")), json, "", "m");
        Assert.Equal(Verdict.NeedsHuman, item.Verdict);
    }

    [Fact]
    public void Corrupt_checklist_template_falls_back_to_new_workbook()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN")));
        var result = new ResultDocument { JobId = "J", CommandId = "C", Mode = "review", Items = [], Usage = new Usage().ToDocument() };
        Assert.NotEmpty(new ReportRenderer().ChecklistXlsx(c, result, [1, 2, 3]));
    }

    [Fact]
    public void Report_tells_agent_remark_apart_from_wrong_quote()
    {
        var c = Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN")));
        var remark = ResultAssembler.EnsureEvidence(ResultAssembler.FromRule(Fixtures.Criteria["SRS-D08"], RuleOutcome.Pass("15 chức năng đều đủ nội dung", []), c));
        var wrong = remark with { CriterionCode = "SRS-C01", Evidence = [new Evidence("Mục I", "câu bịa", false, Inputs.Srs)] };
        var result = new ResultDocument { JobId = "J", CommandId = "C", Mode = "review", Items = [remark, wrong], Usage = new Usage().ToDocument() };

        var md = new ReportRenderer().Markdown(c, result);

        Assert.Contains("- Toàn tài liệu: nhận xét của agent, không phải trích dẫn", md);
        Assert.Contains("- Mục I: \"câu bịa\" (trích dẫn không khớp tài liệu)", md);
        Assert.Equal(1, md.Split("(trích dẫn không khớp tài liệu)").Length - 1);
    }
}
