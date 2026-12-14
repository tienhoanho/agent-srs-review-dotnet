using System.Text.Json.Nodes;

namespace SrsReview.Application;

public sealed record InputFile(string Key, string Name, string Format, ObjectRef Ref);

/// <summary>Phần của <c>ar.run.v1</c> mà use case cần. Giữ nguyên JSON gốc để không mất trường lạ.</summary>
public sealed class RunCommand(JsonObject raw)
{
    public JsonObject Raw { get; } = raw;

    public string AgentCode => Str(Raw["agentCode"]);
    public string AgentVersion => Str(Raw["agentVersion"]);
    public JsonObject Correlation => Raw["correlation"] as JsonObject ?? [];
    public string CommandId => Str(Correlation["commandId"]);
    public string JobId => Str(Correlation["jobId"]);
    public string Mode => Str(Correlation["mode"]) is { Length: > 0 } m ? m : "review";
    public JsonObject? Execution => Raw["execution"] as JsonObject;
    public JsonObject? DirectLlm => Raw["directLlm"] as JsonObject;
    public string? ErrorUrl => (Raw["errorOutput"] as JsonObject)?["url"]?.GetValue<string>();

    public IReadOnlyDictionary<string, string> Options =>
        (Raw["options"] as JsonObject ?? []).ToDictionary(kv => kv.Key, kv => kv.Value switch
        {
            JsonValue v => v.ToString(),
            null => "",
            var n => n.ToJsonString(),
        });

    /// <summary>{commandId, agentCode, agentVersion}: phong bì khoá của directLlm phải đúng lượt này.</summary>
    public IReadOnlyDictionary<string, string> Bind => new Dictionary<string, string>
    {
        ["commandId"] = CommandId,
        ["agentCode"] = AgentCode,
        ["agentVersion"] = AgentVersion,
    };

    public InputFile? File(string key)
    {
        foreach (var node in Raw["inputs"] as JsonArray ?? [])
        {
            if (node is JsonObject input && Str(input["key"]) == key && input["files"] is JsonArray { Count: > 0 } files
                && files[0] is JsonObject f && f["ref"] is JsonObject r)
            {
                return new InputFile(key, Str(f["name"]), Str(f["format"]).ToLowerInvariant(),
                    new ObjectRef(Str(r["url"]), r["sha256"]?.GetValue<string>(), r["sizeBytes"]?.GetValue<long>()));
            }
        }

        return null;
    }

    public string? SlotUrl(string name)
    {
        foreach (var node in (Raw["output"] as JsonObject)?["slots"] as JsonArray ?? [])
        {
            if (node is JsonObject s && Str(s["name"]) == name)
            {
                return Str(s["url"]);
            }
        }

        return null;
    }

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "";
}
