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
                if ((int)r.StatusCode < 500)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // thử lại
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                // quá thời gian: thử lại
            }

            await Task.Delay(TimeSpan.FromSeconds(1 + n * 2), ct);
        }
    }
}
