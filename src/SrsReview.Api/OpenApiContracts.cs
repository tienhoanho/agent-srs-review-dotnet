namespace SrsReview.Api;

/// <summary>Phản hồi kiểm tra tình trạng dịch vụ.</summary>
public sealed record HealthResponse(string Status);

/// <summary>
/// Phong bì yêu cầu JSON-RPC 2.0 gửi tới <c>/a2a</c> (yêu cầu header <c>X-API-Key</c>).
/// Endpoint hỗ trợ ba phương thức: <c>SendMessage</c> (giao task chấm SRS mới, <c>params.message</c> chứa
/// phần dữ liệu schema <c>ar.run.v1</c>), <c>GetTask</c> (đọc trạng thái, <c>params.id</c> là id task) và
/// <c>CancelTask</c> (huỷ task đang chạy, <c>params.id</c> là id task).
/// </summary>
public sealed record JsonRpcRequest
{
    /// <summary>Luôn là "2.0".</summary>
    public required string Jsonrpc { get; init; }

    /// <summary>Mã định danh do client sinh ra; agent trả lại nguyên vẹn trong phản hồi.</summary>
    public string? Id { get; init; }

    /// <summary>Tên phương thức: SendMessage, GetTask hoặc CancelTask.</summary>
    public required string Method { get; init; }

    /// <summary>Tham số theo từng phương thức; cấu trúc khác nhau tuỳ method (xem mô tả endpoint).</summary>
    public object? Params { get; init; }
}

/// <summary>Phong bì phản hồi JSON-RPC 2.0: thành công trả <c>result</c>, lỗi trả <c>error</c> (không bao giờ cả hai).</summary>
public sealed record JsonRpcResponse
{
    /// <summary>Luôn là "2.0".</summary>
    public required string Jsonrpc { get; init; }

    /// <summary>Id của yêu cầu tương ứng.</summary>
    public string? Id { get; init; }

    /// <summary>Có khi thành công: view của task (id, contextId, status) với SendMessage/GetTask/CancelTask.</summary>
    public object? Result { get; init; }

    /// <summary>Có khi lỗi.</summary>
    public JsonRpcError? Error { get; init; }
}

/// <summary>
/// Mã lỗi JSON-RPC: -32001 không có task, -32005 agent đang bận (đủ maxActiveTasks), -32700 lỗi parse JSON,
/// -32600 yêu cầu không hợp lệ, -32601 không hỗ trợ method, -32602 thiếu/sai tham số.
/// </summary>
public sealed record JsonRpcError(int Code, string Message);
