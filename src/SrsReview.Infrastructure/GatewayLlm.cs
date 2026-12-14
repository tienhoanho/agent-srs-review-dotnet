using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SrsReview.Application;
using SrsReview.Domain;

namespace SrsReview.Infrastructure;

/// <summary>
/// LLM gateway của nền tảng (hợp đồng llm-gateway/v1, wire vnpt_llm_v1): POST {gatewayUrl}/api/v1/messages với Bearer runToken,
/// trả ApiResponse chuẩn VNPT. Lỗi phân loại theo messageCode; 429 / 5xx / 529 thử lại theo Retry-After.
/// </summary>
public sealed class GatewayLlm(HttpClient http, string url, string runToken, string model, string providerType, int maxTokens, int retries) : ILlm
{
    private static readonly Dictionary<string, LlmErrorKind> Codes = new()
    {
        ["LLMGW-001"] = LlmErrorKind.LostSession,
        ["LLMGW-402"] = LlmErrorKind.CostCap,
        ["LLMGW-431"] = LlmErrorKind.Dlp,
        ["LLMGW-461"] = LlmErrorKind.Quota,
        ["LLMGW-400"] = LlmErrorKind.TooLarge,
        ["LLMGW-413"] = LlmErrorKind.TooLarge,
        ["LLMGW-471"] = LlmErrorKind.Auth,
    };

    private static readonly HashSet<int> Retry = [429, 500, 502, 503, 504, 529];

    public string Model => model;
    public string Via => "gateway";

    public async Task<LlmAnswer> AskAsync(LlmRequest request, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["maxTokens"] = Math.Min(request.MaxTokens, maxTokens),
            ["system"] = request.System,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = request.User }),
            }),
            ["outputSchema"] = JsonNode.Parse(request.Schema.GetRawText()),
            ["stream"] = false,
        }.ToJsonString();
        var fails = 0;
        var watch = Stopwatch.StartNew();
        LlmException Err(LlmErrorKind kind, string code, string detail = "") =>
            new(kind, code, detail, new UsageByModel { Model = model, Via = Via, ProviderType = providerType, FailedCalls = fails + 1, DurationMs = watch.ElapsedMilliseconds });

        for (var n = 0; n <= retries; n++)
        {
            HttpResponseMessage r;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/api/v1/messages") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", runToken);
                r = await http.SendAsync(req, ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (n == retries)
                {
                    throw Err(LlmErrorKind.Unavailable, "LLMGW-502", e.GetType().Name);
                }

                fails++;
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, n)), ct);
                continue;
            }

            using (r)
            {
                var text = await r.Content.ReadAsStringAsync(ct);
                JsonNode? env = null;
                try
                {
                    env = JsonNode.Parse(text);
                }
                catch (JsonException)
                {
                    // thân không phải JSON
                }

                var obj = env as JsonObject;
                var code = obj?["messageCode"] is JsonValue mc && mc.TryGetValue<string>(out var mcs) ? mcs : $"HTTP-{(int)r.StatusCode}";
                var message = obj?["message"]?.ToString() ?? "";
                if ((int)r.StatusCode == 200 && code == "API-00000")
                {
                    return Parse(obj?["data"] as JsonObject ?? [], fails, watch.ElapsedMilliseconds);
                }

                if (Codes.TryGetValue(code, out var kind))
                {
                    throw Err(kind, code, Clip(message));
                }

                if (Retry.Contains((int)r.StatusCode) && n < retries)
                {
                    fails++;
                    var wait = r.Headers.RetryAfter?.Delta?.TotalSeconds ?? Math.Pow(2, n);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(wait, 30)), ct);
                    continue;
                }

                throw Err(LlmErrorKind.Unavailable, code, Clip(message));
            }
        }

        throw Err(LlmErrorKind.Unavailable, "LLMGW-502");
    }

    private LlmAnswer Parse(JsonObject data, int fails, long ms)
    {
        var u = data["usage"] as JsonObject ?? [];
        long N(string k) => u[k] is JsonValue x && x.TryGetValue<long>(out var n) ? n : 0;
        var id = data["id"]?.ToString() ?? "";
        var used = new UsageByModel
        {
            Model = data["model"]?.ToString() ?? model,
            Via = Via,
            ProviderType = providerType,
            Calls = 1,
            FailedCalls = fails,
            InputTokens = N("inputTokens"),
            OutputTokens = N("outputTokens"),
            CacheReadTokens = N("cacheReadTokens"),
            CacheCreationTokens = N("cacheCreationTokens"),
            DurationMs = ms,
            RequestIds = id.Length > 0 ? [Clip(id)] : [],
        };
        var stop = data["stopReason"]?.ToString();
        if (stop is "refusal" or "max_tokens")
        {
            throw new LlmException(LlmErrorKind.BadAnswer, $"AI dừng: {stop}", $"AI dừng: {stop}", used);
        }

        var text = (data["content"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(b => b["type"]?.ToString() == "text")?["text"]?.ToString() ?? "";
        return new LlmAnswer(LlmJson.Parse(text, used), used);
    }

    private static string Clip(string s) => s.Length <= 200 ? s : s[..200];
}

internal static class LlmJson
{
    public static JsonElement Parse(string text, UsageByModel used)
    {
        var t = text.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            t = t.Trim('`').Trim();
            if (t.StartsWith("json", StringComparison.OrdinalIgnoreCase))
            {
                t = t[4..];
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(t);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new LlmException(LlmErrorKind.BadAnswer, "JSON", "câu trả lời của AI không phải JSON", used);
        }
    }
}
