using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using SrsReview.Ai;
using SrsReview.Application;
using SrsReview.CrossCheck;
using SrsReview.Domain;
using SrsReview.Extraction;
using SrsReview.Reporting;

namespace SrsReview.Tests;

/// <summary>Kiểm ResultDocument bằng chính hợp đồng của nền tảng (agent-contract, hop-dong/agent-a2a/v1/a2a.schema.json).
/// Tệp hợp đồng không nằm trong git: đặt A2A_SCHEMA_PATH trỏ tới nó; không đặt thì các test này bỏ qua.</summary>
public class ContractSchemaTests
{
    private static readonly string SchemaPath = Environment.GetEnvironmentVariable("A2A_SCHEMA_PATH") ?? "";

    private static readonly Lazy<(BuildOptions Options, Uri Base)> Contract = new(() =>
    {
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        return (options, JsonSchema.FromFile(SchemaPath, options).BaseUri);
    });

    private static readonly Dictionary<string, JsonSchema> Defs = [];

    private static JsonSchema Def(string name)
    {
        lock (Defs)
        {
            if (!Defs.TryGetValue(name, out var schema))
            {
                schema = Defs[name] = JsonSchema.FromText($$"""{"$ref":"{{Contract.Value.Base}}#/$defs/{{name}}"}""", Contract.Value.Options);
            }

            return schema;
        }
    }

    internal static bool Available => SchemaPath.Length > 0;

    internal static void AssertConforms(byte[] json, string def = "ResultDocument")
    {
        if (!Available)
        {
            return;
        }

        var result = Def(def).Evaluate(JsonDocument.Parse(json).RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        var errors = (result.Details ?? []).Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}")).Distinct().Take(20).ToList();
        Assert.True(result.IsValid, $"Sai hợp đồng a2a.schema.json#{def}:\n" + string.Join("\n", errors));
    }

    private sealed class Store : IObjectStore
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public Task<byte[]> GetAsync(ObjectRef reference, CancellationToken ct) => Task.FromResult(Files[reference.Url]);
        public Task PutAsync(string url, byte[] data, string mediaType, CancellationToken ct) { Files[url] = data; return Task.CompletedTask; }
    }

    private sealed class NoLlm : ILlmFactory { public ILlm? ForTask(RunCommand command) => null; }

    private sealed class Silent : IProgressSink
    {
        public void Report(string milestone, string label, int? done = null, int? total = null, UsageDocument? usage = null) { }
    }

    private static async Task<byte[]> Run(byte[] srs, byte[]? urd, bool includeFindings = true)
    {
        var store = new Store();
        store.Files["mem://srs"] = srs;
        var inputs = """[{"key":"srs","files":[{"fileId":"f1","name":"02.VNPT_SMARTCA_SRS_v1.11.0.docx","format":"docx","ref":{"url":"mem://srs"}}]}""";
        if (urd is not null)
        {
            store.Files["mem://urd"] = urd;
            inputs += """,{"key":"urd","files":[{"fileId":"f2","name":"01.VNPT_SMARTCA_URD_v1.11.0.docx","format":"docx","ref":{"url":"mem://urd"}}]}""";
        }

        var cmd = new RunCommand(JsonNode.Parse($$$"""
            {"schema":"ar.run.v1","agentCode":"a","agentVersion":"0.1.1",
             "correlation":{"commandId":"123456789012345678","jobId":"J1","mode":"review"},
             "inputs":{{{inputs}}}],
             "output":{"slots":[{"name":"result","url":"mem://out/result"},{"name":"artifact-1","url":"mem://out/md"},{"name":"artifact-2","url":"mem://out/graph"},{"name":"artifact-3","url":"mem://out/xlsx"}]},
             "errorOutput":{"url":"mem://out/error"}}
            """)!.AsObject());
        var review = new ReviewSrs(store, new OoxmlDocumentParser(), new NoLlm(), new TraceBuilder(Fixtures.Criteria.Settings), new AiReviewer(),
            new ReportRenderer(), Fixtures.Registry, Fixtures.Template, "0.1.1", includeFindings);
        await review.ExecuteAsync(cmd, new Silent(), CancellationToken.None);
        return store.Files["mem://out/result"];
    }

    [Fact]
    public async Task Findings_off_omits_the_field()
    {
        var json = await Run(new DocxBuilder().Front().Heading(1, "TỔNG QUAN").Heading(2, "Mục đích").Para("Mục đích của tài liệu").Build(), null, includeFindings: false);
        Assert.False(JsonNode.Parse(json)!.AsObject().ContainsKey("findings"));
        if (Available)
        {
            AssertConforms(json);
        }
    }

    [Fact]
    public void Every_kind_of_finding_conforms()
    {
        Assert.SkipWhen(!Available, "Chưa đặt A2A_SCHEMA_PATH");
        var where = new Evidence("Bìa", "SRS v1.0", true, "srs");
        var other = new Evidence("URD mục 2", "URD v1.1", true, "urd");
        Finding[] findings =
        [
            SrsReview.Rules.Ev.Finding("SRS-A02", "Lỗi một tài liệu", where),
            SrsReview.Rules.Ev.Finding("SRS-C02", "Thiếu ở SRS", other, deviation: DeviationType.MissingInLaterDocument),
            SrsReview.Rules.Ev.Finding("SRS-D03", "Thừa ở SRS", where, deviation: DeviationType.ExtraInLaterDocument),
            SrsReview.Rules.Ev.Finding("SRS-D09", "Tên khác URD", where, deviation: DeviationType.ValueMismatch, second: other),
            SrsReview.Rules.Ev.Finding("SRS-A04", "Lệch phiên bản", where, deviation: DeviationType.VersionMismatch),
            SrsReview.Rules.Ev.Finding("SRS-D11", "Chưa nâng phiên bản", where, deviation: DeviationType.ChangeLevelMisdeclared),
            SrsReview.Rules.Ev.Finding("SRS-D03", "Chờ xác nhận", where, second: other)
                with { Direction = Direction.DocToDoc, MatchStatus = MatchStatus.MatchedPending, PairedBy = PairedBy.Rule },
        ];
        var result = new ResultDocument
        {
            JobId = "J1", CommandId = "123456789012345678", Mode = "review",
            Items = [new ItemResult { CriterionCode = "SRS-A01", Verdict = Verdict.Pass, Source = ResultSource.Rule, Confidence = 1, Reason = "ok",
                Evidence = [where], AgentVersion = "0.1.1", CriteriaSetVersion = "1" }],
            Findings = findings,
            Usage = new UsageDocument(),
        };
        AssertConforms(JsonSerializer.SerializeToUtf8Bytes(result, ReviewSrs.Json));
    }

    [Theory]
    [InlineData("\"deviationType\":\"missing_in_later_document\"")]
    [InlineData("\"direction\":\"doc_to_doc\"")]
    [InlineData("\"matchStatus\":\"matched_pending\",\"citations\":[]")]
    public void Validator_rejects_what_the_platform_rejected(string extra)
    {
        Assert.SkipWhen(!Available, "Chưa đặt A2A_SCHEMA_PATH");
        var json = $$$"""
            {"jobId":"J1","commandId":"123456789012345678","mode":"review",
             "items":[{"criterionCode":"SRS-A01","verdict":"pass","source":"rule","confidence":1,"evidence":[{"location":"x","quote":"y","citationValid":true}],
                       "reason":"ok","redLight":false,"agentVersion":"0.1.1","criteriaSetVersion":"1"}],
             "findings":[{"fingerprint":"f","title":"t","evidence":{"location":"x","quote":"y","citationValid":true},"confidence":1,{{{extra}}}}],
             "usage":{"inputTokens":0,"outputTokens":0,"costUsd":0}}
            """;
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertConforms(System.Text.Encoding.UTF8.GetBytes(json)));
    }

    public static TheoryData<string> AgentErrors() =>
    [
        "missing-input", "unsupported", "bad-command", "internal", "publish", "canceled", "need-ai-key", "dlp", "lost-session", "bad-ai-key",
    ];

    [Theory]
    [MemberData(nameof(AgentErrors))]
    public void Every_error_document_conforms(string kind)
    {
        Assert.SkipWhen(!Available, "Chưa đặt A2A_SCHEMA_PATH");
        var error = kind switch
        {
            "missing-input" => AgentError.MissingInput(Inputs.Srs, "tài liệu SRS"),
            "unsupported" => AgentError.Unsupported(Inputs.Srs, "pdf"),
            "bad-command" => AgentError.BadCommand("Thiếu khe result"),
            "internal" => AgentError.Internal("Lỗi nội bộ của agent: NullReferenceException"),
            "publish" => AgentError.Internal("Không ghi được đầu ra (HTTP 403)", retryable: true, stage: "publish"),
            "canceled" => AgentError.Canceled(),
            "need-ai-key" => AgentError.NeedAiKey("Lệnh không có directLlm"),
            "dlp" => AgentError.Dlp(),
            "lost-session" => AgentError.LostSession(),
            _ => AgentError.BadAiKey("Nhà cung cấp AI từ chối khoá"),
        };
        var usage = new Usage();
        usage.Add(new UsageByModel { Model = "claude-sonnet-5-5", Via = "direct", ProviderType = "anthropic", Calls = 1, InputTokens = 100, OutputTokens = 20, DurationMs = 1200, RequestIds = ["msg_1"] });
        AssertConforms(JsonSerializer.SerializeToUtf8Bytes(error.ToDocument(null), ReviewSrs.Json), "ErrorDocument");
        AssertConforms(JsonSerializer.SerializeToUtf8Bytes(error.ToDocument(usage), ReviewSrs.Json), "ErrorDocument");
    }

    [Fact]
    public async Task Pipeline_error_document_conforms()
    {
        Assert.SkipWhen(!Available, "Chưa đặt A2A_SCHEMA_PATH");
        var store = new Store();
        store.Files["mem://srs"] = [1, 2, 3];
        var cmd = new RunCommand(JsonNode.Parse("""
            {"schema":"ar.run.v1","agentCode":"a","agentVersion":"0.1.1",
             "correlation":{"commandId":"123456789012345678","jobId":"J1","mode":"review"},
             "inputs":[{"key":"srs","files":[{"fileId":"f1","name":"VNPT_TEST_SRS_v1.2.docx","format":"docx","ref":{"url":"mem://srs"}}]}],
             "output":{"slots":[{"name":"result","url":"mem://out/result"}]},
             "errorOutput":{"url":"mem://out/error"}}
            """)!.AsObject());
        var review = new ReviewSrs(store, new OoxmlDocumentParser(), new NoLlm(), new TraceBuilder(Fixtures.Criteria.Settings), new AiReviewer(),
            new ReportRenderer(), Fixtures.Registry, Fixtures.Template, "0.1.1");
        await review.ExecuteAsync(cmd, new Silent(), CancellationToken.None);
        AssertConforms(store.Files["mem://out/error"], "ErrorDocument");
    }

    [Fact]
    public async Task Fixture_result_conforms()
    {
        Assert.SkipWhen(!Available, "Chưa đặt A2A_SCHEMA_PATH");
        AssertConforms(await Run(new DocxBuilder().Front().Heading(1, "TỔNG QUAN").Heading(2, "Mục đích").Para("Mục đích của tài liệu").Build(), null));
    }

    [Fact]
    public async Task SmartCa_result_conforms()
    {
        var dir = Environment.GetEnvironmentVariable("SRS_SAMPLES_DIR") ?? "";
        Assert.SkipWhen(dir.Length == 0 || !Available, "Chưa đặt SRS_SAMPLES_DIR / A2A_SCHEMA_PATH");
        AssertConforms(await Run(File.ReadAllBytes(Path.Combine(dir, "sca_srs.docx")), File.ReadAllBytes(Path.Combine(dir, "sca_urd.docx"))));
    }
}
