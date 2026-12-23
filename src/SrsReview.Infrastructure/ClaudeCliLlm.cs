using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using SrsReview.Application;
using SrsReview.Domain;

namespace SrsReview.Infrastructure;

/// <summary>
/// directLlm providerType claude_cli: chạy Claude Code CLI một lần mỗi lời gọi (không công cụ, không MCP, không lưu phiên,
/// thư mục tạm rỗng, chỉ biến môi trường cần thiết). Prompt qua stdin; JSON Schema qua --json-schema. stderr có thể chứa
/// prompt nên không đọc, không log.
/// </summary>
public sealed partial class ClaudeCliLlm(string exe, string model, string token, string providerType, TimeSpan timeout) : ILlm
{
    // USER/LOGNAME: trên macOS CLI đọc đăng nhập từ Keychain theo tên người dùng; thiếu thì báo "Not logged in"
    private static readonly string[] PassEnv = ["PATH", "HOME", "USER", "LOGNAME", "LANG", "LC_ALL", "TMPDIR", "CLAUDE_CONFIG_DIR"];

    public string Model => model;
    public string Via => "direct";

    public static string Find()
    {
        var name = Environment.GetEnvironmentVariable("AGENT_CLAUDE_CLI") is { Length: > 0 } n ? n : "claude";
        if (Path.IsPathRooted(name))
        {
            return File.Exists(name) ? name : "";
        }

        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists) ?? "";
    }

    public async Task<LlmAnswer> AskAsync(LlmRequest request, CancellationToken ct)
    {
        var cwd = Directory.CreateTempSubdirectory("srs-cli-");
        var watch = Stopwatch.StartNew();
        UsageByModel Failed() => new() { Model = model, Via = Via, ProviderType = providerType, FailedCalls = 1, DurationMs = watch.ElapsedMilliseconds };
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = cwd.FullName,
            };
            foreach (var a in new[] { "-p", "--output-format", "json", "--tools", "", "--strict-mcp-config", "--no-session-persistence",
                                      "--json-schema", request.Schema.GetRawText(), "--system-prompt", request.System, "--model", model })
            {
                psi.ArgumentList.Add(a);
            }

            psi.Environment.Clear();
            foreach (var k in PassEnv)
            {
                if (Environment.GetEnvironmentVariable(k) is { Length: > 0 } v)
                {
                    psi.Environment[k] = v;
                }
            }

            if (token.Length > 0)
            {
                psi.Environment[token.StartsWith("sk-ant-oat", StringComparison.Ordinal) ? "CLAUDE_CODE_OAUTH_TOKEN" : "ANTHROPIC_API_KEY"] = token;
            }
            else
            {
                foreach (var k in new[] { "CLAUDE_CODE_OAUTH_TOKEN", "ANTHROPIC_API_KEY" })
                {
                    if (Environment.GetEnvironmentVariable(k) is { Length: > 0 } v)
                    {
                        psi.Environment[k] = v;
                    }
                }
            }

            using var p = Process.Start(psi) ?? throw new LlmException(LlmErrorKind.Unavailable, "CLI-502", "không chạy được Claude CLI", Failed());
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(timeout);
            var stdout = p.StandardOutput.ReadToEndAsync(timer.Token);
            var stderr = p.StandardError.ReadToEndAsync(timer.Token); // đọc để không nghẽn ống, không dùng
            await p.StandardInput.WriteAsync(request.User);
            p.StandardInput.Close();
            try
            {
                await p.WaitForExitAsync(timer.Token);
            }
            catch (OperationCanceledException)
            {
                p.Kill(true);
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                throw new LlmException(LlmErrorKind.Unavailable, "CLI-504", $"Claude CLI quá {timeout.TotalSeconds:0} s", Failed());
            }

            var output = await stdout;
            _ = await stderr;
            JsonElement res;
            try
            {
                using var doc = JsonDocument.Parse(output);
                res = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new LlmException(LlmErrorKind.Unavailable, $"CLI-EXIT-{p.ExitCode}", "Claude CLI không trả đối tượng kết quả", Failed());
            }

            var isError = res.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True;
            if (isError || p.ExitCode != 0)
            {
                var text = res.TryGetProperty("result", out var rt) ? rt.ToString() : "";
                throw new LlmException(AuthRe().IsMatch(text) ? LlmErrorKind.Auth : LlmErrorKind.Unavailable, $"CLI-EXIT-{p.ExitCode}", "Claude CLI lỗi", Failed());
            }

            long N(string k) => res.TryGetProperty("usage", out var u) && u.TryGetProperty(k, out var x) && x.TryGetInt64(out var v) ? v : 0;
            var models = res.TryGetProperty("modelUsage", out var mu) && mu.ValueKind == JsonValueKind.Object ? mu.EnumerateObject().Select(m => m.Name).ToList() : [];
            var session = res.TryGetProperty("session_id", out var sid) ? sid.ToString() : $"cli-{Guid.NewGuid():N}";
            var used = new UsageByModel
            {
                Model = models.Count == 1 ? models[0] : model,
                Via = Via,
                ProviderType = providerType,
                Calls = 1,
                InputTokens = N("input_tokens"),
                OutputTokens = N("output_tokens"),
                CacheReadTokens = N("cache_read_input_tokens"),
                CacheCreationTokens = N("cache_creation_input_tokens"),
                DurationMs = watch.ElapsedMilliseconds,
                RequestIds = [session.Length > 200 ? session[..200] : session],
            };
            if (res.TryGetProperty("structured_output", out var so) && so.ValueKind == JsonValueKind.Object)
            {
                return new LlmAnswer(so.Clone(), used);
            }

            return new LlmAnswer(LlmJson.Parse(res.TryGetProperty("result", out var r) ? r.ToString() : "", used), used);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            throw new LlmException(LlmErrorKind.Unavailable, "CLI-502", e.GetType().Name, Failed());
        }
        finally
        {
            try
            {
                cwd.Delete(true);
            }
            catch (IOException)
            {
                // thư mục tạm: bỏ qua
            }
        }
    }

    [GeneratedRegex("401|invalid api key|authentication|oauth token|not logged in|please run /login", RegexOptions.IgnoreCase)]
    private static partial Regex AuthRe();
}
