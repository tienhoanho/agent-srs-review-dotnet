using System.Text.Json.Nodes;
using SrsReview.Infrastructure;

namespace SrsReview.Api;

/// <summary>Card A2A nạp từ YAML; params của extension Agent Review là khai báo agent.</summary>
public sealed class AgentCard
{
    public const string Extension = "urn:agent-review:review:v1";

    public AgentCard(JsonObject raw) => Raw = raw;

    public JsonObject Raw { get; }

    public static AgentCard Load(string path) => new(YamlConfig.Read(path) as JsonObject ?? throw new InvalidDataException($"{path}: không phải card"));

    public JsonObject Params => (JsonObject)((JsonArray)Raw["capabilities"]!["extensions"]!)
        .OfType<JsonObject>().First(e => e["uri"]?.ToString() == Extension)["params"]!;

    public string Code => Params["agentCode"]!.ToString();
    public string Version => Params["agentVersion"]!.ToString();
    public int MaxActiveTasks => (int)Params["limits"]!["maxActiveTasks"]!.GetValue<long>();
    public int MaxRequestBytes => (int)(Params["limits"]?["maxRequestBytes"]?.GetValue<long>() ?? 262144);

    public IReadOnlySet<string> Modes => Strings(Params["llmAccess"]?["modes"]) is { Count: > 0 } m ? m : new HashSet<string> { "gateway" };
    public IReadOnlySet<string> DirectProviders => Strings(Params["llmAccess"]?["direct"]?["providerTypes"]);
    public IReadOnlySet<string> SelfCredential => Strings(Params["llmAccess"]?["direct"]?["selfCredential"]);

    /// <summary>Điền khoá công khai cho llmAccess.direct; không có khoá thì bỏ chế độ direct (hoặc báo lỗi nếu chỉ có direct).</summary>
    public AgentCard WithLlmAccess(DirectKey? key, bool hasCli)
    {
        var card = new AgentCard((JsonObject)Raw.DeepClone());
        if (card.Params["llmAccess"] is not JsonObject access || !card.Modes.Contains("direct"))
        {
            return card;
        }

        if (key is not null)
        {
            var d = (JsonObject)access["direct"]!;
            var enc = (JsonObject)d["credentialEncryption"]!;
            enc["keyId"] = key.KeyId;
            enc["publicKeyJwk"] = new JsonObject { ["kty"] = "RSA", ["n"] = key.N, ["e"] = key.E, ["kid"] = key.KeyId };
            if (!hasCli)
            {
                d["providerTypes"] = new JsonArray(Strings(d["providerTypes"]).Where(p => p != "claude_cli").Select(p => (JsonNode?)p).ToArray());
            }

            return card;
        }

        if (!card.Modes.Contains("gateway") && !card.Modes.Contains("none"))
        {
            throw new InvalidOperationException("Card chỉ khai direct: cần AGENT_LLM_PRIVATE_KEY_FILE để mở khoá API nền tảng giao");
        }

        access["modes"] = new JsonArray(card.Modes.Where(m => m != "direct").Select(m => (JsonNode?)m).ToArray());
        access.Remove("direct");
        return card;
    }

    public JsonObject Render(string publicUrl)
    {
        var card = (JsonObject)Raw.DeepClone();
        foreach (var itf in (card["supportedInterfaces"] as JsonArray ?? []).OfType<JsonObject>())
        {
            itf["url"] = $"{publicUrl.TrimEnd('/')}/a2a";
        }

        return card;
    }

    private static HashSet<string> Strings(JsonNode? n) => (n as JsonArray ?? []).Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToHashSet();
}
