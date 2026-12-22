using System.Text.Json.Serialization;

namespace SrsReview.Domain;

/// <summary>Một trích dẫn của ItemResult.evidence[]: vị trí + nguyên văn đã che + máy đã kiểm có thật trong tài liệu.</summary>
public sealed record Evidence(
    [property: JsonPropertyName("location")] string Location,
    [property: JsonPropertyName("quote")] string Quote,
    [property: JsonPropertyName("citationValid")] bool CitationValid,
    [property: JsonPropertyName("docRef")] string? DocRef = null)
{
    public static Evidence At(string docRef, string location, string quote) =>
        new(Clip(location, 300), Clip(quote, 2000), true, Clip(docRef, 128));

    internal static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>ItemResult.needsHumanDetail: câu hỏi cho người duyệt, bắt buộc khi verdict = needs_human.</summary>
public sealed record NeedsHumanDetail(
    [property: JsonPropertyName("decisionNeeded")] string DecisionNeeded,
    [property: JsonPropertyName("documentSays")] string DocumentSays,
    [property: JsonPropertyName("unclear")] string Unclear,
    [property: JsonPropertyName("suggestion")] string Suggestion);

public sealed record MissingInput(
    [property: JsonPropertyName("inputKey")] string InputKey,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("label")] string? Label = null);

/// <summary>ItemResult của hợp đồng A2A: kết luận một tiêu chí.</summary>
public sealed record ItemResult
{
    [JsonPropertyName("criterionCode")] public required string CriterionCode { get; init; }
    [JsonPropertyName("verdict")] public required Verdict Verdict { get; init; }
    [JsonPropertyName("source")] public required ResultSource Source { get; init; }
    [JsonPropertyName("confidence")] public required double Confidence { get; init; }
    [JsonPropertyName("evidence")] public IReadOnlyList<Evidence> Evidence { get; init; } = [];
    [JsonPropertyName("reason")] public required string Reason { get; init; }
    [JsonPropertyName("fixSuggestion")] public string? FixSuggestion { get; init; }
    [JsonPropertyName("opinions")] public IReadOnlyList<string>? Opinions { get; init; }
    [JsonPropertyName("redLight")] public bool RedLight { get; init; }
    [JsonPropertyName("model")] public string? Model { get; init; }
    [JsonPropertyName("agentVersion")] public required string AgentVersion { get; init; }
    [JsonPropertyName("criteriaSetVersion")] public required string CriteriaSetVersion { get; init; }
    [JsonPropertyName("promptVersion")] public string? PromptVersion { get; init; }
    [JsonPropertyName("evidenceGrade")] public EvidenceGrade? EvidenceGrade { get; init; }
    [JsonPropertyName("missingInputs")] public IReadOnlyList<MissingInput>? MissingInputs { get; init; }
    [JsonPropertyName("needsHumanDetail")] public NeedsHumanDetail? NeedsHumanDetail { get; init; }
}

public sealed record FindingEvidence(
    [property: JsonPropertyName("location")] string Location,
    [property: JsonPropertyName("quote")] string Quote,
    [property: JsonPropertyName("citationValid")] bool CitationValid,
    [property: JsonPropertyName("docRef")] string? DocRef = null);

/// <summary>Một trích dẫn của Finding.citations[] (result.schema.json): bằng chứng kèm phía và hạng căn cứ.</summary>
public sealed record Citation(
    [property: JsonPropertyName("side")] string Side,
    [property: JsonPropertyName("docRef")] string? DocRef,
    [property: JsonPropertyName("location")] string Location,
    [property: JsonPropertyName("quote")] string Quote,
    [property: JsonPropertyName("citationValid")] bool CitationValid,
    [property: JsonPropertyName("grade")] EvidenceGrade Grade)
{
    public static Citation Of(FindingEvidence e, EvidenceGrade grade) =>
        new("document", e.DocRef, e.Location, e.Quote, e.CitationValid, grade);
}

public sealed record FindingBasis(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("value")] string? Value = null);

/// <summary>Một phát hiện (ResultDocument.findings[]): lỗi cụ thể kèm vị trí, phục vụ sửa tài liệu.</summary>
public sealed record Finding
{
    [JsonPropertyName("fingerprint")] public required string Fingerprint { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("level")] public FindingLevel Level { get; init; } = FindingLevel.Minor;
    [JsonPropertyName("evidence")] public required FindingEvidence Evidence { get; init; }
    [JsonPropertyName("secondEvidence")] public FindingEvidence? SecondEvidence { get; init; }
    /// <summary>findings[].citations (tối đa 2): evidence và secondEvidence; đủ 2 khi matchStatus ∈ {matched, matched_pending, conflict}.</summary>
    [JsonPropertyName("citations")] public required IReadOnlyList<Citation> Citations { get; init; }
    [JsonPropertyName("docSection")] public string? DocSection { get; init; }
    [JsonPropertyName("action")] public string? Action { get; init; }
    [JsonPropertyName("reason")] public string? Reason { get; init; }
    [JsonPropertyName("confidence")] public required double Confidence { get; init; }
    [JsonPropertyName("itemCode")] public string? ItemCode { get; init; }
    [JsonPropertyName("direction")] public Direction? Direction { get; init; }
    [JsonPropertyName("conclusion")] public Verdict? Conclusion { get; init; }
    /// <summary>Phân loại lệch nội bộ của luật; ra JSON qua <see cref="ContractDeviationType"/>.</summary>
    [JsonIgnore] public DeviationType? DeviationType { get; init; }

    /// <summary>findings[].deviationType theo enum 13 giá trị của a2a.schema.json (V1.4 §5.1, §3.5). Loại nội bộ
    /// đối chiếu hai tài liệu quy về giá trị hợp đồng: thiếu ở SRS → missing_document; lệch phiên bản → value_mismatch;
    /// SRS thừa chức năng không có ở URD → needs_clarification (bỏ khỏi SRS hay bổ sung vào URD cần làm rõ).</summary>
    [JsonPropertyName("deviationType")]
    public string? ContractDeviationType => DeviationType switch
    {
        Domain.DeviationType.MissingDocument or Domain.DeviationType.MissingInLaterDocument => "missing_document",
        Domain.DeviationType.ValueMismatch or Domain.DeviationType.VersionMismatch => "value_mismatch",
        Domain.DeviationType.NeedsClarification or Domain.DeviationType.ExtraInLaterDocument => "needs_clarification",
        Domain.DeviationType.ChangeLevelMisdeclared => "change_level_misdeclared",
        _ => null,
    };
    [JsonPropertyName("basis")] public FindingBasis? Basis { get; init; }
    [JsonPropertyName("evidenceGrade")] public EvidenceGrade? EvidenceGrade { get; init; }
    /// <summary>Chỉ cho phát hiện ghép cặp (có direction): hợp đồng bắt buộc khi direction ∈ {doc_to_code, code_to_doc,
    /// doc_to_doc}; matched / matched_pending / conflict phải kèm đúng 2 citations.</summary>
    [JsonPropertyName("matchStatus")] public MatchStatus? MatchStatus { get; init; }
    [JsonPropertyName("pairedBy")] public PairedBy? PairedBy { get; init; }
    [JsonPropertyName("fixLocation")] public FixLocation? FixLocation { get; init; }
}

/// <summary>Khe <c>result</c>: ResultDocument của hợp đồng A2A.</summary>
public sealed record ResultDocument
{
    [JsonPropertyName("jobId")] public required string JobId { get; init; }
    [JsonPropertyName("commandId")] public required string CommandId { get; init; }
    [JsonPropertyName("mode")] public required string Mode { get; init; }
    [JsonPropertyName("items")] public required IReadOnlyList<ItemResult> Items { get; init; }
    /// <summary>Không bắt buộc; null thì bỏ hẳn trường (nền tảng không hiện tab "Phát hiện").</summary>
    [JsonPropertyName("findings")] public IReadOnlyList<Finding>? Findings { get; init; }
    [JsonPropertyName("usage")] public required UsageDocument Usage { get; init; }
}
