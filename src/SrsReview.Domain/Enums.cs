using System.Text.Json.Serialization;

namespace SrsReview.Domain;

/// <summary>Kết luận một tiêu chí (ItemResult.verdict của hợp đồng A2A).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Verdict>))]
public enum Verdict
{
    [JsonStringEnumMemberName("pass")] Pass,
    [JsonStringEnumMemberName("fail")] Fail,
    [JsonStringEnumMemberName("na")] Na,
    [JsonStringEnumMemberName("needs_human")] NeedsHuman,
    [JsonStringEnumMemberName("not_evaluated")] NotEvaluated,
    [JsonStringEnumMemberName("not_reviewed")] NotReviewed,
}

/// <summary>Nguồn của kết luận.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ResultSource>))]
public enum ResultSource
{
    [JsonStringEnumMemberName("rule")] Rule,
    [JsonStringEnumMemberName("ai")] Ai,
    [JsonStringEnumMemberName("ai_cross_check")] AiCrossCheck,
    [JsonStringEnumMemberName("human_pending")] HumanPending,
}

/// <summary>Hạng căn cứ: A khớp nguyên văn mã; B tập trường, giá trị, nhãn; C tên gần nghĩa, gợi ý AI.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EvidenceGrade>))]
public enum EvidenceGrade
{
    A,
    B,
    C,
}

[JsonConverter(typeof(JsonStringEnumConverter<FindingLevel>))]
public enum FindingLevel
{
    [JsonStringEnumMemberName("major")] Major,
    [JsonStringEnumMemberName("minor")] Minor,
    [JsonStringEnumMemberName("info")] Info,
}

[JsonConverter(typeof(JsonStringEnumConverter<Direction>))]
public enum Direction
{
    [JsonStringEnumMemberName("doc_to_doc")] DocToDoc,
    [JsonStringEnumMemberName("version_change")] VersionChange,
}

[JsonConverter(typeof(JsonStringEnumConverter<DeviationType>))]
public enum DeviationType
{
    [JsonStringEnumMemberName("missing_document")] MissingDocument,
    [JsonStringEnumMemberName("value_mismatch")] ValueMismatch,
    [JsonStringEnumMemberName("needs_clarification")] NeedsClarification,
    [JsonStringEnumMemberName("change_level_misdeclared")] ChangeLevelMisdeclared,
    [JsonStringEnumMemberName("version_mismatch")] VersionMismatch,
    [JsonStringEnumMemberName("missing_in_later_document")] MissingInLaterDocument,
    [JsonStringEnumMemberName("extra_in_later_document")] ExtraInLaterDocument,
}

[JsonConverter(typeof(JsonStringEnumConverter<FixLocation>))]
public enum FixLocation
{
    [JsonStringEnumMemberName("current_document")] CurrentDocument,
    [JsonStringEnumMemberName("root_document")] RootDocument,
    [JsonStringEnumMemberName("project_confirm")] ProjectConfirm,
    [JsonStringEnumMemberName("supplement_input")] SupplementInput,
    [JsonStringEnumMemberName("between_documents")] BetweenDocuments,
    [JsonStringEnumMemberName("approver_confirm")] ApproverConfirm,
}

[JsonConverter(typeof(JsonStringEnumConverter<MatchStatus>))]
public enum MatchStatus
{
    [JsonStringEnumMemberName("matched")] Matched,
    [JsonStringEnumMemberName("matched_pending")] MatchedPending,
    [JsonStringEnumMemberName("not_matched")] NotMatched,
    [JsonStringEnumMemberName("conflict")] Conflict,
}

[JsonConverter(typeof(JsonStringEnumConverter<PairedBy>))]
public enum PairedBy
{
    [JsonStringEnumMemberName("rule")] Rule,
    [JsonStringEnumMemberName("ai")] Ai,
}

/// <summary>Cách chấm một tiêu chí trong plan: Luật, Luật + AI, Đối chiếu.</summary>
public enum CriterionGroup
{
    Rule,
    RuleAi,
    CrossCheck,
}

/// <summary>Mức độ trong checklist: Chính (lỗi chặn) hoặc Phụ.</summary>
public enum Severity
{
    Major,
    Minor,
}

/// <summary>Cột "Áp dụng": tất cả hoặc chỉ dự án nâng cấp.</summary>
public enum Applicability
{
    All,
    Upgrade,
}
