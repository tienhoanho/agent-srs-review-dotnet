using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using SrsReview.Application;
using SrsReview.Domain;
using SrsReview.Infrastructure;

namespace SrsReview.Api;

public static class TaskState
{
    public const string Submitted = "TASK_STATE_SUBMITTED";
    public const string Working = "TASK_STATE_WORKING";
    public const string Completed = "TASK_STATE_COMPLETED";
    public const string Failed = "TASK_STATE_FAILED";
    public const string Canceled = "TASK_STATE_CANCELED";

    public static bool Active(string s) => s is Submitted or Working;
}

/// <summary>Một task A2A: trạng thái + callback P3 gửi tuần tự qua hàng đợi (không chặn luồng chấm).</summary>
public sealed class A2aTask : IProgressSink
{
    private readonly object _lock = new();
    private readonly Channel<JsonObject> _outbox = Channel.CreateUnbounded<JsonObject>(new UnboundedChannelOptions { SingleReader = true });
    private JsonNode? _usage;

    public A2aTask(RunCommand command, string pushUrl, string pushToken, PushNotifier notifier)
    {
        Command = command;
        Pump = Task.Run(async () =>
        {
            await foreach (var body in _outbox.Reader.ReadAllAsync())
            {
                try
                {
                    await notifier.SendAsync(pushUrl, pushToken, body, CancellationToken.None);
                }
                catch (Exception)
                {
                    // mất callback: nền tảng đối soát bằng GetTask
                }
            }
        });
    }

    public string Id { get; } = Guid.NewGuid().ToString();
    public string ContextId { get; } = Guid.NewGuid().ToString();
    public RunCommand Command { get; }
    public CancellationTokenSource Cancel { get; } = new();
    public string State { get; private set; } = TaskState.Submitted;
    public string At { get; private set; } = Now();
    public Task Pump { get; }
    public DateTime? FinishedAt { get; private set; }

    /// <summary>Sau CancelTask, chờ luồng chấm dừng ở bước an toàn (và ghi error.json nếu đã gọi AI) tối đa chừng này
    /// rồi mới tự báo CANCELED; luồng chấm dừng sớm hơn thì nó tự báo.</summary>
    public TimeSpan CancelGrace { get; init; } = TimeSpan.FromSeconds(30);

    public JsonObject View()
    {
        lock (_lock)
        {
            return new JsonObject { ["id"] = Id, ["contextId"] = ContextId, ["status"] = new JsonObject { ["state"] = State, ["timestamp"] = At } };
        }
    }

    public void Transition(string state, bool final = false, JsonObject? metadata = null)
    {
        lock (_lock)
        {
            if (!TaskState.Active(State))
            {
                return;
            }

            State = state;
            At = Now();
            var update = new JsonObject
            {
                ["taskId"] = Id,
                ["contextId"] = ContextId,
                ["final"] = final,
                ["status"] = new JsonObject { ["state"] = state, ["timestamp"] = At },
            };
            // callback kết thúc mang ảnh chụp usage cuối (số cộng dồn, không giảm)
            if (final && _usage is not null && metadata?["usage"] is null)
            {
                metadata ??= [];
                metadata["usage"] = _usage.DeepClone();
            }

            if (metadata is { Count: > 0 })
            {
                update["metadata"] = metadata;
            }

            _outbox.Writer.TryWrite(new JsonObject { ["statusUpdate"] = update });
            if (final)
            {
                FinishedAt = DateTime.UtcNow;
                _outbox.Writer.TryComplete();
            }
        }
    }

    public void Report(string milestone, string label, int? done = null, int? total = null, UsageDocument? usage = null)
    {
        var progress = new JsonObject { ["milestone"] = milestone, ["stepLabel"] = label.Length > 200 ? label[..200] : label };
        if (total is > 0)
        {
            progress["done"] = done ?? 0;
            progress["total"] = total;
        }

        if (usage is not null)
        {
            _usage = JsonSerializer.SerializeToNode(usage, ReviewSrs.Json);
        }

        var meta = new JsonObject { ["progress"] = progress };
        if (_usage is not null)
        {
            meta["usage"] = _usage.DeepClone();
        }

        Transition(TaskState.Working, metadata: meta);
    }

    /// <summary>A4: chỉ phát lệnh dừng. Hợp đồng: agent dừng ở bước an toàn kế tiếp, ghi error.json (nếu đã gọi AI)
    /// TRƯỚC, rồi mới báo P3 CANCELED final=true — TaskRunner báo khi luồng chấm trả về; quá CancelGrace thì tự báo.</summary>
    public void CancelTask()
    {
        if (!TaskState.Active(State) || Cancel.IsCancellationRequested)
        {
            return;
        }

        Cancel.Cancel();
        _ = Task.Delay(CancelGrace).ContinueWith(_ => Transition(TaskState.Canceled, final: true), TaskScheduler.Default);
    }

    private static string Now() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
}

/// <summary>Task trong bộ nhớ, an toàn luồng; một messageId chỉ tạo một task (gửi lặp trả task cũ).</summary>
public sealed class TaskRegistry(int maxActive, TimeSpan? retention = null)
{
    private readonly TimeSpan _retention = retention ?? TimeSpan.FromHours(24);
    private readonly ConcurrentDictionary<string, A2aTask> _tasks = new();
    private readonly Dictionary<string, string> _byMessage = [];
    private readonly object _lock = new();

    public A2aTask? ByMessage(string messageId)
    {
        lock (_lock)
        {
            return _byMessage.TryGetValue(messageId, out var id) ? _tasks.GetValueOrDefault(id) : null;
        }
    }

    public A2aTask? Get(string id) => _tasks.GetValueOrDefault(id);

    /// <summary>Nhận task nếu còn chỗ; trả task cũ nếu messageId đã có; null nếu đầy.</summary>
    public (A2aTask? Task, bool Existing) Admit(string messageId, Func<A2aTask> create)
    {
        lock (_lock)
        {
            if (messageId.Length > 0 && _byMessage.TryGetValue(messageId, out var id) && _tasks.TryGetValue(id, out var seen))
            {
                return (seen, true);
            }

            Evict();
            if (_tasks.Values.Count(t => TaskState.Active(t.State)) >= maxActive)
            {
                return (null, false);
            }

            var task = create();
            _tasks[task.Id] = task;
            if (messageId.Length > 0)
            {
                _byMessage[messageId] = task.Id;
            }

            return (task, false);
        }
    }

    /// <summary>Bỏ task đã kết thúc quá thời gian giữ (nền tảng đã nhận callback cuối hoặc đã đối soát bằng GetTask).</summary>
    private void Evict()
    {
        var cutoff = DateTime.UtcNow - _retention;
        foreach (var t in _tasks.Values.Where(t => !TaskState.Active(t.State) && t.FinishedAt is { } f && f < cutoff).ToList())
        {
            _tasks.TryRemove(t.Id, out _);
            t.Cancel.Dispose();
            foreach (var m in _byMessage.Where(kv => kv.Value == t.Id).Select(kv => kv.Key).ToList())
            {
                _byMessage.Remove(m);
            }
        }
    }
}

/// <summary>Chạy use case cho một task rồi chuyển trạng thái cuối.</summary>
public sealed class TaskRunner(ReviewSrs review, ILogger<TaskRunner> log)
{
    public void Start(A2aTask task) => _ = Task.Run(() => RunAsync(task));

    public async Task RunAsync(A2aTask task)
    {
        try
        {
            var outcome = await review.ExecuteAsync(task.Command, task, task.Cancel.Token);
            if (outcome is null)
            {
                // bị huỷ: error.json (nếu có) đã ghi trong ExecuteAsync, giờ mới báo kết thúc
                task.Transition(TaskState.Canceled, true);
                return;
            }

            if (outcome.Ok)
            {
                task.Transition(TaskState.Completed, true, new JsonObject { ["slotsWritten"] = new JsonArray(outcome.Slots.Select(s => (JsonNode?)s).ToArray()) });
            }
            else
            {
                task.Transition(TaskState.Failed, true, new JsonObject { ["errorCode"] = outcome.Error?.ErrorCode, ["retryable"] = outcome.Error?.Retryable ?? false });
            }
        }
        catch (Exception e)
        {
            log.LogError("Task {TaskId} lỗi ngoài dự kiến: {Type}", task.Id, e.GetType().Name);
            task.Transition(TaskState.Failed, true, new JsonObject { ["errorCode"] = "internal", ["retryable"] = false });
        }
    }
}
