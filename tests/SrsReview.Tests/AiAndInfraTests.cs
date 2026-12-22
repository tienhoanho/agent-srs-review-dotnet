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

    private sealed class PassLlm : ILlm
    {
        public string Model => "m-test";
        public string Via => "direct";
        public Task<LlmAnswer> AskAsync(LlmRequest request, CancellationToken ct) => Task.FromResult(new LlmAnswer(
            JsonDocument.Parse("""{"verdict":"pass","reason":"ok","evidence":[],"fixSuggestion":""}""").RootElement.Clone(),
            new UsageByModel { Model = "m-test", Via = "direct", Calls = 1, InputTokens = 11, OutputTokens = 7 }));
    }

    private sealed class NoProgress : IProgressSink
    {
        public void Report(string milestone, string label, int? done = null, int? total = null, UsageDocument? usage = null) { }
    }

    [Fact]
    public async Task Ai_span_records_prompt_only_when_enabled()
    {
        var spans = new System.Collections.Concurrent.ConcurrentBag<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name == Telemetry.Source.Name,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        async Task<System.Diagnostics.Activity> Run(bool record)
        {
            spans.Clear();
            Telemetry.RecordPrompts = record;
            try
            {
                await new AiReviewer().ReviewAsync(Ctx(), [Pending("SRS-C01")], new PassLlm(), new Usage(), new NoProgress(), CancellationToken.None);
            }
            finally
            {
                Telemetry.RecordPrompts = false;
            }

            return spans.Single(a => a.OperationName == "ai.SRS-C01");
        }

        var on = await Run(true);
        Assert.Equal("LLM", on.GetTagItem("mlflow.spanType"));
        Assert.Equal("m-test", on.GetTagItem("gen_ai.request.model"));
        Assert.Equal(11L, on.GetTagItem("gen_ai.usage.input_tokens"));
        using var inputs = JsonDocument.Parse((string)on.GetTagItem("mlflow.spanInputs")!);
        var msgs = inputs.RootElement.GetProperty("messages");
        Assert.Equal("system", msgs[0].GetProperty("role").GetString());
        Assert.Contains("SRS-C01", msgs[1].GetProperty("content").GetString());
        Assert.Contains("\"pass\"", (string)on.GetTagItem("mlflow.spanOutputs")!);

        var off = await Run(false);
        Assert.Null(off.GetTagItem("mlflow.spanInputs"));
        Assert.Null(off.GetTagItem("mlflow.spanOutputs"));
        Assert.Equal(11L, off.GetTagItem("gen_ai.usage.input_tokens"));
    }

    [Fact]
    public void Criterion_span_has_rule_reason_and_hides_quotes_unless_enabled()
    {
        var def = Fixtures.Criteria["SRS-C01"];
        var o = RuleOutcome.Fail("Phát biểu bài toán quá ngắn", [new Evidence("Mục 1", "trích dẫn bí mật", true)]);

        System.Diagnostics.Activity Tag(bool record)
        {
            Telemetry.RecordPrompts = record;
            try
            {
                var a = new System.Diagnostics.Activity("criterion.SRS-C01");
                Telemetry.TagRule(a, def, o);
                return a;
            }
            finally
            {
                Telemetry.RecordPrompts = false;
            }
        }

        var off = Tag(false);
        Assert.Equal("Phát biểu bài toán quá ngắn", off.GetTagItem("rule.reason"));
        var outputs = (string)off.GetTagItem("mlflow.spanOutputs")!;
        Assert.Contains("Phát biểu bài toán quá ngắn", outputs);
        Assert.DoesNotContain("trích dẫn bí mật", outputs);
        Assert.Equal("Fail", JsonDocument.Parse(outputs).RootElement.GetProperty("verdict").GetString());

        Assert.Contains("trích dẫn bí mật", (string)Tag(true).GetTagItem("mlflow.spanOutputs")!);
    }
}
