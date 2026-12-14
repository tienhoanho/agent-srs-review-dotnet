using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SrsReview.Domain;

namespace SrsReview.Infrastructure;

/// <summary>
/// Khoá RSA bí mật của agent để mở directLlm.credential (phong bì RSA-OAEP-256+A256GCM).
/// Bố cục: wrapped CEK (k byte) ‖ IV 12 byte ‖ thân ‖ tag 16 byte, base64url; AAD = "RSA-OAEP-256+A256GCM:" + keyId.
/// keyId = JWK thumbprint (RFC 7638) nếu không đặt. Bản rõ không log, không lưu, xoá khỏi bộ nhớ ngay sau khi đọc.
/// </summary>
public sealed class DirectKey : IDisposable
{
    public const string Alg = "RSA-OAEP-256+A256GCM";
    private const int IvBytes = 12;
    private const int TagBytes = 16;
    private readonly RSA _rsa;

    public DirectKey(string privatePem, string keyId = "")
    {
        _rsa = RSA.Create();
        _rsa.ImportFromPem(privatePem);
        if (_rsa.KeySize < 3072)
        {
            throw new ArgumentException("khoá directLlm phải là RSA ≥ 3072 bit");
        }

        var p = _rsa.ExportParameters(false);
        N = B64Url(p.Modulus!);
        E = B64Url(p.Exponent!);
        KeyId = keyId.Length > 0 ? keyId : B64Url(SHA256.HashData(Encoding.UTF8.GetBytes($"{{\"e\":\"{E}\",\"kty\":\"RSA\",\"n\":\"{N}\"}}")));
    }

    public string KeyId { get; }
    public string N { get; }
    public string E { get; }

    public static DirectKey? FromEnvironment()
    {
        var path = Environment.GetEnvironmentVariable("AGENT_LLM_PRIVATE_KEY_FILE") ?? "";
        return path.Length == 0 ? null : new DirectKey(File.ReadAllText(path), Environment.GetEnvironmentVariable("AGENT_LLM_KEY_ID") ?? "");
    }

    /// <summary>Mở phong bì → apiKey; kiểm keyId, alg, commandId / agentCode / agentVersion và exp.</summary>
    public string Open(JsonElement credential, IReadOnlyDictionary<string, string> bind, DateTimeOffset now)
    {
        string Str(string name) => credential.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        if (Str("keyId") != KeyId)
        {
            throw Bad("Phong bì khoá AI không dành cho khoá của agent này");
        }

        if (Str("alg") != Alg)
        {
            throw Bad("Không mở được phong bì khoá AI");
        }

        byte[] plain;
        try
        {
            plain = Decrypt(Str("ciphertext"));
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            throw Bad("Không mở được phong bì khoá AI");
        }

        try
        {
            using var doc = JsonDocument.Parse(plain);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("apiKey", out var key) || key.GetString() is not { Length: > 0 } apiKey)
            {
                throw Bad("Phong bì khoá AI thiếu apiKey");
            }

            foreach (var (k, v) in bind)
            {
                if (!root.TryGetProperty(k, out var x) || x.ToString() != v)
                {
                    throw Bad("Phong bì khoá AI không thuộc lượt chạy / phiên bản agent này");
                }
            }

            if (!root.TryGetProperty("exp", out var exp) || !DateTimeOffset.TryParse(exp.GetString(), out var expires))
            {
                throw Bad("Phong bì khoá AI thiếu hạn");
            }

            if (expires <= now)
            {
                throw Bad("Phong bì khoá AI đã hết hạn");
            }

            return apiKey;
        }
        catch (JsonException)
        {
            throw Bad("Bản rõ phong bì khoá AI không phải JSON");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private byte[] Decrypt(string ciphertext)
    {
        var raw = B64UrlDecode(ciphertext);
        var k = _rsa.KeySize / 8;
        if (raw.Length < k + IvBytes + TagBytes)
        {
            throw new FormatException("ciphertext too short");
        }

        var cek = _rsa.Decrypt(raw.AsSpan(0, k).ToArray(), RSAEncryptionPadding.OaepSHA256);
        try
        {
            if (cek.Length != 32)
            {
                throw new CryptographicException("bad content key");
            }

            var iv = raw.AsSpan(k, IvBytes);
            var body = raw.AsSpan(k + IvBytes, raw.Length - k - IvBytes - TagBytes);
            var tag = raw.AsSpan(raw.Length - TagBytes);
            var plain = new byte[body.Length];
            using var gcm = new AesGcm(cek, TagBytes);
            gcm.Decrypt(iv, body, tag, plain, Encoding.ASCII.GetBytes($"{Alg}:{KeyId}"));
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cek);
        }
    }

    /// <summary>Dán phong bì (dùng cho test và công cụ dev; nền tảng tự làm việc này).</summary>
    public static string Seal(byte[] secret, RSA publicKey, string keyId)
    {
        var cek = RandomNumberGenerator.GetBytes(32);
        var iv = RandomNumberGenerator.GetBytes(IvBytes);
        var body = new byte[secret.Length];
        var tag = new byte[TagBytes];
        using (var gcm = new AesGcm(cek, TagBytes))
        {
            gcm.Encrypt(iv, secret, body, tag, Encoding.ASCII.GetBytes($"{Alg}:{keyId}"));
        }

        var wrapped = publicKey.Encrypt(cek, RSAEncryptionPadding.OaepSHA256);
        return B64Url([.. wrapped, .. iv, .. body, .. tag]);
    }

    public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] B64UrlDecode(string s)
    {
        var t = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(t + new string('=', (4 - t.Length % 4) % 4));
    }

    private static AgentError Bad(string detail) => AgentError.BadCommand(detail);

    public void Dispose() => _rsa.Dispose();
}
