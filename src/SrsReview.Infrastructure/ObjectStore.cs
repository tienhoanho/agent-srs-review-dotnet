using System.Net.Http.Headers;
using System.Security.Cryptography;
using SrsReview.Application;
using SrsReview.Domain;

namespace SrsReview.Infrastructure;

/// <summary>E1 / E2: GET / PUT qua URL ký sẵn của nền tảng; kiểm cỡ và sha256 khi tải.</summary>
public sealed class PresignedObjectStore(HttpClient http, long maxBytes = 50L << 20) : IObjectStore
{
    public async Task<byte[]> GetAsync(ObjectRef reference, CancellationToken ct)
    {
        if (reference.SizeBytes is > 0 and var declared && declared > maxBytes)
        {
            throw new AgentError("input_invalid", "INPUT-002", "read", "Tệp vượt cỡ cho phép");
        }

        HttpResponseMessage r;
        try
        {
            r = await http.GetAsync(reference.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new AgentError("input_invalid", "INPUT-003", "read", "Không tải được tệp", retryable: true);
        }

        using (r)
        {
            if (!r.IsSuccessStatusCode)
            {
                throw new AgentError("input_invalid", "INPUT-003", "read", $"Không tải được tệp (HTTP {(int)r.StatusCode})", retryable: true);
            }

            using var ms = new MemoryStream();
            try
            {
                await using var s = await r.Content.ReadAsStreamAsync(ct);
                var buf = new byte[81920];
                int n;
                while ((n = await s.ReadAsync(buf, ct)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > maxBytes)
                    {
                        throw new AgentError("input_invalid", "INPUT-002", "read", "Tệp vượt cỡ cho phép");
                    }
                }
            }
            catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new AgentError("input_invalid", "INPUT-003", "read", "Không tải được tệp", retryable: true);
            }

            var data = ms.ToArray();
            if (reference.Sha256 is { Length: > 0 } expected
                && !Convert.ToHexString(SHA256.HashData(data)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new AgentError("input_invalid", "INPUT-002", "read", "sha256 của tệp không khớp");
            }

            return data;
        }
    }

    public async Task PutAsync(string url, byte[] data, string mediaType, CancellationToken ct)
    {
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        HttpResponseMessage r;
        try
        {
            r = await http.PutAsync(url, content, ct);
        }
        catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw AgentError.Internal("Không ghi được đầu ra", retryable: true, stage: "publish");
        }

        using (r)
        {
            if ((int)r.StatusCode >= 300)
            {
                throw AgentError.Internal($"Không ghi được đầu ra (HTTP {(int)r.StatusCode})", retryable: true, stage: "publish");
            }
        }
    }
}
