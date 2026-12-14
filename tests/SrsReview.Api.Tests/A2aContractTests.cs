using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;

namespace SrsReview.Api.Tests;

/// <summary>Hợp đồng A0–A4: health, card, JSON-RPC, khoá, lỗi.</summary>
public class A2aContractTests : IClassFixture<A2aContractTests.Factory>
{
    public sealed class Factory : WebApplicationFactory<Program>
    {
        public Factory()
        {
            Environment.SetEnvironmentVariable("AR_API_KEY", "k-test");
            Environment.SetEnvironmentVariable("AGENT_PUBLIC_URL", "https://agent.example");
            Environment.SetEnvironmentVariable("AGENT_CARD_FILE", "cards/agent-card-rule.yaml");
        }
    }

    private readonly HttpClient _http;

    public A2aContractTests(Factory f) => _http = f.CreateClient();

    private async Task<(HttpStatusCode Status, JsonObject Body)> Rpc(string json, string key = "k-test")
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/a2a") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-API-Key", key);
        using var r = await _http.SendAsync(req, TestContext.Current.CancellationToken);
        return (r.StatusCode, JsonNode.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject());
    }

    [Fact]
    public async Task Health_is_up() =>
        Assert.Equal("""{"status":"UP"}""", await _http.GetStringAsync("/health", TestContext.Current.CancellationToken));

    [Fact]
    public async Task Card_has_public_url_and_agent_code()
    {
        var card = JsonNode.Parse(await _http.GetStringAsync("/.well-known/agent-card.json", TestContext.Current.CancellationToken))!;
        Assert.Equal("https://agent.example/a2a", card["supportedInterfaces"]![0]!["url"]!.ToString());
        Assert.Contains("agent-srs-review-rule", card.ToJsonString());
    }

    [Fact]
    public async Task Wrong_key_is_401_with_32001()
    {
        var (status, body) = await Rpc("""{"jsonrpc":"2.0","id":1,"method":"GetTask","params":{"id":"x"}}""", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(-32001, body["error"]!["code"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("not json", -32700)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"Nope"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"GetTask","params":{"id":"missing"}}""", -32001)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"SendMessage","params":{"message":{"messageId":"m0","parts":[]}}}""", -32602)]
    public async Task Rpc_errors(string json, int code)
    {
        var (_, body) = await Rpc(json);
        Assert.Equal(code, body["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task SendMessage_is_idempotent_by_message_id()
    {
        const string send = """
            {"jsonrpc":"2.0","id":7,"method":"SendMessage","params":{"message":{"messageId":"m-1","parts":[{"data":{
              "schema":"ar.run.v1","agentCode":"agent-srs-review-rule","agentVersion":"0.1.0",
              "correlation":{"commandId":"c1","jobId":"J","mode":"review"},"inputs":[],"output":{"slots":[]}}}]}}}
            """;
        var (_, first) = await Rpc(send);
        var (_, second) = await Rpc(send);
        var id = first["result"]!["id"]!.ToString();
        Assert.Equal(id, second["result"]!["id"]!.ToString());

        // lệnh thiếu srs → task FAILED (error.json không ghi vì không có errorOutput)
        for (var i = 0; i < 50; i++)
        {
            var (_, got) = await Rpc($$$"""{"jsonrpc":"2.0","id":8,"method":"GetTask","params":{"id":"{{{id}}}"}}""");
            if (got["result"]!["status"]!["state"]!.ToString() == "TASK_STATE_FAILED")
            {
                return;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.Fail("task không chuyển sang FAILED");
    }
}
