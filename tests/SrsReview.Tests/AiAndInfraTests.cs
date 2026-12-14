using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SrsReview.Ai;
using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Infrastructure;

namespace SrsReview.Tests;

public class AiAndInfraTests
{
    private static ReviewContext Ctx() => Fixtures.Context(Fixtures.Parse(new DocxBuilder().Front().Heading(1, "TỔNG QUAN").Para("Hệ thống cho phép tra cứu hồ sơ theo mã.")));

    private static PendingAi Pending(string code) => new(Fixtures.Criteria[code], RuleOutcome.AskAi("luật chưa kết luận", "đoạn"));

    [Fact]
    public void Ai_fail_without_real_quote_becomes_needs_human()
    {
        var c = Ctx();
        var json = JsonDocument.Parse("""{"verdict":"fail","reason":"thiếu","evidence":[{"location":"x","quote":"câu không có trong tài liệu"}],"fixSuggestion":""}""").RootElement;
        var item = AiReviewer.Merge(c, Pending("SRS-C01"), json, TextNorm.Fold(c.Srs.FullText), "m");
        Assert.Equal(Verdict.NeedsHuman, item.Verdict);
        Assert.False(item.Evidence.Last().CitationValid);
    }

    [Fact]
    public void Ai_fail_with_real_quote_is_kept_with_grade_b()
    {
        var c = Ctx();
        var json = JsonDocument.Parse("""{"verdict":"fail","reason":"chung chung","evidence":[{"location":"Tổng quan","quote":"tra cứu hồ sơ theo mã"}],"fixSuggestion":"viết cụ thể"}""").RootElement;
        var item = AiReviewer.Merge(c, Pending("SRS-C01"), json, TextNorm.Fold(c.Srs.FullText), "m");
        Assert.Equal(Verdict.Fail, item.Verdict);
        Assert.Equal(EvidenceGrade.B, item.EvidenceGrade);
        Assert.Equal(0.85, item.Confidence);
    }

    [Fact]
    public void Envelope_round_trip_and_binding()
    {
        using var rsa = RSA.Create(3072);
        using var key = new DirectKey(rsa.ExportPkcs8PrivateKeyPem());
        var bind = new Dictionary<string, string> { ["commandId"] = "c1", ["agentCode"] = "a", ["agentVersion"] = "1" };
        var payload = JsonSerializer.Serialize(new { apiKey = "sk-test", commandId = "c1", agentCode = "a", agentVersion = "1", exp = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O") });
        var cred = JsonDocument.Parse(JsonSerializer.Serialize(new { keyId = key.KeyId, alg = DirectKey.Alg, ciphertext = DirectKey.Seal(Encoding.UTF8.GetBytes(payload), rsa, key.KeyId) })).RootElement;

        Assert.Equal("sk-test", key.Open(cred, bind, DateTimeOffset.UtcNow));
        var other = new Dictionary<string, string>(bind) { ["commandId"] = "c2" };
        Assert.Equal("invalid_command", Assert.Throws<AgentError>(() => key.Open(cred, other, DateTimeOffset.UtcNow)).ErrorCode);
        Assert.Throws<AgentError>(() => key.Open(cred, bind, DateTimeOffset.UtcNow.AddHours(1)));
    }

    [Fact]
    public void Yaml_keeps_quoted_versions_as_strings() =>
        Assert.Equal("1.0", Fixtures.Criteria.Version);
}
