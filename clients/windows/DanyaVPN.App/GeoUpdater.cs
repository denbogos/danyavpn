using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DanyaVPN;

/// <summary>
/// Автообновление гео-баз (geoip.dat и geosite.dat) из runetfreedom для публичной сборки.
/// Проверяет .sha256sum и прогоняет xray.exe -test перед атомарной заменой.
/// </summary>
internal static class GeoUpdater
{
    const long MaxIpBytes = 64L * 1024 * 1024;
    const long MaxSiteBytes = 128L * 1024 * 1024;
    const int MaxSumBytes = 4096;

    const string RfGeoip = "https://raw.githubusercontent.com/runetfreedom/russia-v2ray-rules-dat/release/geoip.dat";
    const string RfGeosite = "https://raw.githubusercontent.com/runetfreedom/russia-v2ray-rules-dat/release/geosite.dat";

    static HttpClient CreateClient()
    {
        var http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(12),
        })
        {
            Timeout = TimeSpan.FromMinutes(3),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DanyaVPN-Windows");
        return http;
    }

    public static bool IsValidHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    public static async Task<(bool updated, string message)> UpdateAsync(AppSettings settings, string coreDir, CancellationToken ct = default)
    {
        if (BuildConfig.IsPersonal)
            return (false, "Базы обновляются с сервера DanyaVPN через «Проверить обновления»");

        using var http = CreateClient();
        var wantIp = ExtractSha256(await DownloadBytesAsync(http, RfGeoip + ".sha256sum", MaxSumBytes, ct).ConfigureAwait(false));
        var wantSite = ExtractSha256(await DownloadBytesAsync(http, RfGeosite + ".sha256sum", MaxSumBytes, ct).ConfigureAwait(false));
        var combinedId = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(wantIp + wantSite)))[..16].ToLowerInvariant();
        if (string.Equals(settings.GeoVersion, combinedId, StringComparison.OrdinalIgnoreCase)
            && GeoAssets.IsRunetfreedomActive(coreDir))
        {
            settings.GeoUpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            settings.Save();
            return (false, "Базы маршрутизации актуальны");
        }

        var geoipBytes = await DownloadBytesAsync(http, RfGeoip, MaxIpBytes, ct).ConfigureAwait(false);
        var geositeBytes = await DownloadBytesAsync(http, RfGeosite, MaxSiteBytes, ct).ConfigureAwait(false);
        if (geoipBytes.Length == 0 || geositeBytes.Length == 0)
            throw new InvalidDataException("Скачаны пустые файлы гео-баз.");

        var gotIp = Convert.ToHexString(SHA256.HashData(geoipBytes));
        var gotSite = Convert.ToHexString(SHA256.HashData(geositeBytes));
        if (!string.Equals(gotIp, wantIp, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(gotSite, wantSite, StringComparison.OrdinalIgnoreCase))
        {
            throw new CryptographicException("Контрольная сумма SHA-256 гео-баз не совпала.");
        }

        var xrayExe = Path.Combine(coreDir, "xray.exe");
        if (File.Exists(xrayExe))
        {
            await ValidateWithXrayAsync(xrayExe, geoipBytes, geositeBytes, checkRunetfreedom: true, ct).ConfigureAwait(false);
        }

        GeoAssets.PublishPair(coreDir, geoipBytes, geositeBytes, "runetfreedom");
        settings.GeoVersion = combinedId;
        settings.GeoUpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        settings.Save();
        return (true, $"Базы обновлены (runetfreedom, {(geoipBytes.Length + geositeBytes.Length) / 1048576.0:0.0} МБ)");
    }

    static string ExtractSha256(byte[] raw)
    {
        var text = Encoding.UTF8.GetString(raw).Trim();
        var m = Regex.Match(text, @"\b([0-9a-fA-F]{64})\b");
        if (!m.Success) throw new InvalidDataException("Не удалось прочитать SHA-256 из .sha256sum.");
        return m.Groups[1].Value.ToUpperInvariant();
    }

    static async Task<byte[]> DownloadBytesAsync(HttpClient http, string url, long maxBytes, CancellationToken ct)
    {
        if (!IsValidHttpsUrl(url)) throw new InvalidOperationException("Разрешены только HTTPS URL.");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(http.Timeout);
        ct = budget.Token;
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is long cl && cl > maxBytes)
            throw new InvalidDataException($"Файл превышает лимит {maxBytes / 1048576} МБ.");
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        // Avoid doubling the allocation for large known-length .dat files.
        using var ms = new MemoryStream((int)Math.Max(0, resp.Content.Headers.ContentLength ?? 0));
        var buf = new byte[65536];
        int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > maxBytes) throw new InvalidDataException("Превышен размер файла гео-баз.");
            ms.Write(buf, 0, n);
        }
        return ms.Length == ms.Capacity ? ms.GetBuffer() : ms.ToArray();
    }

    static async Task ValidateWithXrayAsync(string xrayExe, byte[] geoip, byte[] geosite, bool checkRunetfreedom, CancellationToken ct)
    {
        var stage = Path.Combine(Path.GetTempPath(), "danyavpn-geotest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(stage, "geoip.dat"), geoip, ct).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(stage, "geosite.dat"), geosite, ct).ConfigureAwait(false);

            var domains = new JsonArray("geosite:category-ru");
            if (checkRunetfreedom) domains.Add("geosite:ru-available-only-inside");

            var cfg = new JsonObject
            {
                ["outbounds"] = new JsonArray(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" }),
                ["routing"] = new JsonObject
                {
                    ["rules"] = new JsonArray(
                        new JsonObject { ["type"] = "field", ["ip"] = new JsonArray("geoip:private", "geoip:ru"), ["outboundTag"] = "direct" },
                        new JsonObject { ["type"] = "field", ["domain"] = domains, ["outboundTag"] = "direct" }
                    ),
                },
            };

            var psi = new ProcessStartInfo(xrayExe, "run -test -format json -c stdin:")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.Environment["XRAY_LOCATION_ASSET"] = stage;
            using var proc = Process.Start(psi) ?? throw new IOException("Не удалось запустить xray.exe");
            await proc.StandardInput.WriteAsync(cfg.ToJsonString()).ConfigureAwait(false);
            proc.StandardInput.Close();
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var err = await stderrTask.ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            if (proc.ExitCode != 0)
                throw new InvalidDataException("Новые базы не прошли проверку Xray: " + err.Trim());
        }
        finally
        {
            try { Directory.Delete(stage, true); } catch { }
        }
    }
}
