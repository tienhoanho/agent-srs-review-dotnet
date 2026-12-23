using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SrsReview.Tests;

namespace SrsReview.Api.Tests;

/// <summary>/dev/review: mặc định chỉ luật; gọi AI khi có ai-model và DEV_REVIEW_AI=1 (test dùng Claude CLI giả).</summary>
public class DevReviewTests(A2aContractTests.Factory factory) : IClassFixture<A2aContractTests.Factory>
{
    private async Task<(HttpStatusCode Status, JsonNode Body)> Review(bool aiEnabled, string? model)
    {
        await using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("environment", "Development");
            b.ConfigureServices(s => s.AddSingleton(new ApiSettings("https://agent.example", "k-test", 262144, aiEnabled)));
        });
        var docx = new DocxBuilder().Heading(1, "Tổng quan").Heading(2, "Phát biểu bài toán")
            .Para(string.Join(' ', Enumerable.Repeat("Hệ thống giúp cán bộ xử lý hồ sơ nhanh hơn.", 10))).Build();
        using var form = new MultipartFormDataContent { { new ByteArrayContent(docx), "srs", "srs_v1.0.docx" } };
        if (model is not null)
        {
            form.Add(new StringContent(model), "ai-model");
        }

        using var r = await app.CreateClient().PostAsync("/dev/review", form, TestContext.Current.CancellationToken);
        return (r.StatusCode, JsonNode.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!);
    }

    private static int AiItems(JsonNode body) => body["items"]!.AsArray().Count(i => i!["source"]!.ToString() == "ai");

    [Fact]
    public async Task Without_model_never_calls_ai_even_when_enabled()
    {
        var (status, body) = await Review(aiEnabled: true, model: null);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(0, AiItems(body));
        Assert.Equal(0, body["usage"]!["calls"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(false, "claude-test")] // agent chưa bật: báo lỗi, không lặng lẽ chấm bằng luật
    [InlineData(true, "--mcp-config")] // không cho chèn tham số dòng lệnh
    public async Task Rejects_ai_when_disabled_or_model_invalid(bool enabled, string model) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Review(enabled, model)).Status);

    [Fact]
    public async Task With_model_and_enabled_scores_pending_criteria_with_ai()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "CLI giả là script sh");
        var dir = Directory.CreateTempSubdirectory("fake-cli-");
        var before = Environment.GetEnvironmentVariable("AGENT_CLAUDE_CLI");
        try
        {
            var cli = Path.Combine(dir.FullName, "claude");
            await File.WriteAllTextAsync(cli, """
                #!/bin/sh
                cat > /dev/null
                echo '{"is_error":false,"session_id":"s","usage":{"input_tokens":5,"output_tokens":2},"structured_output":{"verdict":"pass","reason":"Đạt","evidence":[],"fixSuggestion":""}}'
                """, TestContext.Current.CancellationToken);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }

            Environment.SetEnvironmentVariable("AGENT_CLAUDE_CLI", cli);
            var (status, body) = await Review(aiEnabled: true, model: "claude-test");
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.True(AiItems(body) > 0);
            Assert.Equal(AiItems(body), body["usage"]!["calls"]!.GetValue<int>());
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_CLAUDE_CLI", before);
            dir.Delete(true);
        }
    }
}
