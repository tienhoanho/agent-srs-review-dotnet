using SrsReview.Application;
using SrsReview.Domain.Documents;
using SrsReview.Extraction;
using SrsReview.Infrastructure;
using SrsReview.Rules;

namespace SrsReview.Tests;

public static class Fixtures
{
    public static readonly CriteriaSet Criteria = YamlConfig.LoadCriteria(Path.Combine(AppContext.BaseDirectory, "config", "criteria-srs.yaml"));
    public static readonly TemplateProfile Template = YamlConfig.LoadTemplate(Path.Combine(AppContext.BaseDirectory, "config", "bieu-mau-srs.yaml"));
    public static readonly CriterionRegistry Registry = new(Criteria, RulesAssembly.Value);

    public static DocModel Parse(DocxBuilder b, string name = "VNPT_TEST_SRS_v1.2.docx") => new OoxmlDocumentParser().Parse(b.Build(), name);

    public static ReviewContext Context(DocModel srs, DocModel? urd = null, Dictionary<string, string>? options = null) => new()
    {
        Srs = srs,
        Urd = urd,
        Criteria = Criteria,
        Template = Template,
        Options = options ?? [],
        AgentVersion = "test",
        Trace = urd is null ? null : new SrsReview.CrossCheck.TraceBuilder(Criteria.Settings).Build(urd, srs),
    };

    /// <summary>Bìa + bảng ký + lịch sử thay đổi theo biểu mẫu.</summary>
    public static DocxBuilder Front(this DocxBuilder b, string version = "1.2", string historyVersion = "1.2", string approveDate = "05/01/2026") => b
        .Para("HỆ THỐNG THỬ NGHIỆM")
        .Para("ĐẶC TẢ YÊU CẦU PHẦN MỀM")
        .Table(["Mã số:", "TEST-SRS-01"], ["Phiên bản:", version], ["Ngày hiệu lực:", "10/01/2026"])
        .Table(["", "Họ và tên", "Chức danh", "Ngày, tháng", "Ký tên"],
            ["Soạn thảo", "Nguyễn Văn A", "BA", "01/01/2026", ""],
            ["Xem xét", "Trần Thị B", "PM", "02/01/2026", ""],
            ["Thẩm định", "Lê Văn C", "QA", "03/01/2026", ""],
            ["Phê chuẩn", "Phạm Văn D", "PdM", approveDate, ""])
        .Table(["STT", "Phiên bản", "Người thực hiện", "Người phê duyệt", "Ngày hiệu lực", "Nội dung thay đổi"],
            ["1", "1.0", "Nguyễn Văn A", "Phạm Văn D", "01/12/2025", "Khởi tạo"],
            ["2", historyVersion, "Nguyễn Văn A", "Phạm Văn D", "10/01/2026", "Bổ sung chức năng tra cứu hồ sơ"]);
}
