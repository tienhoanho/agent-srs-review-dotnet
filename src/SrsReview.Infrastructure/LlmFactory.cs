using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using SrsReview.Application;
using SrsReview.Domain;

namespace SrsReview.Infrastructure;

public sealed record LlmOptions
{
    /// <summary>LLM_GATEWAY_URL: gateway duy nhất được nhận run token. Rỗng (dev) thì tin gatewayUrl của lệnh.</summary>
    public string AllowedGatewayUrl { get; init; } = "";
    public int MaxOutputTokens { get; init; } = 8192;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(300);
    public int Retries { get; init; } = 2;
    /// <summary>llmAccess.modes của card: gateway, direct, none.</summary>
    public IReadOnlySet<string> Modes { get; init; } = new HashSet<string> { "gateway", "direct" };
    public IReadOnlySet<string> DirectProviders { get; init; } = new HashSet<string> { "anthropic_api" };
    /// <summary>Loại kết nối AI cho phép dùng đăng nhập của agent khi không có khoá (claude_cli).</summary>
    public IReadOnlySet<string> SelfCredential { get; init; } = new HashSet<string>();
    public string Effort { get; init; } = "high";
}

/// <summary>
/// Lệnh → phiên LLM.
/// execution: chỉ chấp nhận gateway của nền tảng; run token không bao giờ đi tới địa chỉ khác.
/// directLlm: cần DirectKey; mở phong bì, gọi thẳng nhà cung cấp. Có cả hai thì từ chối (loại trừ nhau).
/// Không có gì: chấm bằng luật, các tiêu chí cần AI thành Cần người kiểm tra.
/// </summary>
public sealed class LlmFactory(HttpClient http, LlmOptions options, DirectKey? key, TimeProvider? clock = null) : ILlmFactory
{
    public const string Wire = "vnpt_llm_v1";

    public ILlm? ForTask(RunCommand command)
    {
        var execution = command.Execution;
        var direct = command.DirectLlm;
        if (direct is not null && execution is not null)
        {
            throw AgentError.BadCommand("Lệnh có cả execution và directLlm");
        }

        if (direct is not null)
        {
            if (!options.Modes.Contains("direct"))
            {
                throw AgentError.BadCommand("Agent không khai chế độ gọi LLM trực tiếp (directLlm)");
            }

            return Direct(direct, command.Bind);
        }

        if (!options.Modes.Contains("gateway"))
        {
            if (execution is not null)
            {
                throw AgentError.BadCommand("Agent không dùng LLM gateway: lệnh không được mang execution");
            }

            if (options.Modes.Contains("direct") && !options.Modes.Contains("none"))
            {
                throw AgentError.NeedAiKey("Lệnh không có directLlm: nền tảng chưa giao khoá API / loại LLM của kết nối AI");
            }

            return null;
        }

        if (execution is null)
        {
            return null;
        }

        var url = Str(execution["gatewayUrl"]).TrimEnd('/');
        var token = Str(execution["runToken"]);
        var model = Str((execution["models"] as JsonObject)?["default"]);
        if (url.Length == 0 || token.Length == 0 || model.Length == 0)
        {
            return null;
        }

        if (Str(execution["wire"]) is { Length: > 0 } wire && wire != Wire)
        {
            throw AgentError.BadCommand("wire LLM không hỗ trợ");
        }

        if (options.AllowedGatewayUrl.Length > 0 && url != options.AllowedGatewayUrl.TrimEnd('/'))
        {
            throw AgentError.BadCommand("gatewayUrl không phải gateway của nền tảng");
        }

        return new GatewayLlm(http, url, token, model, Str(execution["providerType"]), options.MaxOutputTokens, options.Retries);
    }

    private ILlm Direct(JsonObject direct, IReadOnlyDictionary<string, string> bind)
    {
        if (key is null)
        {
            throw AgentError.BadCommand("Agent không bật chế độ gọi LLM trực tiếp (thiếu AGENT_LLM_PRIVATE_KEY_FILE)");
        }

        var provider = Str(direct["providerType"]);
        if (!options.DirectProviders.Contains(provider))
        {
            throw AgentError.NeedAiKey($"Loại kết nối AI {(provider.Length > 0 ? provider : "?")} agent không gọi trực tiếp được");
        }

        string token;
        if (direct["credential"] is JsonObject credential)
        {
            using var doc = JsonDocument.Parse(credential.ToJsonString());
            token = key.Open(doc.RootElement, bind, (clock ?? TimeProvider.System).GetUtcNow());
        }
        else if (options.SelfCredential.Contains(provider))
        {
            token = "";
        }
        else
        {
            throw AgentError.NeedAiKey("directLlm không có khoá API (kết nối AI không lưu khoá)");
        }

        var model = Str(direct["model"]);
        var allow = (direct["modelAllowlist"] as JsonArray ?? []).Select(Str).ToList();
        if (allow.Count > 0 && !allow.Contains(model))
        {
            throw AgentError.BadCommand($"model {(model.Length > 0 ? model : "?")} không thuộc kết nối AI");
        }

        var cap = direct["maxOutputTokens"] is JsonValue v && v.TryGetValue<int>(out var c) ? c : 0;
        var maxTokens = cap > 0 ? Math.Min(options.MaxOutputTokens, cap) : options.MaxOutputTokens;
        if (provider == "claude_cli")
        {
            var exe = ClaudeCliLlm.Find();
            if (exe.Length == 0)
            {
                throw AgentError.BadCommand("Agent không có Claude CLI");
            }

            return new ClaudeCliLlm(exe, model, token, provider, options.Timeout > TimeSpan.FromSeconds(900) ? options.Timeout : TimeSpan.FromSeconds(900));
        }

        if (token.Length == 0)
        {
            throw AgentError.NeedAiKey("directLlm không có khoá API");
        }

        return new AnthropicLlm(token, Str(direct["baseUrl"]).TrimEnd('/'), model, provider, maxTokens, options.Retries, options.Timeout, options.Effort);
    }

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}
