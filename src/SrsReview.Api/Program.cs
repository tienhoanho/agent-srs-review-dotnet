using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using SrsReview.Ai;
using SrsReview.Api;
using SrsReview.Application;
using SrsReview.CrossCheck;
using SrsReview.Domain;
using SrsReview.Extraction;
using SrsReview.Infrastructure;
using SrsReview.Reporting;
using SrsReview.Rules;

var builder = WebApplication.CreateBuilder(args);
var env = (string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;
var root = AppContext.BaseDirectory;
string Resolve(string p) => Path.IsPathRooted(p) ? p : Path.Combine(root, p);

var directKey = DirectKey.FromEnvironment();
var card = AgentCard.Load(Resolve(env("AGENT_CARD_FILE", "cards/agent-card-gateway.yaml")))
    .WithLlmAccess(directKey, ClaudeCliLlm.Find().Length > 0);
var criteria = YamlConfig.LoadCriteria(Resolve(env("CRITERIA_FILE", "config/criteria-srs.yaml")));
var template = YamlConfig.LoadTemplate(Resolve(env("TEMPLATE_FILE", "config/bieu-mau-srs.yaml")));
var registry = new CriterionRegistry(criteria, RulesAssembly.Value);
var settings = new ApiSettings(env("AGENT_PUBLIC_URL", "http://localhost:5080"), env("AR_API_KEY", ""), card.MaxRequestBytes,
    DevReviewAi: env("DEV_REVIEW_AI", "") == "1");

builder.Services.AddHttpClient("objects", c => c.Timeout = TimeSpan.FromSeconds(120));
builder.Services.AddHttpClient("llm", c => c.Timeout = TimeSpan.FromSeconds(double.Parse(env("AI_TIMEOUT_S", "960"))));
builder.Services.AddHttpClient("push", c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton(card);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(new TaskRegistry(card.MaxActiveTasks));
builder.Services.AddSingleton(sp => new PushNotifier(sp.GetRequiredService<IHttpClientFactory>().CreateClient("push")));
builder.Services.AddSingleton<DevObjectStore>(sp => new DevObjectStore(new PresignedObjectStore(sp.GetRequiredService<IHttpClientFactory>().CreateClient("objects"))));
builder.Services.AddSingleton<ILlmFactory>(sp => new LlmFactory(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("llm"),
    new LlmOptions
    {
        AllowedGatewayUrl = env("LLM_GATEWAY_URL", ""),
        MaxOutputTokens = int.Parse(env("AI_MAX_OUTPUT_TOKENS", "8192")),
        Timeout = TimeSpan.FromSeconds(double.Parse(env("AI_TIMEOUT_S", "960"))),
        Modes = card.Modes,
        DirectProviders = card.DirectProviders,
        SelfCredential = card.SelfCredential,
        Effort = env("AI_EFFORT", "high"),
    },
    directKey));
builder.Services.AddSingleton(sp => new ReviewSrs(
    sp.GetRequiredService<DevObjectStore>(),
    new OoxmlDocumentParser(),
    sp.GetRequiredService<ILlmFactory>(),
    new TraceBuilder(criteria.Settings),
    new AiReviewer(int.Parse(env("AI_MAX_PARALLEL", "4")), int.Parse(env("AI_MAX_INPUT_CHARS", "0"))),
    new ReportRenderer(),
    registry,
    template,
    card.Version,
    includeFindings: env("RESULT_FINDINGS", "0") == "1"));
builder.Services.AddSingleton<TaskRunner>();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info.Title = card.Code;
    doc.Info.Version = card.Version;
    doc.Info.Description = "Agent chấm SRS theo bộ tiêu chí cấu hình. Có hai nhóm endpoint: " +
        "REST (health, agent-card, dev/review) và JSON-RPC 2.0 qua một endpoint duy nhất /a2a " +
        "(SendMessage, GetTask, CancelTask theo chuẩn A2A).";
    doc.Servers = [new() { Url = settings.PublicUrl }];
    return Task.CompletedTask;
}));
if (Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT") is { Length: > 0 })
{
    Telemetry.RecordPrompts = env("TRACE_PROMPTS", "") == "1";
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(r => r.AddService(card.Code, serviceVersion: card.Version))
        .WithTracing(t => t.AddSource(Telemetry.SourceName)
            // probe gọi /health liên tục: bỏ để không đổ trace rác vào MLflow
            .AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
            .AddHttpClientInstrumentation(o =>
        {
            // không ghi URL ký sẵn (chứa chữ ký) vào span
            o.EnrichWithHttpRequestMessage = (activity, _) => activity.SetTag("url.full", null);
        }).AddOtlpExporter());
}

var app = builder.Build();
var devEndpointsOn = app.Environment.IsDevelopment() || env("DEV_ENDPOINTS", "") == "1";
// OPENAPI_ENDPOINTS=1 mở riêng /openapi + /scalar (chỉ tài liệu) mà không mở /dev/review
if (devEndpointsOn || env("OPENAPI_ENDPOINTS", "") == "1")
{
    app.MapOpenApi();
    app.MapScalarApiReference(o => o.WithTitle($"{card.Code} API"));
}

app.MapGet("/health", () => Results.Json(new HealthResponse("UP")))
    .WithName("GetHealth")
    .WithSummary("Kiểm tra tình trạng dịch vụ")
    .WithDescription("Trả về {\"status\":\"UP\"} khi dịch vụ đang chạy.")
    .WithTags("Hệ thống")
    .Produces<HealthResponse>(StatusCodes.Status200OK);
var rendered = card.Render(settings.PublicUrl);
app.MapGet("/.well-known/agent-card.json", () => Results.Text(rendered.ToJsonString(ReviewSrs.Json), "application/json", Encoding.UTF8))
    .WithName("GetAgentCard")
    .WithSummary("Agent Card (A2A)")
    .WithDescription("Mô tả agent theo chuẩn A2A: khả năng, giới hạn, URL của endpoint /a2a.")
    .WithTags("Hệ thống")
    .Produces(StatusCodes.Status200OK, contentType: "application/json");
app.MapPost("/a2a", (HttpRequest req, TaskRegistry tasks, TaskRunner runner, PushNotifier notifier) => A2aEndpoint.HandleAsync(req, settings, card, tasks, runner, notifier))
    .WithName("A2aJsonRpc")
    .WithSummary("JSON-RPC 2.0: SendMessage / GetTask / CancelTask")
    .WithDescription("Endpoint A2A duy nhất, nhận JSON-RPC 2.0 qua POST (yêu cầu header X-API-Key). " +
        "method=SendMessage giao task chấm SRS mới (params.message.parts chứa phần data schema ar.run.v1 " +
        "với agentCode/agentVersion khớp agent card); method=GetTask đọc trạng thái task theo params.id; " +
        "method=CancelTask huỷ task đang chạy theo params.id.")
    .WithTags("A2A (JSON-RPC)")
    .Accepts<JsonRpcRequest>("application/json")
    .Produces<JsonRpcResponse>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status401Unauthorized)
    .Produces(StatusCodes.Status413PayloadTooLarge);
if (devEndpointsOn)
{
    app.MapPost("/dev/review", DevEndpoint.ReviewAsync).DisableAntiforgery()
        .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(200L << 20))
        .WithName("DevReview")
        .WithSummary("Chấm SRS/URD trực tiếp (chỉ bật ở môi trường dev)")
        .WithDescription("Nhận multipart/form-data: trường file srs (bắt buộc), urd, prd, srs-truoc, bieu-mau; " +
            "trường text tuỳ chọn loai-du-an, phien-ban-pm, ai-model. Chạy bước 1–7 và trả thẳng result.json, không ghi khe. " +
            "Mặc định chỉ chấm theo luật; có ai-model (vd claude-sonnet-5-6) và agent bật DEV_REVIEW_AI=1 thì gọi thêm AI " +
            "qua Claude CLI của máy chạy agent (nội dung tài liệu được gửi tới model).")
        .WithTags("Dev")
        .Produces(StatusCodes.Status200OK, contentType: "application/json")
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
}

app.Run();

/// <param name="DevReviewAi">DEV_REVIEW_AI=1: cho /dev/review gọi AI bằng đăng nhập Claude CLI của máy. Endpoint không có khoá, nên mặc định tắt.</param>
public sealed record ApiSettings(string PublicUrl, string ApiKey, int MaxRequestBytes, bool DevReviewAi = false);

/// <summary>A2–A4: JSON-RPC SendMessage / GetTask / CancelTask; khoá X-API-Key so trong thời gian hằng.</summary>
public static class A2aEndpoint
{
    public const int TaskNotFound = -32001;
    public const int Busy = -32005;
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;

    public static async Task<IResult> HandleAsync(HttpRequest req, ApiSettings s, AgentCard card, TaskRegistry tasks, TaskRunner runner, PushNotifier notifier)
    {
        var given = Encoding.UTF8.GetBytes(req.Headers["X-API-Key"].ToString());
        var expected = Encoding.UTF8.GetBytes(s.ApiKey);
        if (expected.Length == 0 || !CryptographicOperations.FixedTimeEquals(given, expected))
        {
            return Error(null, TaskNotFound, "X-API-Key sai hoặc thiếu", 401);
        }

        if (req.ContentLength > s.MaxRequestBytes)
        {
            return Error(null, InvalidRequest, "Thân yêu cầu quá lớn", 413);
        }

        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int n;
        while ((n = await req.Body.ReadAsync(buf)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > s.MaxRequestBytes)
            {
                return Error(null, InvalidRequest, "Thân yêu cầu quá lớn", 413);
            }
        }

        JsonObject? rpc;
        try
        {
            rpc = JsonNode.Parse(ms.ToArray()) as JsonObject;
        }
        catch (JsonException)
        {
            return Error(null, ParseError, "Không phải JSON");
        }

        if (rpc is null)
        {
            return Error(null, InvalidRequest, "Yêu cầu JSON-RPC không hợp lệ");
        }

        var id = rpc["id"]?.DeepClone();
        var p = rpc["params"] as JsonObject ?? [];
        return rpc["method"]?.ToString() switch
        {
            "SendMessage" => Send(id, p, card, tasks, runner, notifier),
            "GetTask" => tasks.Get(p["id"]?.ToString() ?? "") is { } t ? Ok(id, t.View()) : Error(id, TaskNotFound, "Không có task"),
            "CancelTask" => Cancel(id, p, tasks),
            var m => Error(id, MethodNotFound, $"Không hỗ trợ {m}"),
        };
    }

    private static IResult Send(JsonNode? id, JsonObject p, AgentCard card, TaskRegistry tasks, TaskRunner runner, PushNotifier notifier)
    {
        var msg = p["message"] as JsonObject ?? [];
        var messageId = msg["messageId"]?.ToString() ?? "";
        if (messageId.Length > 0 && tasks.ByMessage(messageId) is { } seen)
        {
            return Ok(id, seen.View());
        }

        var run = (msg["parts"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(x => x["data"] as JsonObject).FirstOrDefault(d => d?["schema"]?.ToString() == "ar.run.v1");
        if (run is null || run["agentCode"]?.ToString() != card.Code || run["agentVersion"]?.ToString() != card.Version)
        {
            return Error(id, InvalidParams, "Thiếu ar.run.v1 hoặc sai agentCode / agentVersion");
        }

        var push = p["configuration"]?["pushNotificationConfig"] as JsonObject ?? [];
        var url = push["url"]?.ToString() ?? "";
        var token = push["authentication"]?["credentials"]?.ToString() ?? push["token"]?.ToString() ?? "";
        var command = new RunCommand((JsonObject)run.DeepClone());
        var (task, existing) = tasks.Admit(messageId, () => new A2aTask(command, url, token, notifier));
        if (task is null)
        {
            return Error(id, Busy, "Agent đang bận (đủ maxActiveTasks)");
        }

        if (!existing)
        {
            runner.Start(task);
        }

        return Ok(id, task.View());
    }

    private static IResult Cancel(JsonNode? id, JsonObject p, TaskRegistry tasks)
    {
        if (tasks.Get(p["id"]?.ToString() ?? "") is not { } t)
        {
            return Error(id, TaskNotFound, "Không có task");
        }

        t.CancelTask();
        return Ok(id, t.View());
    }

    private static IResult Ok(JsonNode? id, JsonObject result) =>
        Results.Text(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString(), "application/json", Encoding.UTF8);

    private static IResult Error(JsonNode? id, int code, string message, int status = 200) =>
        Results.Text(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString(),
            "application/json", Encoding.UTF8, status);
}

/// <summary>Kho đối tượng có thêm vùng nhớ "mem://" cho /dev/review (tải tệp trực tiếp, không cần URL ký sẵn).</summary>
public sealed class DevObjectStore(IObjectStore inner) : IObjectStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _mem = new();

    public string Add(byte[] data)
    {
        var url = $"mem://{Guid.NewGuid():N}";
        _mem[url] = data;
        return url;
    }

    public byte[]? Take(string url) => _mem.TryRemove(url, out var d) ? d : null;

    public Task<byte[]> GetAsync(ObjectRef reference, CancellationToken ct) =>
        reference.Url.StartsWith("mem://", StringComparison.Ordinal) && _mem.TryGetValue(reference.Url, out var d)
            ? Task.FromResult(d) : inner.GetAsync(reference, ct);

    public Task PutAsync(string url, byte[] data, string mediaType, CancellationToken ct)
    {
        if (url.StartsWith("mem://", StringComparison.Ordinal))
        {
            _mem[url] = data;
            return Task.CompletedTask;
        }

        return inner.PutAsync(url, data, mediaType, ct);
    }
}

/// <summary>/dev/review: chỉ bật ở môi trường dev. Nhận multipart (srs, urd, prd, srs-truoc, bieu-mau), trả result.json. Chỉ gọi AI khi có trường ai-model và DEV_REVIEW_AI=1.</summary>
public static partial class DevEndpoint
{
    public static async Task<IResult> ReviewAsync(HttpRequest req, ReviewSrs review, DevObjectStore store, ApiSettings settings, CancellationToken ct)
    {
        if (!req.HasFormContentType)
        {
            return Results.BadRequest(new { error = "Gửi multipart/form-data: srs (bắt buộc), urd, prd, srs-truoc, bieu-mau" });
        }

        var form = await req.ReadFormAsync(ct);
        ILlm? llm = null;
        if (form["ai-model"].ToString() is { Length: > 0 } model)
        {
            // báo lỗi thay vì lặng lẽ chấm bằng luật: eval phải biết chắc AI có chạy hay không
            if (!settings.DevReviewAi)
            {
                return Results.BadRequest(new { error = "Agent chưa bật gọi AI cho /dev/review (đặt DEV_REVIEW_AI=1)" });
            }

            if (!ModelName().IsMatch(model))
            {
                return Results.BadRequest(new { error = "ai-model không hợp lệ" });
            }

            var exe = ClaudeCliLlm.Find();
            if (exe.Length == 0)
            {
                return Results.BadRequest(new { error = "Máy chạy agent không có Claude CLI" });
            }

            llm = new ClaudeCliLlm(exe, model, "", "claude_cli", TimeSpan.FromSeconds(900));
        }

        var inputs = new JsonArray();
        foreach (var file in form.Files)
        {
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var url = store.Add(ms.ToArray());
            inputs.Add(new JsonObject
            {
                ["key"] = file.Name,
                ["files"] = new JsonArray(new JsonObject
                {
                    ["fileId"] = Guid.NewGuid().ToString(),
                    ["name"] = file.FileName,
                    ["format"] = Path.GetExtension(file.FileName).TrimStart('.').ToLowerInvariant(),
                    ["ref"] = new JsonObject { ["url"] = url },
                }),
            });
        }

        var options = new JsonObject();
        foreach (var (k, v) in form.Where(f => f.Key is "loai-du-an" or "phien-ban-pm"))
        {
            options[k] = v.ToString();
        }

        var cmd = new RunCommand(new JsonObject
        {
            ["schema"] = "ar.run.v1",
            ["correlation"] = new JsonObject { ["commandId"] = Guid.NewGuid().ToString(), ["jobId"] = "DEV", ["mode"] = "review" },
            ["inputs"] = inputs,
            ["options"] = options,
        });
        try
        {
            var (result, _) = await review.ReviewAsync(cmd, NullProgress.Instance, new Usage(), ct, llm);
            return Results.Text(JsonSerializer.Serialize(result, ReviewSrs.Json), "application/json", Encoding.UTF8);
        }
        catch (AgentError e)
        {
            return Results.Json(e.ToDocument(null), statusCode: 422);
        }
        finally
        {
            foreach (var url in inputs.Select(i => i!["files"]![0]!["ref"]!["url"]!.ToString()))
            {
                store.Take(url);
            }
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._\[\]-]{0,99}\z")]
    private static partial System.Text.RegularExpressions.Regex ModelName();
}

public sealed class NullProgress : IProgressSink
{
    public static readonly NullProgress Instance = new();

    public void Report(string milestone, string label, int? done = null, int? total = null, UsageDocument? usage = null)
    {
    }
}

public partial class Program;
