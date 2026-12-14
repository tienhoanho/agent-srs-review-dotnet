using System.Text.Json;
using SrsReview.Domain;
using SrsReview.Domain.Documents;

namespace SrsReview.Application;

/// <summary>Bước 2: tệp .docx → mô hình tài liệu.</summary>
public interface IDocumentParser
{
    DocModel Parse(byte[] data, string fileName);
}

/// <summary>E1 / E2: đọc tệp qua URL ký sẵn (kiểm sha256), ghi khe đầu ra.</summary>
public interface IObjectStore
{
    Task<byte[]> GetAsync(ObjectRef reference, CancellationToken ct);
    Task PutAsync(string url, byte[] data, string mediaType, CancellationToken ct);
}

public sealed record ObjectRef(string Url, string? Sha256, long? SizeBytes);

/// <summary>Một lời gọi LLM có structured output.</summary>
public sealed record LlmRequest(string System, string User, JsonElement Schema, int MaxTokens, string Purpose);

public sealed record LlmAnswer(JsonElement Json, UsageByModel Used);

/// <summary>
/// Phiên LLM của một lượt chạy: qua gateway (via = gateway) hoặc gọi thẳng nhà cung cấp (via = direct).
/// Lỗi ném <see cref="LlmException"/> kèm usage của các lần đã gọi.
/// </summary>
public interface ILlm
{
    string Model { get; }
    string Via { get; }
    Task<LlmAnswer> AskAsync(LlmRequest request, CancellationToken ct);
}

/// <summary>Phân loại lỗi LLM để quyết định dừng, thử theo mục hay báo lỗi lượt chạy.</summary>
public enum LlmErrorKind
{
    Unavailable,
    BadAnswer,
    TooLarge,
    Auth,
    CostCap,
    Quota,
    Dlp,
    LostSession,
}

public sealed class LlmException(LlmErrorKind kind, string code, string detail, UsageByModel? used) : Exception(detail)
{
    public LlmErrorKind Kind { get; } = kind;
    public string Code { get; } = code;
    public UsageByModel? Used { get; } = used;
}

/// <summary>Lệnh → phiên LLM; null khi lệnh không mang execution / directLlm (chỉ chấm bằng luật).</summary>
public interface ILlmFactory
{
    ILlm? ForTask(RunCommand command);
}

/// <summary>Callback tiến độ (P3 statusUpdate đang chạy). usage: usage cộng dồn tới lúc gửi.</summary>
public interface IProgressSink
{
    void Report(string milestone, string label, int? done = null, int? total = null, UsageDocument? usage = null);
}

/// <summary>Bước 6: dựng ma trận truy vết URD ↔ SRS.</summary>
public interface ITraceBuilder
{
    TraceMatrix Build(DocModel urd, DocModel srs);
}

/// <summary>Bước 5: hỏi AI cho các tiêu chí Luật + AI mà luật chưa kết luận được.</summary>
public interface IAiReviewer
{
    Task<IReadOnlyDictionary<string, ItemResult>> ReviewAsync(
        ReviewContext context,
        IReadOnlyList<PendingAi> pending,
        ILlm llm,
        Usage usage,
        IProgressSink progress,
        CancellationToken ct);
}

public sealed record PendingAi(CriterionDefinition Definition, RuleOutcome Rule);

/// <summary>Bước 7: các sản phẩm đầu ra ngoài khe result.</summary>
public interface IReportRenderer
{
    string Markdown(ReviewContext context, ResultDocument result);
    byte[] TraceGraphJson(ReviewContext context);
    byte[] ChecklistXlsx(ReviewContext context, ResultDocument result, byte[]? template);
}
