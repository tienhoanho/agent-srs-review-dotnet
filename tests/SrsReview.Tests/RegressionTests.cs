using SrsReview.Domain;

namespace SrsReview.Tests;

/// <summary>Chạy trên tài liệu thật (không có trong git). Đặt SRS_SAMPLES_DIR trỏ tới thư mục chứa ioc_srs.docx, ioc_urd.docx, sca_srs.docx, sca_urd.docx.</summary>
public class RegressionTests
{
    private static readonly string Dir = Environment.GetEnvironmentVariable("SRS_SAMPLES_DIR") ?? "";

    [Fact]
    public void Ioc_known_defects_are_found()
    {
        Assert.SkipWhen(Dir.Length == 0, "Chưa đặt SRS_SAMPLES_DIR");
        var parser = new SrsReview.Extraction.OoxmlDocumentParser();
        var srs = parser.Parse(File.ReadAllBytes(Path.Combine(Dir, "ioc_srs.docx")), "VNPT_IOC_SRS_V2.8.docx");
        var urd = parser.Parse(File.ReadAllBytes(Path.Combine(Dir, "ioc_urd.docx")), "VNPT_IOC_URD_V2.8.docx");
        var c = Fixtures.Context(srs, urd);
        Assert.Equal(Verdict.Fail, Fixtures.Registry["SRS-A04"].Evaluate(c).Verdict); // bìa 2.8, lịch sử chỉ có 1.0
        Assert.Equal(Verdict.Fail, Fixtures.Registry["SRS-A09"].Evaluate(c).Verdict); // mục lục chưa cập nhật
    }

    [Fact]
    public void SmartCa_known_defects_are_found()
    {
        Assert.SkipWhen(Dir.Length == 0, "Chưa đặt SRS_SAMPLES_DIR");
        var parser = new SrsReview.Extraction.OoxmlDocumentParser();
        var srs = parser.Parse(File.ReadAllBytes(Path.Combine(Dir, "sca_srs.docx")), "02.VNPT_SMARTCA_v.1.11.0_SRS.docx");
        var urd = parser.Parse(File.ReadAllBytes(Path.Combine(Dir, "sca_urd.docx")), "01.VNPT_SMARTCA_v1.11.0_URD.docx");
        var c = Fixtures.Context(srs, urd);
        Assert.Equal(Verdict.Pass, Fixtures.Registry["SRS-A04"].Evaluate(c).Verdict);
        Assert.Equal(Verdict.Fail, Fixtures.Registry["SRS-A17"].Evaluate(c).Verdict); // Luật 51/2005 đã hết hiệu lực
        Assert.Equal(Verdict.Fail, Fixtures.Registry["SRS-A06"].Evaluate(c).Verdict); // chức danh khác URD
    }
}
