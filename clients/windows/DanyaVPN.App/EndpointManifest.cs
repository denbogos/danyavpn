using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DanyaVPN;

public sealed record VerifiedEndpoint(long Seq, string Host, int Port, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

/// <summary>
/// Проверка подписанного ECDSA P-256 манифеста endpoint.json и безопасная замена хоста доверенного профиля сервера DanyaVPN.
/// Резервные профили (Резерв / Backup) не перезаписываются.
/// При пустых EndpointManifestUrl/EndpointPublicKey сетевых обращений нет.
/// </summary>
public static partial class EndpointManifest
{
    public static string HostkeyRealitySha256 => BuildConfig.HostkeyRealitySha256;
    const int MaxManifestBytes = 16 * 1024;
    static readonly Regex DnsName = MyDnsRegex();

    [GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+$")]
    private static partial Regex MyDnsRegex();

    static bool MatchesTrustedPin(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(HostkeyRealitySha256) || string.IsNullOrWhiteSpace(candidate)) return false;
        foreach (var part in HostkeyRealitySha256.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(candidate, part, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool IsTrustedHostkey(Link? link)
    {
        if (string.IsNullOrEmpty(HostkeyRealitySha256)) return false;
        if (link is null || string.IsNullOrEmpty(link.Host) || link.Proto != "vless" || link.Q("security") != "reality")
            return false;
        var pbkHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(link.Q("pbk")))).ToLowerInvariant();
        return MatchesTrustedPin(pbkHash);
    }

    public static bool IsValidEndpointHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 253) return false;
        if (IPAddress.TryParse(value, out var ip))
        {
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
            if (!string.Equals(ip.ToString(), value, StringComparison.Ordinal)) return false;
            var b = ip.GetAddressBytes();
            if (b[0] is 0 or 10 or 127 || b[0] >= 224) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 172 && b[1] is >= 16 and <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            return true;
        }
        if (value.All(c => char.IsAsciiDigit(c) || c == '.')) return false;
        return DnsName.IsMatch(value);
    }

    public static VerifiedEndpoint Verify(string json, string publicKeySpkiB64, long minSeq, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Пустой endpoint.json.");
        if (string.IsNullOrWhiteSpace(publicKeySpkiB64)) throw new InvalidDataException("Пустой публичный ключ SPKI.");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) || schema.GetInt32() != 1)
            throw new InvalidDataException("Неверная схема манифеста (ожидается schema=1).");

        var payloadB64 = root.TryGetProperty("payload", out var pe) ? pe.GetString() ?? "" : "";
        var sigB64 = root.TryGetProperty("signature", out var se) ? se.GetString() ?? "" : "";
        var keyId = root.TryGetProperty("keyId", out var ke) ? ke.GetString() ?? "" : "";
        if (payloadB64.Length == 0 || sigB64.Length == 0 || keyId.Length == 0)
            throw new InvalidDataException("Неполная оболочка endpoint.json.");

        var spki = Convert.FromBase64String(publicKeySpkiB64.Trim());
        var expectedKeyId = Convert.ToHexString(SHA256.HashData(spki))[..16].ToLowerInvariant();
        if (!string.Equals(keyId, expectedKeyId, StringComparison.Ordinal))
            throw new InvalidDataException($"Несовпадение keyId: {keyId}.");

        var payloadBytes = Convert.FromBase64String(payloadB64);
        var sigBytes = Convert.FromBase64String(sigB64);

        using (var ec = ECDsa.Create())
        {
            ec.ImportSubjectPublicKeyInfo(spki, out var bytesRead);
            if (bytesRead != spki.Length) throw new InvalidDataException("Лишние байты в SPKI ключе.");
            if (!ec.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                throw new InvalidDataException("Подпись ECDSA не прошла проверку.");
        }

        using var payloadDoc = JsonDocument.Parse(payloadBytes);
        var p = payloadDoc.RootElement;
        if (p.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Неверный payload.");

        var seq = p.GetProperty("seq").GetInt64();
        if (seq <= 0 || seq <= minSeq) throw new InvalidDataException($"Откат или неверный seq: {seq}.");

        var styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        var issuedAt = DateTimeOffset.Parse(p.GetProperty("issuedAt").GetString() ?? "", CultureInfo.InvariantCulture, styles);
        var expiresAt = DateTimeOffset.Parse(p.GetProperty("expiresAt").GetString() ?? "", CultureInfo.InvariantCulture, styles);
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (expiresAt <= issuedAt) throw new InvalidDataException("expiresAt <= issuedAt.");
        if (now > expiresAt) throw new InvalidDataException("Срок действия endpoint.json истёк.");

        var host = p.GetProperty("host").GetString() ?? "";
        if (!IsValidEndpointHost(host)) throw new InvalidDataException($"Недопустимый host: {host}.");

        var port = p.GetProperty("port").GetInt32();
        if (port is < 1 or > 65535) throw new InvalidDataException($"Недопустимый port: {port}.");

        if (string.IsNullOrEmpty(HostkeyRealitySha256))
            throw new InvalidDataException("EndpointManifest отключён в публичной сборке.");
        var pin = p.GetProperty("realityPbkSha256").GetString() ?? "";
        if (!MatchesTrustedPin(pin))
            throw new InvalidDataException("Несовпадение realityPbkSha256.");

        return new VerifiedEndpoint(seq, host, port, issuedAt, expiresAt);
    }

    public static bool IsReserveProfile(string? name, string? rawLink)
    {
        static bool HasReserveTag(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var low = text.ToLowerInvariant();
            return low.Contains("резерв") || low.Contains("backup");
        }
        if (HasReserveTag(name)) return true;
        if (string.IsNullOrEmpty(rawLink)) return false;
        var hash = rawLink.IndexOf('#');
        if (hash < 0 || hash + 1 >= rawLink.Length) return false;
        try { return HasReserveTag(Uri.UnescapeDataString(rawLink[(hash + 1)..])); }
        catch { return HasReserveTag(rawLink[(hash + 1)..]); }
    }

    public static string RewriteHost(string rawVless, string newHost, int newPort)
    {
        var link = Link.Parse(rawVless);
        if (!IsTrustedHostkey(link)) throw new InvalidOperationException("Ссылка не является доверенным профилем DanyaVPN.");
        if (!IsValidEndpointHost(newHost) || newPort is < 1 or > 65535) throw new InvalidOperationException("Недопустимый адрес или порт.");

        var schemeEnd = rawVless.IndexOf("://", StringComparison.Ordinal);
        var at = rawVless.IndexOf('@', schemeEnd + 3);
        if (schemeEnd < 0 || at < 0) throw new FormatException("Неверный формат ссылки vless://.");

        var end = rawVless.Length;
        foreach (var sep in new[] { '?', '#', '/' })
        {
            var idx = rawVless.IndexOf(sep, at + 1);
            if (idx >= 0 && idx < end) end = idx;
        }
        var updated = $"{rawVless[..(at + 1)]}{newHost}:{newPort.ToString(CultureInfo.InvariantCulture)}{rawVless[end..]}";
        var check = Link.Parse(updated);
        if (!IsTrustedHostkey(check) || check.Host != newHost || check.Port != newPort)
            throw new InvalidOperationException("Проверка обновлённой ссылки DanyaVPN не пройдена.");
        return updated;
    }

    public static async Task<bool> FetchAndApplyAsync(AppSettings settings, CancellationToken ct = default)
    {
        var urlText = settings.EndpointManifestUrl.Trim();
        var pubKey = settings.EndpointPublicKey.Trim();
        if (urlText.Length == 0 || pubKey.Length == 0) return false;
        if (!Uri.TryCreate(urlText, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("EndpointManifestUrl должен использовать HTTPS.");

        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8)
        };
        using var http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = MaxManifestBytes
        };
        using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int n;
        while ((n = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > MaxManifestBytes) throw new InvalidDataException("endpoint.json превышает лимит 16 КиБ.");
            ms.Write(buf, 0, n);
        }

        var minSeq = settings.EndpointSeq > 0 ? settings.EndpointSeq - 1 : 0;
        var endpoint = Verify(Encoding.UTF8.GetString(ms.ToArray()), pubKey, minSeq);
        if (endpoint.Seq == settings.EndpointSeq) return false;
        bool changed = false;
        foreach (var s in settings.Servers)
        {
            Link parsed;
            try { parsed = Link.Parse(s.Link); } catch { continue; }
            if (!IsTrustedHostkey(parsed)) continue;
            if (IsReserveProfile(s.Name, s.Link)) continue;
            if (string.Equals(parsed.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase) && parsed.Port == endpoint.Port)
                continue;
            var oldLink = s.Link;
            var newLink = RewriteHost(oldLink, endpoint.Host, endpoint.Port);
            s.Link = newLink;
            if (settings.Selected == oldLink) settings.Selected = newLink;
            settings.RemovePing(oldLink);
            changed = true;
        }

        settings.EndpointSeq = endpoint.Seq;
        settings.Save();
        return changed;
    }
}
