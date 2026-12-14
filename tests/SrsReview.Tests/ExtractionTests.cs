using SrsReview.Domain;
using SrsReview.Domain.Documents;
using SrsReview.Extraction;

namespace SrsReview.Tests;

public class ExtractionTests
{
    [Fact]
    public void Builds_heading_tree_and_tables()
    {
        var doc = Fixtures.Parse(new DocxBuilder().Front()
            .Heading(1, "TỔNG QUAN").Heading(2, "Mục đích").Para("Nội dung mục đích")
            .Heading(1, "NỘI DUNG").Table(["Mã yêu cầu", "Tên yêu cầu"], ["UR01", "Đăng nhập"]));

        Assert.Equal(["TỔNG QUAN", "Mục đích", "NỘI DUNG"], doc.Sections.Select(s => s.Title));
        Assert.Equal([1, 2, 1], doc.Sections.Select(s => s.Level));
        Assert.Equal("Nội dung mục đích", doc.TextOf(doc.Sections[1]));
        Assert.Equal(4, doc.Tables.Count());
        Assert.Equal(HeadingSource.Style, doc.Sections[0].Source);
    }

    [Fact]
    public void Rejects_non_zip_as_unsupported()
    {
        var e = Assert.Throws<AgentError>(() => new OoxmlDocumentParser().Parse("not a zip"u8.ToArray(), "x.docx"));
        Assert.Equal("unsupported_format", e.ErrorCode);
    }

    [Fact]
    public void Recognizes_cover_signers_and_history()
    {
        var doc = Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN"));
        var cover = Recognizers.Cover(doc);
        Assert.Equal("TEST-SRS-01", cover.Code?.Value);
        Assert.Equal("1.2", cover.Version?.Value);
        Assert.Equal("HỆ THỐNG THỬ NGHIỆM", cover.ProductName?.Value);
        Assert.Equal(4, Recognizers.Signers(doc)!.Rows.Count);
        Assert.Equal(2, Recognizers.History(doc)!.Rows.Count);
    }

    [Theory]
    [InlineData("v2.8", "2.8")]
    [InlineData("v.1.11.0", "1.11.0")]
    [InlineData("Phiên bản 1.0", "1.0")]
    public void Normalizes_versions(string raw, string expected) => Assert.Equal(expected, Recognizers.NormalizeVersion(raw));

    [Theory]
    [InlineData("UR.QTDV.01", true)]
    [InlineData("SMARTCA. / APP.01", true)]
    [InlineData("II.2.1", false)]
    [InlineData("YC_21", true)]
    public void Recognizes_requirement_codes(string cell, bool isCode) => Assert.Equal(isCode, Codes.IsCode(Codes.Normalize(cell)));

    [Fact]
    public void Name_similarity_rewards_containment() =>
        Assert.True(Similarity.Name("Tra cứu hồ sơ", "Chức năng tra cứu hồ sơ công dân") >= 0.85);
}
