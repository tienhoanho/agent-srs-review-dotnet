using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace SrsReview.Infrastructure;

/// <summary>P3: push notification A2A, gửi ít nhất một lần, thử lại 3 lần; mất thì nền tảng đối soát bằng GetTask.</summary>
public sealed class PushNotifier(HttpClient http, int attempts = 3)
{
    public async Task SendAsync(string url, string token, JsonObject body, CancellationToken ct)
    {
        if (url.Length == 0)
        {
            return;
        }

        var json = body.ToJsonString();
        var trimmed = false;
        for (var n = 0; n < attempts; n++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(json, Encoding.UTF8),
                };
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/a2a+json");
                if (token.Length > 0)
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }

                using var r = await http.SendAsync(req, ct);
                // hợp đồng P3: 413 = thân quá 256 KB → rút gọn metadata, không gửi lại nguyên văn (một lần)
                if (r.StatusCode == HttpStatusCode.RequestEntityTooLarge && !trimmed && Trim(body) is { } shorter)
                {
                    json = shorter;
                    trimmed = true;
                    n--;
                    continue;
                }

                // 2xx: đã nhận; 400 / 401 / 404 / 413: dừng, không gửi lại
                if ((int)r.StatusCode < 500)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // lỗi mạng: thử lại
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // quá thời gian: thử lại
            }

            // giãn cách 1, 3, 5 giây giữa các lần (không chờ sau lần cuối)
            if (n < attempts - 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 + n * 2), ct);
            }
        }
    }

    /// <summary>Bỏ metadata (progress, usage, slotsWritten…): nền tảng giữ ảnh chụp usage trước đó, trạng thái vẫn đủ.</summary>
    private static string? Trim(JsonObject body)
    {
        if (body["statusUpdate"] is not JsonObject update || update["metadata"] is null)
        {
            return null;
        }

        var copy = (JsonObject)body.DeepClone();
        ((JsonObject)copy["statusUpdate"]!).Remove("metadata");
        return copy.ToJsonString();
    }
}
