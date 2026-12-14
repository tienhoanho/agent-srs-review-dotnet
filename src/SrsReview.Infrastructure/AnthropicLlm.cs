using System.Diagnostics;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using SrsReview.Application;
using SrsReview.Domain;

namespace SrsReview.Infrastructure;

/// <summary>
/// directLlm providerType anthropic_api: gọi Messages API bằng SDK chính thức của Anthropic, structured output theo JSON schema.
/// Khoá API là khoá đã mở từ phong bì của lượt chạy. Với model có hỗ trợ, bật fallback phía server khi bị từ chối.
/// </summary>
public sealed class AnthropicLlm : ILlm
{
    private static readonly HashSet<string> FallbackModels = ["claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5", "claude-fable-5-2", "claude-fable-5-1"];
    private readonly AnthropicClient _client;
    private readonly string _providerType;
    private readonly int _maxTokens;
    private readonly string _effort;
    private readonly bool _fallbacks;

    public AnthropicLlm(string apiKey, string baseUrl, string model, string providerType, int maxTokens, int retries, TimeSpan timeout, string effort)
    {
        var official = baseUrl.Length == 0 || baseUrl.StartsWith("https://api.anthropic.com", StringComparison.Ordinal);
        _client = official
            ? new AnthropicClient { ApiKey = apiKey, MaxRetries = retries, Timeout = timeout }
            : new AnthropicClient { ApiKey = apiKey, BaseUrl = baseUrl, MaxRetries = retries, Timeout = timeout };

        Model = model;
        _providerType = providerType;
        _maxTokens = maxTokens;
        _effort = effort;
        _fallbacks = official && FallbackModels.Contains(model);
    }

    public string Model { get; }
    public string Via => "direct";

    public async Task<LlmAnswer> AskAsync(LlmRequest request, CancellationToken ct)
    {
        var schema = request.Schema.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        var parameters = new MessageCreateParams
        {
            Model = Model,
            MaxTokens = Math.Min(request.MaxTokens, _maxTokens),
            System = new List<BetaTextBlockParam> { new() { Text = request.System, CacheControl = new BetaCacheControlEphemeral() } },
            Messages = [new BetaUserMessageParam { Content = request.User }],
            OutputConfig = new BetaOutputConfig
            {
                Effort = _effort switch { "low" => Effort.Low, "medium" => Effort.Medium, "max" => Effort.Max, "xhigh" => Effort.Xhigh, _ => Effort.High },
                Format = new BetaJsonOutputFormat { Schema = schema },
            },
        };
        if (_fallbacks)
        {
            parameters = parameters with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };
        }

        var watch = Stopwatch.StartNew();
        UsageByModel Failed() => new() { Model = Model, Via = Via, ProviderType = _providerType, FailedCalls = 1, DurationMs = watch.ElapsedMilliseconds };
        BetaMessage message;
        try
        {
            message = await _client.Beta.Messages.Create(parameters, ct);
        }
        catch (AnthropicUnauthorizedException)
        {
            throw new LlmException(LlmErrorKind.Auth, "HTTP-401", "nhà cung cấp từ chối khoá", Failed());
        }
        catch (AnthropicForbiddenException)
        {
            throw new LlmException(LlmErrorKind.Auth, "HTTP-403", "nhà cung cấp từ chối khoá", Failed());
        }
        catch (AnthropicContentTooLargeException)
        {
            throw new LlmException(LlmErrorKind.TooLarge, "HTTP-413", "vượt giới hạn thân", Failed());
        }
        catch (AnthropicBadRequestException e) when (e.Message.Contains("too long", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("context", StringComparison.OrdinalIgnoreCase))
        {
            throw new LlmException(LlmErrorKind.TooLarge, "HTTP-400", "vượt ngữ cảnh của model", Failed());
        }
        catch (AnthropicBadRequestException)
        {
            throw new LlmException(LlmErrorKind.BadAnswer, "HTTP-400", "yêu cầu bị từ chối", Failed());
        }
        catch (Exception e) when (e is AnthropicServiceException or AnthropicIOException or HttpRequestException
                                       || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new LlmException(LlmErrorKind.Unavailable, "LLM-UNAVAILABLE", e.GetType().Name, Failed());
        }

        var u = message.Usage;
        var used = new UsageByModel
        {
            Model = message.Model.Raw() is { Length: > 0 } m ? m : Model,
            Via = Via,
            ProviderType = _providerType,
            Calls = 1,
            InputTokens = u.InputTokens,
            OutputTokens = u.OutputTokens,
            CacheReadTokens = u.CacheReadInputTokens ?? 0,
            CacheCreationTokens = u.CacheCreationInputTokens ?? 0,
            DurationMs = watch.ElapsedMilliseconds,
            RequestIds = [message.ID],
        };
        var stop = message.StopReason?.Raw();
        if (stop is "refusal" or "max_tokens")
        {
            throw new LlmException(LlmErrorKind.BadAnswer, $"AI dừng: {stop}", $"AI dừng: {stop}", used);
        }

        var text = string.Concat(message.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        return new LlmAnswer(LlmJson.Parse(text, used), used);
    }
}
