using System.Text.Json.Serialization;

namespace SrsReview.Domain;

/// <summary>
/// Token của lượt chạy, cộng từ trường usage mà API LLM trả về ở mỗi lần gọi (không ước lượng),
/// tách theo (model, via, providerType). Theo hợp đồng A2A 1.3.0.
/// </summary>
public sealed class Usage
{
    private readonly object _lock = new();
    private readonly Dictionary<(string Model, string Via, string Provider), UsageByModel> _byModel = [];

    public long InputTokens { get; private set; }
    public long OutputTokens { get; private set; }
    public long CacheReadTokens { get; private set; }
    public long CacheCreationTokens { get; private set; }
    public int Calls { get; private set; }
    public int FailedCalls { get; private set; }

    public bool Any => Calls > 0 || FailedCalls > 0;

    public void Add(UsageByModel u)
    {
        lock (_lock)
        {
            InputTokens += u.InputTokens;
            OutputTokens += u.OutputTokens;
            CacheReadTokens += u.CacheReadTokens;
            CacheCreationTokens += u.CacheCreationTokens;
            Calls += u.Calls;
            FailedCalls += u.FailedCalls;
            var key = (u.Model, u.Via, u.ProviderType ?? "");
            _byModel[key] = _byModel.TryGetValue(key, out var cur) ? cur.Plus(u) : u;
        }
    }

    public UsageDocument ToDocument()
    {
        lock (_lock)
        {
            var rows = _byModel.Values.Where(r => r.Model.Length > 0).ToList();
            return new UsageDocument
            {
                InputTokens = InputTokens,
                OutputTokens = OutputTokens,
                CacheReadTokens = CacheReadTokens,
                CacheCreationTokens = CacheCreationTokens,
                Calls = Calls,
                FailedCalls = FailedCalls,
                CostUsd = 0,
                Models = rows.Select(r => r.Model).Distinct().Order(StringComparer.Ordinal).ToList(),
                ByModel = rows,
            };
        }
    }
}

/// <summary>Một dòng usage.byModel[]; cũng là usage của một lần gọi LLM.</summary>
public sealed record UsageByModel
{
    [JsonPropertyName("model")] public required string Model { get; init; }
    [JsonPropertyName("via")] public required string Via { get; init; }
    [JsonPropertyName("providerType")] public string? ProviderType { get; init; }
    [JsonPropertyName("calls")] public int Calls { get; init; }
    [JsonPropertyName("failedCalls")] public int FailedCalls { get; init; }
    [JsonPropertyName("inputTokens")] public long InputTokens { get; init; }
    [JsonPropertyName("outputTokens")] public long OutputTokens { get; init; }
    [JsonPropertyName("cacheReadTokens")] public long CacheReadTokens { get; init; }
    [JsonPropertyName("cacheCreationTokens")] public long CacheCreationTokens { get; init; }
    [JsonPropertyName("durationMs")] public long DurationMs { get; init; }
    [JsonPropertyName("requestIds")] public IReadOnlyList<string> RequestIds { get; init; } = [];

    public UsageByModel Plus(UsageByModel o) => this with
    {
        Calls = Calls + o.Calls,
        FailedCalls = FailedCalls + o.FailedCalls,
        InputTokens = InputTokens + o.InputTokens,
        OutputTokens = OutputTokens + o.OutputTokens,
        CacheReadTokens = CacheReadTokens + o.CacheReadTokens,
        CacheCreationTokens = CacheCreationTokens + o.CacheCreationTokens,
        DurationMs = DurationMs + o.DurationMs,
        RequestIds = RequestIds.Concat(o.RequestIds).Take(500).ToList(),
    };
}

public sealed record UsageDocument
{
    [JsonPropertyName("inputTokens")] public long InputTokens { get; init; }
    [JsonPropertyName("outputTokens")] public long OutputTokens { get; init; }
    [JsonPropertyName("cacheReadTokens")] public long CacheReadTokens { get; init; }
    [JsonPropertyName("cacheCreationTokens")] public long CacheCreationTokens { get; init; }
    [JsonPropertyName("calls")] public int Calls { get; init; }
    [JsonPropertyName("failedCalls")] public int FailedCalls { get; init; }
    [JsonPropertyName("costUsd")] public double CostUsd { get; init; }
    [JsonPropertyName("models")] public IReadOnlyList<string> Models { get; init; } = [];
    [JsonPropertyName("byModel")] public IReadOnlyList<UsageByModel> ByModel { get; init; } = [];
}
