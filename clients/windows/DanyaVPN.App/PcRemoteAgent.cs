using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DanyaVPN;

public sealed record RemotePcStatus(
    string State,
    string Health,
    long PingMs,
    string Server,
    string Mode,
    bool KillSwitch,
    bool WasConnected,
    string Version,
    string Message);

/// <summary>
/// Удалённый агент управления ПК через служебный микро-туннель xray.exe (dokodemo-door 127.0.0.1:10891 → 127.0.0.1:8089).
/// Работает даже когда основной VPN выключен или удерживает Kill Switch.
/// </summary>
public sealed class PcRemoteAgent : IDisposable
{
    public const int LocalAdminPort = 10891;
    static string LogPath => Path.Combine(AppSettings.Dir, "remote-agent.log");

    readonly AppSettings _settings;
    readonly Func<RemotePcStatus> _getStatus;
    readonly Func<string, string, Task<(bool ok, string detail)>> _runCommand;
    readonly CancellationTokenSource _cts = new();
    readonly SemaphoreSlim _wake = new(0, 1);
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };

    Process? _ctrlXray;
    string _activeNic = "";
    string _activeLink = "";
    bool _rebuildTunnel;
    int _consecutiveFailures;
    long _outageStartedUnix;
    string _outageReason = "";
    readonly List<PendingDrop> _pendingDrops = new();
    string _lastHandledCmdId = "";
    (string id, string state, string detail)? _pendingAck;
    long _lastNotifyTick;
    Task? _loopTask;
    bool _disposed;

    sealed record PendingDrop(string Id, long Started, long Ended, int DurationSec, string Reason);

    public PcRemoteAgent(
        AppSettings settings,
        Func<RemotePcStatus> getStatus,
        Func<string, string, Task<(bool ok, string detail)>> runCommand)
    {
        _settings = settings;
        _getStatus = getStatus;
        _runCommand = runCommand;
    }

    public static void LogLine(string text)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 102400)
            {
                var lines = File.ReadAllLines(LogPath);
                File.WriteAllLines(LogPath, lines.TakeLast(200), new UTF8Encoding(false));
            }
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    public static async Task<string> PairAsync(AppSettings s, string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length < 32 || code.Length > 64)
            throw new InvalidOperationException("Некорректный одноразовый код.");
        var server = s.FindRemoteServer()
            ?? throw new InvalidOperationException("В settings.json нет собственного сервера DanyaVPN.");
        var link = Link.Parse(server.Link);
        var port = LocalAdminPort + 1;
        var nic = Probe.PhysicalNic();
        using var proc = await StartAdminXrayAsync(link, port, nic, CancellationToken.None);
        try
        {
            if (!await WaitForPortAsync(port, TimeSpan.FromSeconds(4), proc, CancellationToken.None))
                throw new InvalidOperationException("Служебный канал xray до сервера не поднялся.");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var payload = new JsonObject { ["code"] = code.Trim() }.ToJsonString();
            using var resp = await http.PostAsync(
                $"http://127.0.0.1:{port}/v1/pair",
                new StringContent(payload, Encoding.UTF8, "application/json"));
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Сервер отклонил привязку (HTTP {(int)resp.StatusCode}).");
            var obj = JsonNode.Parse(body)?.AsObject();
            var token = obj?["token"]?.GetValue<string>() ?? "";
            if (token.Length < 32 || token.Length > 64)
                throw new InvalidOperationException("Сервер вернул некорректный токен.");
            LogLine("pair-remote: success");
            return token;
        }
        finally
        {
            StopProcess(proc);
        }
    }

    public void Start()
    {
        if (_disposed || _loopTask is not null || string.IsNullOrWhiteSpace(_settings.RemoteToken))
            return;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _loopTask = Task.Run(() => LoopAsync(_cts.Token));
        LogLine("agent started");
    }

    public void NotifyStateChanged()
    {
        if (_disposed || _loopTask is null) return;
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastNotifyTick) < 1500) return;
        Interlocked.Exchange(ref _lastNotifyTick, now);
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        string? nic = null;
        try { nic = Probe.PhysicalNic(); } catch { }
        if (!string.IsNullOrEmpty(nic) && !string.Equals(nic, _activeNic, StringComparison.Ordinal))
        {
            _rebuildTunnel = true;
            NotifyStateChanged();
        }
    }

    async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool immediateNext = false;
            var delay = TimeSpan.FromSeconds(20);
            try
            {
                if (!await EnsureTunnelAsync(ct))
                {
                    if (_settings.FindRemoteServer() is not null)
                        RecordHeartbeatFailure("служебный туннель не поднялся");
                    delay = TimeSpan.FromSeconds(10);
                }
                else
                {
                    var st = _getStatus();
                    var payload = new JsonObject
                    {
                        ["state"] = st.State,
                        ["health"] = st.Health,
                        ["pingMs"] = st.PingMs,
                        ["server"] = st.Server,
                        ["mode"] = st.Mode,
                        ["killSwitch"] = st.KillSwitch,
                        ["wasConnected"] = st.WasConnected,
                        ["version"] = st.Version,
                        ["message"] = st.Message,
                    };
                    var ack = _pendingAck;
                    if (ack is { } a)
                    {
                        payload["ack"] = new JsonObject
                        {
                            ["id"] = a.id,
                            ["state"] = a.state,
                            ["detail"] = a.detail,
                        };
                    }
                    if (_pendingDrops.Count > 0)
                    {
                        var arr = new JsonArray();
                        foreach (var d in _pendingDrops.Take(5))
                        {
                            arr.Add(new JsonObject
                            {
                                ["id"] = d.Id,
                                ["started"] = d.Started,
                                ["ended"] = d.Ended,
                                ["durationSec"] = d.DurationSec,
                                ["reason"] = d.Reason,
                            });
                        }
                        payload["routeDrops"] = arr;
                    }

                    using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{LocalAdminPort}/v1/pc/heartbeat")
                    {
                        Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
                    };
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.RemoteToken);
                    req.Headers.ConnectionClose = true;

                    using var resp = await _http.SendAsync(req, ct);
                    if (resp.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        LogLine("heartbeat HTTP 401 (токен отозван или недействителен)");
                        delay = TimeSpan.FromSeconds(120);
                    }
                    else if (!resp.IsSuccessStatusCode)
                    {
                        LogLine($"heartbeat HTTP {(int)resp.StatusCode}");
                        RecordHeartbeatFailure($"HTTP {(int)resp.StatusCode}");
                        delay = TimeSpan.FromSeconds(10);
                    }
                    else
                    {
                        CompleteOutageIfOpen();
                        if (ack is not null) _pendingAck = null;

                        var text = await resp.Content.ReadAsStringAsync(ct);
                        var node = JsonNode.Parse(text)?.AsObject();
                        if (node?["ackDrops"] is JsonArray ackDrops)
                        {
                            var acked = ackDrops
                                .Select(x => x?.GetValue<string>())
                                .Where(x => !string.IsNullOrEmpty(x))
                                .ToHashSet(StringComparer.Ordinal);
                            if (acked.Count > 0)
                                _pendingDrops.RemoveAll(d => acked.Contains(d.Id));
                        }
                        var cmdObj = node?["command"] as JsonObject;
                        if (cmdObj is not null)
                        {
                            var cmdId = cmdObj["id"]?.GetValue<string>() ?? "";
                            var cmdName = cmdObj["name"]?.GetValue<string>() ?? "";
                            var cmdLabel = cmdObj["label"]?.GetValue<string>() ?? "";
                            if (cmdId.Length > 0 && cmdId != _lastHandledCmdId)
                            {
                                _lastHandledCmdId = cmdId;
                                LogLine($"command received: {cmdName} {cmdLabel}".Trim());
                                bool ok;
                                string detail;
                                try
                                {
                                    (ok, detail) = await _runCommand(cmdName, cmdLabel);
                                }
                                catch (Exception ex)
                                {
                                    ok = false;
                                    detail = ex.Message;
                                }
                                _pendingAck = (cmdId, ok ? "done" : "failed", detail);
                                LogLine($"command finished: {cmdName} -> {(ok ? "done" : "failed")} ({detail})");
                                immediateNext = true;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var nextFail = _consecutiveFailures + 1;
                if (nextFail == 1 || nextFail % 6 == 0)
                    LogLine($"heartbeat error ({nextFail}): {ex.GetType().Name}: {ex.Message}");
                RecordHeartbeatFailure(ex is TaskCanceledException or TimeoutException ? "таймаут TCP 443" : ex.GetType().Name);
                delay = TimeSpan.FromSeconds(10);
            }

            if (immediateNext) continue;
            try { await _wake.WaitAsync(delay, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    void RecordHeartbeatFailure(string reason)
    {
        _consecutiveFailures++;
        if (_consecutiveFailures >= 2)
        {
            if (_outageStartedUnix == 0)
            {
                _outageStartedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 10;
                _outageReason = reason.Length > 100 ? reason[..100] : reason;
            }
            _rebuildTunnel = true;
            _consecutiveFailures = 0;
        }
    }

    void CompleteOutageIfOpen()
    {
        _consecutiveFailures = 0;
        if (_outageStartedUnix <= 0) return;
        var ended = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var dur = (int)Math.Clamp(ended - _outageStartedUnix, 1, 86400);
        var started = _outageStartedUnix;
        var reason = _outageReason;
        _outageStartedUnix = 0;
        _outageReason = "";
        if (dur < 15) return;
        var drop = new PendingDrop(Guid.NewGuid().ToString("N")[..16], started, ended, dur, reason);
        _pendingDrops.Add(drop);
        if (_pendingDrops.Count > 10)
            _pendingDrops.RemoveRange(0, _pendingDrops.Count - 10);
        LogLine($"route drop recorded: {dur}s ({reason})");
    }

    async Task<bool> EnsureTunnelAsync(CancellationToken ct)
    {
        var server = _settings.FindRemoteServer();
        if (server is null)
        {
            LogLine("no own server configured for admin tunnel");
            return false;
        }
        string? nic = null;
        try { nic = Probe.PhysicalNic(); } catch { }
        bool needRestart = _rebuildTunnel
            || _ctrlXray is null
            || _ctrlXray.HasExited
            || !string.Equals(_activeLink, server.Link, StringComparison.Ordinal)
            || (!string.IsNullOrEmpty(nic) && !string.Equals(_activeNic, nic, StringComparison.Ordinal));
        if (!needRestart) return true;

        _rebuildTunnel = false;
        StopProcess(_ctrlXray);
        _ctrlXray = null;

        var link = Link.Parse(server.Link);
        var proc = await StartAdminXrayAsync(link, LocalAdminPort, nic, ct);
        if (!await WaitForPortAsync(LocalAdminPort, TimeSpan.FromSeconds(4), proc, ct))
        {
            StopProcess(proc);
            LogLine("admin tunnel port did not open");
            return false;
        }
        _ctrlXray = proc;
        _activeNic = nic ?? "";
        _activeLink = server.Link;
        LogLine($"admin tunnel ready on 127.0.0.1:{LocalAdminPort} (nic={_activeNic})");
        return true;
    }

    static async Task<Process> StartAdminXrayAsync(Link link, int localPort, string? nic, CancellationToken ct)
    {
        var xray = Path.Combine(VpnService.CoreDir, "xray.exe");
        if (!File.Exists(xray))
            throw new FileNotFoundException("Не найден xray.exe", xray);
        var cfg = XrayConfig.AdminTunnel(link, localPort, nic);
        var psi = new ProcessStartInfo(xray, "run -format json -c stdin:")
        {
            WorkingDirectory = VpnService.CoreDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["XRAY_LOCATION_ASSET"] = GeoAssets.Resolve(VpnService.CoreDir);
        var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, _) => { };
        p.ErrorDataReceived += (_, _) => { };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using (var input = p.StandardInput)
        {
            await JsonSerializer.SerializeAsync(input.BaseStream, cfg, cancellationToken: ct);
        }
        return p;
    }

    static async Task<bool> WaitForPortAsync(int port, TimeSpan timeout, Process proc, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !proc.HasExited && !ct.IsCancellationRequested)
        {
            try
            {
                using var c = new TcpClient();
                await c.ConnectAsync("127.0.0.1", port, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(250), ct);
                if (c.Connected) return true;
            }
            catch { }
            await Task.Delay(150, ct);
        }
        return false;
    }

    static void StopProcess(Process? p)
    {
        if (p is null) return;
        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(2000); } } catch { }
        try { p.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _cts.Cancel();
        StopProcess(_ctrlXray);
        _ctrlXray = null;
        _http.Dispose();
        _cts.Dispose();
        _wake.Dispose();
    }
}
