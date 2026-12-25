using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using SrsReview.Application;
using SrsReview.Infrastructure;

namespace SrsReview.Api.Tests;

/// <summary>A1 agent card theo hợp đồng (vi-du-api-curl.md §A1, a2a.schema.json#AgentCard). Kiểm schema khi đặt
/// A2A_SCHEMA_PATH (tệp hợp đồng không nằm trong git); các ca nhất quán luôn chạy.</summary>
public class AgentCardContractTests
{
    public static TheoryData<string> Cards() => ["agent-card-direct.yaml", "agent-card-gateway.yaml", "agent-card-rule.yaml"];

    private static readonly Lazy<DirectKey> Key = new(() =>
    {
        using var rsa = RSA.Create(3072);
        return new DirectKey(rsa.ExportPkcs8PrivateKeyPem());
    });

    private static JsonObject Rendered(string file) =>
        AgentCard.Load(Path.Combine(AppContext.BaseDirectory, "cards", file)).WithLlmAccess(Key.Value, hasCli: false).Render("https://agent.example");

    private static JsonObject Params(JsonObject card) => (JsonObject)card["capabilities"]!["extensions"]!.AsArray()
        .OfType<JsonObject>().Single(e => e["uri"]?.ToString() == AgentCard.Extension)["params"]!;

    [Theory]
    [MemberData(nameof(Cards))]
    public void Card_conforms_to_schema(string file)
    {
        var path = Environment.GetEnvironmentVariable("A2A_SCHEMA_PATH") ?? "";
        Assert.SkipWhen(path.Length == 0, "Chưa đặt A2A_SCHEMA_PATH");
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        var contract = JsonSchema.FromFile(path, options);
        var schema = JsonSchema.FromText($$"""{"$ref":"{{contract.BaseUri}}#/$defs/AgentCard"}""", options);
        var r = schema.Evaluate(JsonDocument.Parse(Rendered(file).ToJsonString()).RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        var errors = (r.Details ?? []).Where(d => d.Errors is { Count: > 0 }).SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"));
        Assert.True(r.IsValid, $"{file} sai hợp đồng AgentCard:\n" + string.Join("\n", errors));
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public void Card_is_consistent_with_the_agent(string file)
    {
        var card = Rendered(file);
        var p = Params(card);
        var decl = p["declaration"]!;

        // một phiên bản: version của card A2A = agentVersion của extension = declaration.agentVersion
        Assert.Equal(p["agentVersion"]!.ToString(), card["version"]!.ToString());
        Assert.Equal(p["agentVersion"]!.ToString(), decl["agentVersion"]!.ToString());
        Assert.Equal(p["agentCode"]!.ToString(), decl["agentCode"]!.ToString());

        Assert.Equal("https://agent.example/a2a", card["supportedInterfaces"]![0]!["url"]!.ToString());
        Assert.True(card["capabilities"]!["pushNotifications"]!.GetValue<bool>()); // bắt buộc: kết quả về bằng P3

        // mọi khoá đầu vào agent đọc / nêu trong missingInputs đều đã khai báo (NREV-001)
        var inputs = decl["inputs"]!.AsArray().Select(i => i!["key"]!.ToString()).ToHashSet();
        Assert.Subset(inputs, new HashSet<string> { Inputs.Srs, Inputs.Urd, Inputs.Prd, Inputs.SrsPrevious, Inputs.Template, Inputs.Checklist });

        // mọi khe agent ghi đều có trong outputSlots
        var slots = p["operations"]!.AsArray().SelectMany(o => o!["outputSlots"]!.AsArray()).Select(s => s!["name"]!.ToString()).ToHashSet();
        Assert.Subset(slots, new HashSet<string> { "result", "artifact-1", "artifact-2", "artifact-3" });

        if (p["llmAccess"]?["direct"] is JsonObject direct)
        {
            var enc = direct["credentialEncryption"]!;
            Assert.Equal(enc["keyId"]!.ToString(), enc["publicKeyJwk"]!["kid"]!.ToString());
            Assert.DoesNotContain("claude_cli", direct["providerTypes"]!.AsArray().Select(x => x!.ToString())); // không có CLI thì không khai
        }
    }
}
