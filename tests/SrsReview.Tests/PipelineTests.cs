using System.Text.Json;
using System.Text.Json.Nodes;
using SrsReview.Ai;
using SrsReview.Application;
using SrsReview.CrossCheck;
using SrsReview.Domain;
using SrsReview.Extraction;
using SrsReview.Reporting;

namespace SrsReview.Tests;

/// <summary>Chạy trọn use case với kho đối tượng trong bộ nhớ, không gọi AI.</summary>
public class PipelineTests
{
    private sealed class MemoryStore : IObjectStore
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public Task<byte[]> GetAsync(ObjectRef reference, CancellationToken ct) => Task.FromResult(Files[reference.Url]);

        public Task PutAsync(string url, byte[] data, string mediaType, CancellationToken ct)
        {
            Files[url] = data;
            return Task.CompletedTask;
        }
    }

    private sealed class NoLlm : ILlmFactory
    {
        public ILlm? ForTask(RunCommand command) => null;
    }

    private sealed class Silent : IProgressSink
    {
        public List<string> Milestones { get; } = [];

        public void Report(string milestone, string label, int? done = null, int? total = null, UsageDocument? usage = null) => Milestones.Add(milestone);
    }

    private static (ReviewSrs Review, MemoryStore Store) Build()
    {
        var store = new MemoryStore();
        return (new ReviewSrs(store, new OoxmlDocumentParser(), new NoLlm(), new TraceBuilder(Fixtures.Criteria.Settings), new AiReviewer(),
            new ReportRenderer(), Fixtures.Registry, Fixtures.Template, "test"), store);
    }

    private static RunCommand Command(string format = "docx") => new(JsonNode.Parse($$$"""
        {"schema":"ar.run.v1","agentCode":"a","agentVersion":"1",
         "correlation":{"commandId":"c1","jobId":"J1","mode":"review"},
         "inputs":[{"key":"srs","files":[{"fileId":"f1","name":"VNPT_TEST_SRS_v1.2.{{{format}}}","format":"{{{format}}}","ref":{"url":"mem://srs"}}]}],
         "output":{"slots":[{"name":"result","url":"mem://out/result"},{"name":"artifact-1","url":"mem://out/md"},{"name":"artifact-2","url":"mem://out/graph"},{"name":"artifact-3","url":"mem://out/xlsx"}]},
         "errorOutput":{"url":"mem://out/error"}}
        """)!.AsObject());

    [Fact]
    public async Task Writes_result_and_all_artifacts()
    {
        var (review, store) = Build();
        store.Files["mem://srs"] = new DocxBuilder().Front().Heading(1, "TỔNG QUAN").Heading(2, "Mục đích").Para("Mục đích của tài liệu").Build();
        var progress = new Silent();
        var outcome = await review.ExecuteAsync(Command(), progress, CancellationToken.None);

        Assert.True(outcome!.Ok);
        Assert.Equal(["result", "artifact-1", "artifact-2", "artifact-3"], outcome.Slots);
        using var result = JsonDocument.Parse(store.Files["mem://out/result"]);
        Assert.Equal(41, result.RootElement.GetProperty("items").GetArrayLength());
        Assert.Equal("c1", result.RootElement.GetProperty("commandId").GetString());
        Assert.Contains("read_started", progress.Milestones);
        Assert.Contains("publish_started", progress.Milestones);
        Assert.True(store.Files["mem://out/xlsx"].Length > 0);
        foreach (var item in result.RootElement.GetProperty("items").EnumerateArray())
        {
            Assert.True(item.GetProperty("evidence").GetArrayLength() > 0,
                $"{item.GetProperty("criterionCode").GetString()} có evidence rỗng: vi phạm result.schema.json#ResultDocument");
            if (item.GetProperty("verdict").GetString() == "needs_human")
            {
                Assert.True(item.TryGetProperty("needsHumanDetail", out var q)
                    && q.GetProperty("decisionNeeded").GetString()!.Length > 0
                    && q.GetProperty("unclear").GetString()!.Length > 0,
                    $"{item.GetProperty("criterionCode").GetString()} needs_human thiếu needsHumanDetail: vi phạm result.schema.json#ResultDocument");
            }
        }
        foreach (var f in result.RootElement.GetProperty("findings").EnumerateArray())
        {
            Assert.True(f.TryGetProperty("matchStatus", out var m) && m.GetString()!.Length > 0,
                $"{f.GetProperty("fingerprint").GetString()} thiếu matchStatus: vi phạm result.schema.json#ResultDocument");
            Assert.True(f.TryGetProperty("citations", out var c) && c.GetArrayLength() > 0,
                $"{f.GetProperty("fingerprint").GetString()} thiếu citations: vi phạm result.schema.json#ResultDocument");
            if (f.TryGetProperty("deviationType", out var d))
            {
                Assert.Contains(d.GetString(), new[] { "missing_document", "wrong_function", "wrong_rule", "not_found_in_scanned_code", "value_mismatch" });
            }
        }
    }

    [Fact]
    public async Task Unsupported_format_writes_error_document()
    {
        var (review, store) = Build();
        store.Files["mem://srs"] = [1, 2, 3];
        var outcome = await review.ExecuteAsync(Command("pdf"), new Silent(), CancellationToken.None);

        Assert.False(outcome!.Ok);
        Assert.Equal("unsupported_format", outcome.Error!.ErrorCode);
        using var err = JsonDocument.Parse(store.Files["mem://out/error"]);
        Assert.Equal("ar.error.v1", err.RootElement.GetProperty("schema").GetString());
    }
}
