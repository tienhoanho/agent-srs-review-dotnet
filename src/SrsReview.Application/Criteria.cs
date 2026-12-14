using System.Reflection;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Application;

/// <summary>Một tiêu chí trong <c>config/criteria-srs.yaml</c> (cột của sheet SRS + hướng dẫn đề xuất + phần AI).</summary>
public sealed record CriterionDefinition
{
    public required string Code { get; init; }
    public required string Section { get; init; }
    public required string Title { get; init; }
    public string Guidance { get; init; } = "";
    public bool GuidanceProposed { get; init; }
    public required CriterionGroup Group { get; init; }
    public required Severity Severity { get; init; }
    public Applicability Applies { get; init; } = Applicability.All;
    /// <summary>Câu hỏi cho AI khi luật chưa kết luận (chỉ nhóm Luật + AI).</summary>
    public string? AiPrompt { get; init; }
}

/// <summary>Toàn bộ cấu hình tiêu chí và tham số luật.</summary>
public sealed record CriteriaSet
{
    public required string SetId { get; init; }
    public required string Version { get; init; }
    public string PromptVersion { get; init; } = "1";
    public required IReadOnlyList<CriterionDefinition> Items { get; init; }
    public RuleSettings Settings { get; init; } = new();

    public CriterionDefinition this[string code] => Items.First(i => i.Code == code);
}

/// <summary>Tham số của luật (ngưỡng, từ điển) — đổi trong YAML, không sửa code.</summary>
public sealed record RuleSettings
{
    /// <summary>Tên sản phẩm khác của đơn vị (A13: nội dung chép từ sản phẩm khác).</summary>
    public IReadOnlyList<string> OtherProductNames { get; init; } = [];
    /// <summary>Cụm còn sót của biểu mẫu (A12).</summary>
    public IReadOnlyList<string> TemplateLeftovers { get; init; } = ["Bổ sung sau", "TBD", "<Tên dự án>", "<Tên hệ thống>"];
    /// <summary>Số từ tối thiểu của một chức năng (D08).</summary>
    public int MinFunctionWords { get; init; } = 40;
    /// <summary>Cạnh ngắn tối thiểu của ảnh (px) để coi là rõ nét (A11).</summary>
    public int MinImagePx { get; init; } = 300;
    /// <summary>Regex quy tắc mã số tài liệu (A03); rỗng = chưa có quy định → Cần người kiểm tra.</summary>
    public string DocumentCodePattern { get; init; } = "";
    /// <summary>Ngưỡng điểm tên để coi là khớp (D03) và vùng cần người xác nhận.</summary>
    public double NameMatchAccept { get; init; } = 0.85;
    public double NameMatchReview { get; init; } = 0.6;
    /// <summary>Độ giống Đặc tả – URD coi là chép lại (E01).</summary>
    public double CopySimilarity { get; init; } = 0.9;
    /// <summary>Văn bản pháp lý đã biết trạng thái (A17).</summary>
    public IReadOnlyList<LegalDocument> LegalCatalog { get; init; } = [];
}

/// <summary>Một văn bản trong danh mục pháp lý: số hiệu, còn hiệu lực hay đã bị thay thế.</summary>
public sealed record LegalDocument(string Pattern, string Name, bool InForce, string? ReplacedBy = null, string? Note = null);

/// <summary>Cây mục của biểu mẫu SRS hiện hành (A01): mục bắt buộc và bí danh.</summary>
public sealed record TemplateProfile(IReadOnlyList<TemplateHeading> Headings)
{
    public static TemplateProfile Empty { get; } = new([]);
}

public sealed record TemplateHeading(string Title, int Level, bool Required, IReadOnlyList<string> Aliases);

/// <summary>
/// Kết quả của phần luật cho một tiêu chí. Verdict null = luật chưa kết luận: nhóm Luật + AI chuyển sang AI,
/// nhóm khác thành Cần người kiểm tra.
/// </summary>
public sealed record RuleOutcome
{
    public Verdict? Verdict { get; init; }
    public required string Reason { get; init; }
    public IReadOnlyList<Evidence> Evidence { get; init; } = [];
    public IReadOnlyList<Finding> Findings { get; init; } = [];
    public EvidenceGrade? Grade { get; init; }
    public double? Confidence { get; init; }
    public string? Fix { get; init; }
    public IReadOnlyList<MissingInput>? Missing { get; init; }
    /// <summary>Đoạn văn bản (đã cắt gọn) gửi AI khi luật chưa kết luận.</summary>
    public string? AiFocus { get; init; }

    public static RuleOutcome Pass(string reason, IReadOnlyList<Evidence>? ev = null, EvidenceGrade grade = EvidenceGrade.B) =>
        new() { Verdict = Domain.Verdict.Pass, Reason = reason, Evidence = ev ?? [], Grade = grade };

    public static RuleOutcome Fail(string reason, IReadOnlyList<Evidence>? ev = null, IReadOnlyList<Finding>? findings = null,
        string? fix = null, EvidenceGrade grade = EvidenceGrade.B) =>
        new() { Verdict = Domain.Verdict.Fail, Reason = reason, Evidence = ev ?? [], Findings = findings ?? [], Fix = fix, Grade = grade };

    public static RuleOutcome Human(string reason, IReadOnlyList<Evidence>? ev = null, IReadOnlyList<Finding>? findings = null) =>
        new() { Verdict = Domain.Verdict.NeedsHuman, Reason = reason, Evidence = ev ?? [], Findings = findings ?? [], Grade = EvidenceGrade.C };

    public static RuleOutcome NotApplicable(string reason) =>
        new() { Verdict = Domain.Verdict.Na, Reason = reason, Grade = EvidenceGrade.B };

    public static RuleOutcome Missing1(string key, string label, string reason) =>
        new()
        {
            Verdict = Domain.Verdict.NotReviewed, Reason = reason,
            Missing = [new MissingInput(key, reason, label)],
        };

    /// <summary>Luật chưa kết luận: chuyển cho AI cùng đoạn trọng tâm.</summary>
    public static RuleOutcome AskAi(string reason, string focus, IReadOnlyList<Evidence>? ev = null) =>
        new() { Verdict = null, Reason = reason, AiFocus = focus, Evidence = ev ?? [] };
}

/// <summary>Một tiêu chí hiện thực bằng luật. Đăng ký bằng <see cref="CriterionAttribute"/>.</summary>
public interface ICriterion
{
    RuleOutcome Evaluate(ReviewContext context);
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class CriterionAttribute(string code) : Attribute
{
    public string Code { get; } = code;
}

/// <summary>
/// Strategy + Registry: quét assembly lấy các lớp <see cref="ICriterion"/> có <see cref="CriterionAttribute"/>,
/// đối chiếu với YAML. Thiếu hoặc thừa tiêu chí thì báo lỗi ngay lúc khởi động.
/// </summary>
public sealed class CriterionRegistry
{
    private readonly Dictionary<string, ICriterion> _byCode;

    public CriterionRegistry(CriteriaSet set, params Assembly[] assemblies)
    {
        _byCode = assemblies.SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ICriterion).IsAssignableFrom(t))
            .Select(t => (Type: t, Attr: t.GetCustomAttribute<CriterionAttribute>()))
            .Where(x => x.Attr is not null)
            .ToDictionary(x => x.Attr!.Code, x => (ICriterion)Activator.CreateInstance(x.Type)!);
        var declared = set.Items.Select(i => i.Code).ToHashSet();
        var missing = declared.Except(_byCode.Keys).Order().ToList();
        var extra = _byCode.Keys.Except(declared).Order().ToList();
        if (missing.Count > 0 || extra.Count > 0)
        {
            throw new InvalidOperationException(
                $"Tiêu chí trong YAML và code không khớp. Thiếu code: [{string.Join(", ", missing)}]; thừa code: [{string.Join(", ", extra)}]");
        }

        Set = set;
    }

    public CriteriaSet Set { get; }

    public ICriterion this[string code] => _byCode[code];

    public int Count => _byCode.Count;
}

/// <summary>Ngữ cảnh một lượt thẩm định: tài liệu đã tách, tuỳ chọn, cấu hình, ma trận truy vết.</summary>
public sealed record ReviewContext
{
    public required DocModel Srs { get; init; }
    public DocModel? Urd { get; init; }
    public DocModel? Prd { get; init; }
    public DocModel? SrsPrevious { get; init; }
    public required CriteriaSet Criteria { get; init; }
    public TemplateProfile Template { get; init; } = TemplateProfile.Empty;
    public TraceMatrix? Trace { get; init; }
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();
    public DateOnly Today { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow);
    public required string AgentVersion { get; init; }

    public RuleSettings Settings => Criteria.Settings;

    /// <summary>Tuỳ chọn <c>loai-du-an</c>: moi | nang-cap.</summary>
    public bool IsUpgrade => Options.TryGetValue("loai-du-an", out var v) && v == "nang-cap" || SrsPrevious is not null;

    public string Option(string key, string fallback = "") => Options.TryGetValue(key, out var v) && v.Length > 0 ? v : fallback;
}
