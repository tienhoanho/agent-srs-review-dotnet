using System.Text.Json.Serialization;

namespace SrsReview.Domain;

public sealed record UserAction
{
    [JsonPropertyName("kind")] public required string Kind { get; init; }
    [JsonPropertyName("actor")] public required string Actor { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("inputKey")] public string? InputKey { get; init; }
    [JsonPropertyName("detail")] public string? Detail { get; init; }
}

/// <summary>error.json (ar.error.v1).</summary>
public sealed record ErrorDocument
{
    [JsonPropertyName("schema")] public string Schema { get; init; } = "ar.error.v1";
    [JsonPropertyName("errorCode")] public required string ErrorCode { get; init; }
    [JsonPropertyName("messageCode")] public required string MessageCode { get; init; }
    [JsonPropertyName("stage")] public required string Stage { get; init; }
    [JsonPropertyName("retryable")] public bool Retryable { get; init; }
    [JsonPropertyName("deleteOriginal")] public bool DeleteOriginal { get; init; }
    [JsonPropertyName("detail")] public string? Detail { get; init; }
    [JsonPropertyName("userAction")] public UserAction? UserAction { get; init; }
    [JsonPropertyName("usage")] public UsageDocument? Usage { get; init; }
}

/// <summary>
/// Lỗi nghiệp vụ của agent, ánh xạ thẳng sang error.json. errorCode theo enum của hợp đồng
/// (input_invalid, invalid_command, parse_failed, unsupported_format, masking_failed, provider_unavailable,
/// provider_not_allowed, internal...).
/// </summary>
public sealed class AgentError(
    string errorCode,
    string messageCode,
    string stage,
    string detail,
    bool retryable = false,
    UserAction? userAction = null) : Exception(detail)
{
    public string ErrorCode { get; } = errorCode;
    public string MessageCode { get; } = messageCode;
    public string Stage { get; } = stage;
    public string Detail { get; } = detail.Length > 500 ? detail[..500] : detail;
    public bool Retryable { get; } = retryable;
    public UserAction? UserAction { get; } = userAction;

    public ErrorDocument ToDocument(Usage? usage) => new()
    {
        ErrorCode = ErrorCode,
        MessageCode = MessageCode,
        Stage = Stage,
        Retryable = Retryable,
        Detail = Detail,
        UserAction = UserAction,
        Usage = usage is { Any: true } ? usage.ToDocument() : null,
    };

    public static AgentError MissingInput(string key, string label) => new(
        "input_invalid", "INPUT-001", "read", $"Thiếu {label}",
        userAction: new UserAction
        {
            Kind = "replace_input", Actor = "runner", InputKey = key, Title = $"Tải {label}",
            Detail = $"Tải tệp {label} (.docx) rồi chạy lại",
        });

    public static AgentError Unsupported(string key, string format) => new(
        "unsupported_format", "AGT-101", "read", $"Định dạng {format} của {key} không hỗ trợ: chỉ nhận .docx",
        userAction: new UserAction
        {
            Kind = "replace_input", Actor = "runner", InputKey = key, Title = "Lưu lại dạng .docx",
            Detail = "Mở tệp bằng Word, chọn Lưu thành .docx (không dùng .doc hay PDF) rồi tải lại",
        });

    public static AgentError BadCommand(string detail) => new("invalid_command", "TASK-400", "score", detail);

    public static AgentError Internal(string detail, bool retryable = false, string stage = "score") =>
        new("internal", "AGT-001", stage, detail, retryable);

    /// <summary>Task bị huỷ (CancelTask / quá hạn) sau khi đã gọi AI: hợp đồng yêu cầu error.json kèm usage.</summary>
    public static AgentError Canceled() => new("internal", "AGT-001", "score", "Lượt chạy bị huỷ");

    public static AgentError NeedAiKey(string detail) => new(
        "invalid_command", "AGT-004", "score", detail,
        userAction: new UserAction
        {
            Kind = "contact_admin", Actor = "runner", Title = "Chọn kết nối AI có khoá API",
            Detail = "Agent này tự gọi mô hình AI bằng khoá API của kết nối AI bạn chọn. Chọn kết nối AI loại "
                     + "Anthropic API hoặc Claude CLI có lưu khoá rồi chạy lại.",
        });

    /// <summary>Gateway chặn nội dung gửi AI (DLP).</summary>
    public static AgentError Dlp() => new("masking_failed", "MASK-001", "score", "Gateway chặn: nội dung gửi AI còn thuật ngữ cấm");

    /// <summary>Mất phiên LLM của lượt chạy (LLMGW-001): nền tảng chạy lại được.</summary>
    public static AgentError LostSession() => new("internal", "AGT-001", "score", "Mất phiên LLM của lượt chạy", retryable: true);

    public static AgentError BadAiKey(string detail) => new(
        "provider_not_allowed", "AGT-003", "score", detail,
        userAction: new UserAction
        {
            Kind = "contact_admin", Actor = "runner", Title = "Kiểm tra khoá API của kết nối AI",
            Detail = "Nhà cung cấp AI từ chối khoá API của kết nối AI đã chọn. Cập nhật khoá ở Cấu hình AI rồi chạy lại.",
        });
}
