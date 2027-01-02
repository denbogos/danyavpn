using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace DanyaVPN;

/// <summary>
/// Замеры. Пинг серверов — временный xray.exe с SOCKS-входом на каждый сервер; после замера процесс завершается.
/// Работает и при включённом VPN: соединения временного Xray привязаны к настоящему сетевому адаптеру (мимо туннеля),
/// поэтому меряется прямой путь до каждого сервера — как если бы вы к нему подключились.
/// </summary>
public static class Probe
{
    public const string TestUrl = "https://www.gstatic.com/generate_204";
    const int BasePort = 20100;

    /// <summary>Пинг серверов: ссылка → мс (-1 — нет связи).</summary>
    // All probe clients use the same local ports. Never start overlapping instances.
    static readonly SemaphoreSlim ProbeGate = new(1,1);

    public static async Task<Dictionary<string, long>> PingAll(IList<string> rawLinks, CancellationToken ct = default, Action<int>? progress = null)
    {
        await ProbeGate.WaitAsync(ct);
        try { return await Measure(rawLinks,ct,progress); }
        finally { ProbeGate.Release(); }
    }

    static async Task<Dictionary<string,long>> Measure(IList<string> rawLinks,CancellationToken ct,Action<int>? progress)
    {
        var res = new Dictionary<string, long>();
        var links = new List<Link>();
        var raws = new List<string>();
        foreach (var r in rawLinks.Distinct())
        {
            try { links.Add(Link.Parse(r)); raws.Add(r); } catch { res[r] = -1; }
        }
        if (res.Count > 0) progress?.Invoke(res.Count); if (links.Count == 0) return res;
        var nic = PhysicalNic();
        // По 40 серверов за раз — короче конфиг; не больше 6 одновременных проверок (без «шторма» соединений)
        for (int start = 0; start < links.Count; start += 40)
        {
            ct.ThrowIfCancellationRequested();
            var part = links.Skip(start).Take(40).ToList();
            var partRaw = raws.Skip(start).Take(40).ToList();
            var cfg = XrayConfig.Probe(part, BasePort);
            if (nic is not null)
                foreach (var ob in cfg["outbounds"]!.AsArray().OfType<JsonObject>())
                {
                    var ss = ob["streamSettings"] as JsonObject ?? new JsonObject();
                    var so = ss["sockopt"] as JsonObject ?? new JsonObject();
                    so["interface"] = nic;
                    ss["sockopt"] = so;
                    ob["streamSettings"] = ss;
                }
            using var p = StartXray(cfg);
            try
            {
                // Ждём, пока поднимется первый вход
                for (int i = 0; i < 40 && !p.HasExited && !PortOpen(BasePort); i++) await Task.Delay(100, ct);
                if (p.HasExited)
                {
                    // Конфиг целиком не принят (какая-то ссылка «ломает» ядро) — проверяем по одному
                    if (part.Count == 1) { res[partRaw[0]] = -1; progress?.Invoke(res.Count); }
                    else foreach (var raw in partRaw) { ct.ThrowIfCancellationRequested(); res[raw] = (await Measure([raw],ct,null)).GetValueOrDefault(raw, -1); progress?.Invoke(res.Count); }
                    continue;
                }
                using var sem = new SemaphoreSlim(6);
                var tasks = part.Select(async (_, i) =>
                {
                    await sem.WaitAsync(ct);
                    try { var ms = await Latency(BasePort + i, ct); lock (res) { res[partRaw[i]] = ms; progress?.Invoke(res.Count); } }
                    finally { sem.Release(); }
                }).ToList();
                await Task.WhenAll(tasks);
            }
            finally
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
            }
        }
        return res;
    }

    internal const string FallbackUrl = "https://www.cloudflare.com/cdn-cgi/trace";
    internal readonly record struct HealthResult(long Ms, string Detail);

    internal static async Task<HealthResult> LinkHealth(
        Func<string, CancellationToken, Task<int>> request, CancellationToken ct)
    {
        async Task<HealthResult> CheckEndpoint(string url, int expected)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var status = await request(url, ct).ConfigureAwait(false);
                return status == expected
                    ? new(Math.Max(1, sw.ElapsedMilliseconds), "")
                    : new(-1, $"HTTP {status}");
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new(-1, CheckError(e));
            }
        }

        var primary = await CheckEndpoint(TestUrl, 204).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return primary.Ms > 0 ? primary : await CheckEndpoint(FallbackUrl, 200).ConfigureAwait(false);
    }

    internal static async Task<HealthResult> LinkHealth(int port, CancellationToken ct)
    {
        using var http = Client(port, TimeSpan.FromSeconds(5), allowRedirects: false);

        async Task<HealthResult> CheckWarmEndpoint(string url, int expected)
        {
            try
            {
                using var warm = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                var warmStatus = (int)warm.StatusCode;
                if (warmStatus != expected)
                    return new(-1, $"HTTP {warmStatus}");
                await warm.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);

                var sw = Stopwatch.StartNew();
                using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                var status = (int)r.StatusCode;
                return status == expected
                    ? new(Math.Max(1, sw.ElapsedMilliseconds), "")
                    : new(-1, $"HTTP {status}");
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new(-1, CheckError(e));
            }
        }

        var primary = await CheckWarmEndpoint(TestUrl, 204).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return primary.Ms > 0 ? primary : await CheckWarmEndpoint(FallbackUrl, 200).ConfigureAwait(false);
    }

    internal static async Task<int> Status(int port, string url, CancellationToken ct)
    {
        using var http = Client(port, TimeSpan.FromSeconds(4), allowRedirects: false);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        return (int)response.StatusCode;
    }

    internal static string CheckError(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => "Таймаут HTTPS",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "Ошибка TLS",
        _ => "Не удалось выполнить HTTPS-запрос",
    };

    /// <summary>Задержка запроса через SOCKS-порт (мс) или -1.</summary>
    public static async Task<long> Latency(int socksPort, CancellationToken ct = default)
    {
        try
        {
            using var h = Client(socksPort, TimeSpan.FromSeconds(8));
            using (await h.GetAsync(TestUrl, ct)) { }
            var sw = Stopwatch.StartNew();
            using var response = await h.GetAsync(TestUrl, ct);
            return response.IsSuccessStatusCode ? Math.Max(1, sw.ElapsedMilliseconds) : -1;
        }
        catch { return -1; }
    }

    /// <summary>Скорость через VPN (Мбит/с): вниз ≤ 5 с / 25 МБ, вверх ≤ 4 с / 8 МБ.</summary>
    public static async Task<(double down, double up)> Speed(CancellationToken ct = default, Action<int,double,double>? report = null)
    {
        double down = -1, up = -1;
        using var h = Client(XrayConfig.SpdPort, TimeSpan.FromSeconds(20));
        try
        {
            using var r = await h.GetAsync("https://speed.cloudflare.com/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, ct);
            if (r.IsSuccessStatusCode)
            {
                await using var s = await r.Content.ReadAsStreamAsync(ct);
                var buf = new byte[1 << 16];
                long bytes = 0, nextSample = 180;
                var sw = Stopwatch.StartNew();
                int n;
                // ResponseHeadersRead stops the HTTP timeout at the first headers.
                using var readBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readBudget.CancelAfter(TimeSpan.FromSeconds(5));
                while (true)
                {
                    try { n = await s.ReadAsync(buf, readBudget.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && readBudget.IsCancellationRequested) { break; }
                    if (n == 0) break;
                    bytes += n;
                    if (sw.ElapsedMilliseconds >= nextSample)
                    {
                        report?.Invoke(1, bytes * .008 / sw.Elapsed.TotalMilliseconds, -1);
                        nextSample = sw.ElapsedMilliseconds + 180;
                    }
                    if (sw.ElapsedMilliseconds >= 5000) break;
                }
                sw.Stop();
                if (bytes > 0 && sw.Elapsed.TotalSeconds > 0)
                    down = bytes * 8.0 / sw.Elapsed.TotalSeconds / 1e6;
            }
        }
        catch { }
        try
        {
            if (ct.IsCancellationRequested) return (-1,-1);
            report?.Invoke(2, down, -1);
            if (down < 0)
            {
                try
                {
                    using var warm = await h.GetAsync("https://speed.cloudflare.com/__down?bytes=0", ct);
                }
                catch { }
            }
            var content = new TimedUploadContent(8_000_000, 4000, rate => report?.Invoke(2, down, rate));
            using var r = await h.PostAsync("https://speed.cloudflare.com/__up", content, ct);
            var elapsedSec = content.StartTimestamp > 0
                ? Stopwatch.GetElapsedTime(content.StartTimestamp).TotalSeconds
                : 0;
            if (r.IsSuccessStatusCode && content.SentBytes > 0 && elapsedSec > 0)
                up = content.SentBytes * 8.0 / elapsedSec / 1e6;
        }
        catch { }
        return (down, up);
    }

    sealed class TimedUploadContent(int maxBytes, int limitMs, Action<double> sample) : HttpContent
    {
        public long SentBytes { get; private set; }
        public long StartTimestamp { get; private set; }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            var buf = new byte[1 << 16];
            long sent = 0; double nextSample = 180;
            StartTimestamp = Stopwatch.GetTimestamp();
            while (sent < maxBytes && Stopwatch.GetElapsedTime(StartTimestamp).TotalMilliseconds < limitMs)
            {
                var n = (int)Math.Min(buf.Length, maxBytes - sent);
                await stream.WriteAsync(buf.AsMemory(0, n), token);
                sent += n;
                double elapsed = Stopwatch.GetElapsedTime(StartTimestamp).TotalMilliseconds;
                if (elapsed >= nextSample)
                {
                    sample(sent * .008 / elapsed);
                    nextSample = elapsed + 180;
                }
            }
            await stream.FlushAsync(token);
            SentBytes = sent;
        }
    }

    static HttpClient Client(int socksPort, TimeSpan timeout, bool allowRedirects = true)
    {
        var proxy = new WebProxy($"socks5://127.0.0.1:{socksPort}");
        if (socksPort == XrayConfig.SpdPort)
            proxy.Credentials = new NetworkCredential(XrayConfig.SpdUser, XrayConfig.SpdPass);
        return new(new SocketsHttpHandler
        {
            Proxy = proxy, UseProxy = true,
            ConnectTimeout = timeout, PooledConnectionLifetime = TimeSpan.FromSeconds(30),
            AllowAutoRedirect = allowRedirects,
        }) { Timeout = timeout };
    }

    static Process StartXray(JsonNode cfg)
    {
        var xray = Path.Combine(VpnService.CoreDir, "xray.exe");
        var psi = new ProcessStartInfo(xray, "run -format json -c stdin:")
        {
            WorkingDirectory = VpnService.CoreDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        psi.Environment["XRAY_LOCATION_ASSET"] = GeoAssets.Resolve(VpnService.CoreDir);
        var p = Process.Start(psi)!;
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        var bytes = Encoding.UTF8.GetBytes(cfg.ToJsonString());
        using (var input = p.StandardInput.BaseStream)
            input.Write(bytes, 0, bytes.Length);
        return p;
    }

    static bool PortOpen(int port)
    {
        try { using var c = new TcpClient(); return c.ConnectAsync("127.0.0.1", port).Wait(150) && c.Connected; }
        catch { return false; }
    }

    /// <summary>Настоящий сетевой адаптер с маршрутом по умолчанию (не туннель VPN).</summary>
    public static string? PhysicalNic() => PhysicalInterfaces().FirstOrDefault()?.Name;

    internal static string PhysicalNetworkKey() => string.Join("|", PhysicalInterfaces()
        .Select(adapter =>
        {
            var properties = adapter.GetIPProperties();
            var addresses = properties.UnicastAddresses.Select(a => a.Address.ToString())
                .Concat(properties.GatewayAddresses.Select(a => a.Address.ToString()))
                .OrderBy(a => a, StringComparer.Ordinal);
            return adapter.Id + ":" + string.Join(",", addresses);
        })
        .OrderBy(key => key, StringComparer.Ordinal));

    static IEnumerable<NetworkInterface> PhysicalInterfaces()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var n = (ni.Name + " " + ni.Description).ToLowerInvariant();
            if (n.Contains("danyavpn") || n.Contains("happ") || n.Contains("wintun") || n.Contains("tap") || n.Contains("virtual") || n.Contains("vpn")) continue;
            var props = ni.GetIPProperties();
            if (props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                yield return ni;
        }
    }
}
