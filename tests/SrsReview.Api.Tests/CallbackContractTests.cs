using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Infrastructure;

namespace SrsReview.Api.Tests;

/// <summary>P3 statusUpdate theo hợp đồng (vi-du-api-curl.md §P3, a2a.schema.json#StatusUpdateEvent). Kiểm schema khi
/// đặt A2A_SCHEMA_PATH trỏ tới tệp hợp đồng (không nằm trong git); các ca hành vi luôn chạy.</summary>
public class CallbackContractTests
{
    private sealed class Webhook(Func<int, HttpStatusCode>? status = null) : HttpMessageHandler
    {
        public List<JsonObject> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("application/a2a+json", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            var body = JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!.AsObject();
            lock (Bodies)
            {
                Bodies.Add(body);
                return new HttpResponseMessage(status?.Invoke(Bodies.Count) ?? HttpStatusCode.OK);
            }
        }
    }

    private static readonly string SchemaPath = Environment.GetEnvironmentVariable("A2A_SCHEMA_PATH") ?? "";

    private static readonly Lazy<JsonSchema> EventSchema = new(() =>
    {
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        var contract = JsonSchema.FromFile(SchemaPath, options);
        return JsonSchema.FromText($$"""{"$ref":"{{contract.BaseUri}}#/$defs/StatusUpdateEvent"}""", options);
    });

    private static void AssertConforms(JsonObject body)
    {
        if (SchemaPath.Length == 0)
        {
            return;
        }

        var r = EventSchema.Value.Evaluate(JsonDocument.Parse(body.ToJsonString()).RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        var errors = (r.Details ?? []).Where(d => d.Errors is { Count: > 0 }).SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}"));
        Assert.True(r.IsValid, $"Sai hợp đồng StatusUpdateEvent: {body.ToJsonString()}\n" + string.Join("\n", errors));
    }

    private static RunCommand Command() => new(JsonNode.Parse("""
        {"schema":"ar.run.v1","agentCode":"a","agentVersion":"0.1.1",
         "correlation":{"commandId":"123456789012345678","jobId":"J1","mode":"review"},
         "inputs":[],"output":{"slots":[]}}
        """)!.AsObject());

    private static (A2aTask Task, Webhook Hook) NewTask(Func<int, HttpStatusCode>? status = null, TimeSpan? grace = null)
    {
        var hook = new Webhook(status);
        var task = new A2aTask(Command(), "http://platform/api/v1/a2a/webhook/1", "t0k3n", new PushNotifier(new HttpClient(hook)))
        {
            CancelGrace = grace ?? TimeSpan.FromSeconds(30),
        };
        return (task, hook);
    }

    private static UsageDocument Usage()
    {
        var u = new Usage();
        u.Add(new UsageByModel { Model = "claude-sonnet-5-5", Via = "direct", ProviderType = "anthropic_api", Calls = 1, InputTokens = 100, OutputTokens = 20, RequestIds = ["msg_1"] });
        return u.ToDocument();
    }

    [Fact]
    public async Task Every_callback_of_a_run_conforms()
    {
        var (task, hook) = NewTask();
        task.Report("read_started", "Đọc tài liệu SRS và tài liệu đối chiếu");
        task.Report("read_completed", "Đã đọc SRS: 10 mục, 4 bảng, 2 hình");
        task.Report("scoring_started", "Chấm theo luật");
        task.Report("scoring_progress", "Luật SRS-A01", 1, 41);
        task.Report("scoring_progress", "AI SRS-B01", 1, 3, Usage());
        task.Report("publish_started", "Ghi kết quả");
        task.Transition(TaskState.Completed, true, new JsonObject { ["slotsWritten"] = new JsonArray("result", "artifact-1") });
        await task.Pump;

        Assert.Equal(7, hook.Bodies.Count);
        hook.Bodies.ForEach(AssertConforms);
        var last = hook.Bodies[^1]["statusUpdate"]!;
        Assert.True(last["final"]!.GetValue<bool>());
        Assert.Equal(1, last["metadata"]!["usage"]!["calls"]!.GetValue<int>()); // callback kết thúc mang ảnh chụp usage cuối
        Assert.All(hook.Bodies.SkipLast(1), b => Assert.False(b["statusUpdate"]!["final"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task Failed_callback_conforms()
    {
        var (task, hook) = NewTask();
        task.Report("read_started", "Đọc tài liệu SRS và tài liệu đối chiếu");
        task.Transition(TaskState.Failed, true, new JsonObject { ["errorCode"] = "invalid_command", ["retryable"] = false });
        await task.Pump;
        hook.Bodies.ForEach(AssertConforms);
        Assert.Equal(TaskState.Failed, hook.Bodies[^1]["statusUpdate"]!["status"]!["state"]!.ToString());
    }

    [Fact]
    public async Task Cancel_waits_for_the_run_before_final_callback()
    {
        var (task, hook) = NewTask();
        task.Report("scoring_progress", "AI SRS-B01", 1, 3, Usage());
        task.CancelTask();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.True(task.Cancel.IsCancellationRequested);
        Assert.Equal(TaskState.Working, task.State); // chưa báo kết thúc: luồng chấm còn phải ghi error.json

        task.Transition(TaskState.Canceled, true); // TaskRunner báo khi ExecuteAsync trả về
        await task.Pump;
        var last = hook.Bodies[^1]["statusUpdate"]!;
        Assert.Equal(TaskState.Canceled, last["status"]!["state"]!.ToString());
        Assert.NotNull(last["metadata"]!["usage"]);
        hook.Bodies.ForEach(AssertConforms);
    }

    [Fact]
    public async Task Cancel_reports_on_its_own_when_the_run_does_not_stop()
    {
        var (task, hook) = NewTask(grace: TimeSpan.FromMilliseconds(50));
        task.Report("read_started", "Đọc tài liệu SRS và tài liệu đối chiếu");
        task.CancelTask();
        await task.Pump.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(TaskState.Canceled, hook.Bodies[^1]["statusUpdate"]!["status"]!["state"]!.ToString());
        hook.Bodies.ForEach(AssertConforms);
    }

    [Fact]
    public async Task Too_large_is_resent_once_without_metadata()
    {
        var (task, hook) = NewTask(n => n == 1 ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.OK);
        task.Transition(TaskState.Completed, true, new JsonObject { ["slotsWritten"] = new JsonArray("result") });
        await task.Pump;
        Assert.Equal(2, hook.Bodies.Count);
        Assert.NotNull(hook.Bodies[0]["statusUpdate"]!["metadata"]);
        Assert.Null(hook.Bodies[1]["statusUpdate"]!["metadata"]);
        hook.Bodies.ForEach(AssertConforms);
    }

    [Fact]
    public async Task Client_errors_are_not_resent()
    {
        var (task, hook) = NewTask(_ => HttpStatusCode.Unauthorized);
        task.Transition(TaskState.Completed, true);
        await task.Pump;
        Assert.Single(hook.Bodies);
    }
}
