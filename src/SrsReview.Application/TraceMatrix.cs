using SrsReview.Domain;

namespace SrsReview.Application;

public enum RequirementKind
{
    Functional,
    NonFunctional,
    Goal,
    Other,
}

/// <summary>Một yêu cầu tìm thấy trong tài liệu: mã (có thể rỗng), tên, vị trí, loại.</summary>
public sealed record RequirementRef(string Code, string Name, string Location, RequirementKind Kind, int BlockIndex, string Text = "")
{
    public string Key => Code.Length > 0 ? Code : $"#{BlockIndex}:{Name}";
}

public enum MatchMethod
{
    /// <summary>Mã xuất hiện nguyên văn (hạng A, EXTRACTED).</summary>
    ExactCode,
    /// <summary>Khớp theo tên (hạng B, INFERRED).</summary>
    Name,
    /// <summary>AI ghép (hạng C, INFERRED, chờ xác nhận).</summary>
    Ai,
}

public sealed record TraceLink(RequirementRef Urd, RequirementRef Srs, MatchMethod Method, double Score)
{
    public EvidenceGrade Grade => Method switch
    {
        MatchMethod.ExactCode => EvidenceGrade.A,
        MatchMethod.Name => EvidenceGrade.B,
        _ => EvidenceGrade.C,
    };
}

/// <summary>Ma trận truy vết URD ↔ SRS (bước 6), dùng cho C02, D02, D03, D09, E01–E03, F01 và truy-vet.graph.json.</summary>
public sealed record TraceMatrix
{
    public required IReadOnlyList<RequirementRef> UrdRequirements { get; init; }
    public required IReadOnlyList<RequirementRef> SrsRequirements { get; init; }
    public required IReadOnlyList<TraceLink> Links { get; init; }
    /// <summary>Cặp điểm tên nằm trong vùng cần người xác nhận.</summary>
    public IReadOnlyList<TraceLink> Pending { get; init; } = [];

    public IEnumerable<RequirementRef> MissingInSrs(RequirementKind kind) =>
        UrdRequirements.Where(u => u.Kind == kind && Links.All(l => l.Urd.Key != u.Key) && Pending.All(l => l.Urd.Key != u.Key));

    public IEnumerable<RequirementRef> ExtraInSrs(RequirementKind kind) =>
        SrsRequirements.Where(s => s.Kind == kind && s.Code.Length > 0
                                   && UrdRequirements.All(u => u.Code != s.Code)
                                   && Links.All(l => l.Srs.Key != s.Key && l.Urd.Code != s.Code)
                                   && Pending.All(l => l.Srs.Key != s.Key));
}
