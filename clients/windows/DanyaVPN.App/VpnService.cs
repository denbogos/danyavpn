using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace DanyaVPN;

public enum VpnState { Off, Connecting, On, Error }
public enum TunnelHealth { None, Checking, Ok, Failed }

/// <summary>Запуск/остановка xray.exe с TUN, учёт трафика, проверка связи, осторожные перезапуски.</summary>
public sealed class VpnService : IDisposable
{
    public static string CoreDir => Path.Combine(AppSettings.Dir, "core");
    public static string LogPath => Path.Combine(AppSettings.Dir, "xray.log");
    static string ConfigPath => Path.Combine(AppSettings.Dir, "config.json");
    static string SnapshotPath => Path.Combine(AppSettings.Dir, "runtime-diag-snapshot.json");

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    static extern bool DnsFlushResolverCache();

    static void FlushDnsCache()
    {
        try { DnsFlushResolverCache(); } catch { }
    }

    readonly AppSettings _s;
    readonly SynchronizationContext _ui;
    static readonly int[] RetryDelays = [15, 30, 60, 120, 180];
    Process? _xray;
    DnsLeakGuard? _dnsGuard;
    int _connectionGeneration;
    bool _stopping;
    int _restarts;
    bool _silentWatchChecking;
    long _rx0, _tx0;
    CancellationTokenSource? _probeSession;
    readonly Avalonia.Threading.DispatcherTimer _networkDebounce = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly Avalonia.Threading.DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromSeconds(60) };
    readonly NetworkRecovery _networkRecovery = new();
    readonly FailoverPolicy _plan = new();
    string _primary="", _standby="";
    public bool OnBackup => State==VpnState.On && _plan.backup && ConnectedLink==_standby;
    public bool MeasuringSpeed { get; set; }
    public void BackupChanged()
    {
        bool returnHome=_plan.backup;
        _plan.reset();
        if(returnHome) Reconnect();
    }
    string _networkKey = "";
    string _lastEndpointHost = "";
    string _lastEndpointIp = "";
    bool _checkingLink, _disposed;

    public TunnelHealth Health { get; private set; }
    public long CheckMs { get; private set; } = -1;
    public DateTime? CheckedAt { get; private set; }
    public string HealthDetail { get; private set; } = "";

    public string HealthTitle => Health switch
    {
        TunnelHealth.Ok => TestSocksPort > 0 ? "Трафик через прокси идёт" : "Трафик через VPN идёт",
        TunnelHealth.Failed => TestSocksPort > 0 ? "Нет ответа через прокси" : "Нет ответа через VPN",
        _ => "Проверяю связь…",
    };

    public VpnState State { get; private set; } = VpnState.Off;
    public string Message { get; private set; } = "";
    public DateTime? Since { get; private set; }
    /// <summary>Название сервера, к которому подключены.</summary>
    public string ServerName { get; private set; } = "";
    /// <summary>Ссылка сервера, к которому реально подключены (выбранный может отличаться до переподключения).</summary>
    public string ConnectedLink { get; private set; } = "";
    public bool IsAutoConnected { get; private set; }
    public IReadOnlyList<string> ActiveAutoNames { get; private set; } = [];
    public IReadOnlyList<string> ActiveAutoLinks { get; private set; } = [];
    /// <summary>Тестовый режим без TUN: SOCKS-порт вместо адаптера (ничего в системе не меняет).</summary>
    public int TestSocksPort { get; set; }
    public event Action? Changed;

    public VpnService(AppSettings s)
    {
        _s = s;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        ServerName = s.Current()?.Name ?? "";
        _networkDebounce.Tick += (_, _) =>
        {
            _networkDebounce.Stop();
            StartHealthCheck();
        };
        _watchdog.Tick += (_, _) => _ = RunWatchdogTick();
        NetworkChange.NetworkAddressChanged += NetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += NetworkChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        _ui.Post(_ =>
        {
            if (_disposed || State != VpnState.On || TestSocksPort != 0) return;
            FlushDnsCache();
            ResetHealth();
            _plan.networkChanged();
            _networkRecovery.NetworkChanged(true);
            Health = TunnelHealth.Checking;
            _networkDebounce.Start();
            Changed?.Invoke();
        }, null);
    }

    void NetworkChanged(object? sender, EventArgs e)
    {
        _ui.Post(_ =>
        {
            if (_disposed || State != VpnState.On) return;
            string key;
            try { key = Probe.PhysicalNetworkKey(); }
            catch (NetworkInformationException) { return; }
            if (key == _networkKey) return;
            _networkKey = key;
            _plan.networkChanged();
            ResetHealth();
            if (TestSocksPort == 0) _networkRecovery.NetworkChanged(key.Length != 0);
            Health = TunnelHealth.Checking;
            _networkDebounce.Start();
            Changed?.Invoke();
        }, null);
    }

    void ResetHealth()
    {
        _networkDebounce.Stop();
        _watchdog.Stop();
        _watchdog.Interval = TimeSpan.FromSeconds(60);
        _silentWatchChecking = false;
        var previous = _probeSession;
        _probeSession = null;
        previous?.Cancel();
        previous?.Dispose();
        _checkingLink = false;
        Health = TunnelHealth.None;
        CheckMs = -1;
        CheckedAt = null;
        HealthDetail = "";
    }

    void Set(VpnState st, string msg = "")
    {
        if (st != VpnState.On) ResetHealth();
        State = st; Message = msg;
        _ui.Post(_ => { if (!_disposed) Changed?.Invoke(); }, null);
    }

    /// <summary>Другой VPN уже держит маршрут по умолчанию (Happ и т.п.)?</summary>
    public static string? ForeignVpn()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.Name == XrayConfig.TunName) continue;
            var n = (ni.Name + " " + ni.Description).ToLowerInvariant();
            if (n.Contains("happ") || n.Contains("incy") || n.Contains("v2ray") || n.Contains("sing-tun") || n.Contains("nekoray") || n.Contains("hiddify"))
                return ni.Name;
        }
        return null;
    }

    public void Connect()
    {
        if (State is VpnState.On or VpnState.Connecting) return;
        _restarts = 0;
        _plan.reset();
        _ = StartCore();
    }

    async Task StartCore()
    {
        _stopping = false;
        int generation = ++_connectionGeneration;
        try
        {
            var single = _s.Current();
            if (_plan.backup)
            {
                if (_s.Selected==_primary && _s.BackupProfile() is {} alt && alt.Link==_standby) single=alt;
                else _plan.reset();
            }
            var candidates = _s.IsAuto ? _s.TopAutoCandidates(3) : (single!=null ? [single] : new List<Server>());
            if (candidates.Count == 0) { Set(VpnState.Error, "Нет сервера — нажмите ＋ и добавьте ссылку или подписку."); return; }
            if (TestSocksPort == 0)
            {
                var foreign = ForeignVpn();
                if (foreign is not null) { Set(VpnState.Error, $"Сначала выключите другой VPN ({foreign}) — два сразу мешают друг другу."); return; }
            }
            var xray = Path.Combine(CoreDir, "xray.exe");
            if (!File.Exists(xray)) { Set(VpnState.Error, "Нет движка: " + xray); return; }

            var profile = RouteProfile.Load(_s.ProfilePath(), _s.Mode,
                GeoAssets.IsRunetfreedomActive(CoreDir),
                Path.Combine(AppSettings.Dir, "routing-overlay.user.json"));

            System.Text.Json.Nodes.JsonObject cfg;
            System.Text.Json.Nodes.JsonObject snapshot;
            string logTitle;

            if (_s.IsAuto && candidates.Count > 1)
            {
                Set(VpnState.Connecting, "Подбираю Топ-3…");
                var hostCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool canProbeTcp = TestSocksPort == 0 && !(_dnsGuard is not null && _s.KillSwitch);
                var parsed = new List<(Server srv, Link link)>();
                foreach (var c in candidates)
                {
                    try { parsed.Add((c, Link.Parse(c.Link))); } catch { }
                }
                if (parsed.Count == 0)
                    throw new InvalidOperationException("Ссылки серверов повреждены — добавьте рабочий сервер.");

                if (TestSocksPort == 0)
                {
                    var distinctHosts = parsed.Select(x => x.link.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    foreach (var host in distinctHosts)
                    {
                        if (System.Net.IPAddress.TryParse(host, out _)) { hostCache[host] = host; continue; }
                        if (_dnsGuard is not null && _s.KillSwitch && _lastEndpointHost == host && _lastEndpointIp.Length > 0)
                        {
                            hostCache[host] = _lastEndpointIp;
                            continue;
                        }
                        try
                        {
                            var addresses = await System.Net.Dns.GetHostAddressesAsync(host).WaitAsync(TimeSpan.FromSeconds(5));
                            if (_disposed || generation != _connectionGeneration) return;
                            var address = addresses.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                                ?? addresses.FirstOrDefault();
                            if (address is not null) hostCache[host] = address.ToString();
                        }
                        catch { }
                    }
                }

                List<(Server srv, Link link)> live;
                if (canProbeTcp)
                {
                    var checks = parsed.Select(async item =>
                    {
                        var tcpHost = hostCache.TryGetValue(item.link.Host, out var ip) ? ip : item.link.Host;
                        if (!System.Net.IPAddress.TryParse(tcpHost, out _) && !hostCache.ContainsKey(item.link.Host))
                            return (item, ok: false);
                        using var tcp = new TcpClient();
                        try
                        {
                            await tcp.ConnectAsync(tcpHost, item.link.Port).WaitAsync(TimeSpan.FromMilliseconds(3500));
                            return (item, ok: true);
                        }
                        catch { return (item, ok: false); }
                    }).ToList();
                    var results = await Task.WhenAll(checks);
                    if (_disposed || generation != _connectionGeneration) return;
                    live = results.Where(r => r.ok).Select(r => r.item).ToList();
                    if (live.Count == 0)
                        throw new InvalidOperationException("Ни один из Топ-3 серверов не отвечает по TCP. Проверьте интернет или замерьте пинг.");
                }
                else
                {
                    live = TestSocksPort == 0
                        ? parsed.Where(x => hostCache.ContainsKey(x.link.Host)).ToList()
                        : parsed;
                    if (live.Count == 0)
                        throw new InvalidOperationException("Не удалось разрешить адреса серверов Топ-3.");
                }

                var liveLinks = live.Select(x => x.link).ToList();
                var liveServers = live.Select(x => x.srv).ToList();
                _lastEndpointHost = liveLinks[0].Host;
                if (hostCache.TryGetValue(liveLinks[0].Host, out var firstIp)) _lastEndpointIp = firstIp;
                IsAutoConnected = liveLinks.Count > 1;
                ActiveAutoNames = liveServers.Select(x => x.Name).ToList();
                ActiveAutoLinks = liveServers.Select(x => x.Link).ToList();
                ServerName = liveLinks.Count > 1 ? $"Авто · {liveServers[0].Name}" : liveServers[0].Name;
                ConnectedLink = liveLinks.Count > 1 ? AppSettings.AutoSelectKey : liveServers[0].Link;
                logTitle = liveLinks.Count > 1 ? $"Авто (Топ-{liveLinks.Count}): {string.Join(", ", ActiveAutoNames)}" : liveServers[0].Name;
                cfg = XrayConfig.Build(liveLinks, profile, TestSocksPort, hostCache.Count > 0 ? hostCache : null, _s.BlockIpv6);
                snapshot = XrayConfig.BuildSanitizedSnapshot(liveLinks, profile, _s, cfg, autoMode: true);
            }
            else
            {
                var cur = candidates[0];
                var link = Link.Parse(cur.Link);
                IsAutoConnected = false;
                ActiveAutoNames = [];
                ActiveAutoLinks = [];
                ServerName = cur.Name;
                ConnectedLink = cur.Link;
                logTitle = cur.Name;
                Set(VpnState.Connecting, _plan.backup ? "Подключаю резерв…" : "Подключаюсь…");
                string? endpointIp = null;
                if (TestSocksPort == 0 && !System.Net.IPAddress.TryParse(link.Host, out _))
                {
                    if (_dnsGuard is not null && _s.KillSwitch && _lastEndpointHost == link.Host && _lastEndpointIp.Length > 0)
                    {
                        endpointIp = _lastEndpointIp;
                    }
                    else
                    {
                        var addresses = await System.Net.Dns.GetHostAddressesAsync(link.Host)
                            .WaitAsync(TimeSpan.FromSeconds(8));
                        if (_disposed || generation != _connectionGeneration) return;
                        var address = addresses.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                            ?? addresses.FirstOrDefault()
                            ?? throw new InvalidOperationException("Для VPN-сервера не найден IP-адрес.");
                        endpointIp = address.ToString();
                        _lastEndpointHost = link.Host;
                        _lastEndpointIp = endpointIp;
                    }
                }
                else if (TestSocksPort == 0)
                {
                    _lastEndpointHost = link.Host;
                    _lastEndpointIp = link.Host;
                }
                cfg = XrayConfig.Build(link, profile, TestSocksPort, endpointIp, _s.BlockIpv6);
                snapshot = XrayConfig.BuildSanitizedSnapshot(link, profile, _s, cfg);
            }

            // Всегда передаём конфиг через stdin:, чтобы ключи и UUID не лежали на диске
            bool usePipe = true;
            Directory.CreateDirectory(AppSettings.Dir);
            try { if (File.Exists(ConfigPath)) File.Delete(ConfigPath); } catch { }
            try
            {
                File.WriteAllText(SnapshotPath, snapshot.ToJsonString(new() { WriteIndented = true }));
            }
            catch { }

            if (TestSocksPort == 0)
            {
                ApplyDnsGuard(0, xray);
            }

            var psi = new ProcessStartInfo(xray, $"run -c \"{ConfigPath}\"")
            {
                WorkingDirectory = CoreDir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            psi.Environment["XRAY_LOCATION_ASSET"] = GeoAssets.Resolve(CoreDir);
            if (usePipe)
            {
                psi.Arguments = "run -format json -c stdin:";
                psi.RedirectStandardInput = true;
            }
            File.WriteAllText(LogPath, $"== {DateTime.Now:dd.MM HH:mm:ss} запуск: {logTitle}, маршрут «{AppSettings.ModeTitle(_s.Mode)}»\r\n");
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => Log(e.Data);
            p.ErrorDataReceived += (_, e) => Log(e.Data);
            p.Exited += (_, _) => _ui.Post(_ => { if (!_disposed) OnExited(p); }, null);
            p.Start();
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            _xray = p;
            if (usePipe)
            {
                using var input = p.StandardInput;
                await System.Text.Json.JsonSerializer.SerializeAsync(input.BaseStream, cfg);
                if (_disposed || generation != _connectionGeneration || p != _xray) return;
            }
            _ = TestSocksPort > 0 ? WaitForSocks(p) : WaitForTun(p);
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _connectionGeneration) return;
            if (_plan.backup && !_stopping)
            {
                _plan.reset();
                StopCore(keepKillSwitch:true);
                _stopping=false;
                ScheduleRetry("Не удалось запустить резерв. Возвращаю основной профиль.");
                return;
            }
            if (TestSocksPort == 0 && !_stopping && ex is not FormatException and not ArgumentException)
            {
                StopCore(keepKillSwitch: true);
                _stopping = false;
                ScheduleRetry(ex.Message);
            }
            else
            {
                Stop();
                Set(VpnState.Error, ex.Message);
            }
        }
    }

    async Task WaitForTun(Process p)
    {
        for (int i = 0; i < 40 && p == _xray && !p.HasExited; i++)
        {
            var ni = Tun();
            if (ni is not null && ni.OperationalStatus == OperationalStatus.Up)
            {
                try
                {
                    var ipv4 = ni.GetIPProperties().GetIPv4Properties()
                        ?? throw new InvalidOperationException("У адаптера VPN нет индекса IPv4.");
                    ApplyDnsGuard(ipv4.Index, Path.Combine(CoreDir, "xray.exe"));
                    FlushDnsCache();
                }
                catch (Exception ex)
                {
                    Stop();
                    Set(VpnState.Error, ex.Message);
                    return;
                }
                var st = ni.GetIPStatistics();
                _rx0 = st.BytesReceived; _tx0 = st.BytesSent;
                SetReady(p);
                return;
            }
            await Task.Delay(250);
        }
        if (p == _xray && !p.HasExited)
        {
            if (!_stopping)
            {
                StopCore(keepKillSwitch: true);
                _stopping = false;
                ScheduleRetry("Адаптер не поднялся.");
            }
            else
            {
                Stop();
                Set(VpnState.Error, "Адаптер не поднялся. Подробности — в журнале.");
            }
        }
    }

    async Task WaitForSocks(Process p)
    {
        await Task.Delay(800);
        SetReady(p);
    }

    void SetReady(Process process)
    {
        if (_disposed || process != _xray || process.HasExited) return;
        try { _networkKey = Probe.PhysicalNetworkKey(); }
        catch (NetworkInformationException) { _networkKey = ""; }
        Since = DateTime.Now;
        Set(VpnState.On);
        StartHealthCheck();
        if (TestSocksPort == 0) _watchdog.Start();
    }

    public void StartHealthCheck()
    {
        if (_disposed || State != VpnState.On || _checkingLink || _xray is null || _networkDebounce.IsEnabled) return;
        _probeSession ??= new CancellationTokenSource();
        _checkingLink = true;
        Health = TunnelHealth.Checking;
        CheckedAt = null;
        CheckMs = -1;
        HealthDetail = "";
        Changed?.Invoke();
        _ = VerifyLink(_xray, _probeSession.Token);
    }

    async Task VerifyLink(Process process, CancellationToken token)
    {
        Probe.HealthResult result;
        try { result = await Probe.LinkHealth(XrayConfig.SpdPort, token); }
        catch (Exception) when (token.IsCancellationRequested) { return; }
        if (token.IsCancellationRequested || process != _xray || State != VpnState.On) return;
        _checkingLink = false;
        // ResetHealth stops the timer when Windows changes networks or wakes up.
        if (TestSocksPort==0) _watchdog.Start();
        bool afterRestart = _networkRecovery.Restarting;
        if (_networkRecovery.ShouldRestart(result.Ms > 0) && _networkKey.Length>0 && _plan.failed(Environment.TickCount64))
        {
            _plan.restarted(Environment.TickCount64);
            await RecoverAfterNetworkChange();
            return;
        }
        if (result.Ms > 0)
        {
            _restarts = 0;
            _plan.healthy();
            _watchdog.Interval = TimeSpan.FromSeconds(60);
        }
        else if (TestSocksPort == 0)
        {
            if(_networkKey.Length>0) _plan.failures=1;
            _watchdog.Interval = TimeSpan.FromSeconds(15);
        }
        Health = result.Ms > 0 ? TunnelHealth.Ok : TunnelHealth.Failed;
        CheckMs = result.Ms;
        CheckedAt = DateTime.Now;
        HealthDetail = afterRestart && result.Ms <= 0
            ? $"Переподключение не помогло. {result.Detail}"
            : result.Detail;
        Changed?.Invoke();
    }

    async Task RunWatchdogTick()
    {
        if (_disposed || _stopping || State != VpnState.On || TestSocksPort != 0
            || MeasuringSpeed || _checkingLink || _silentWatchChecking || _networkDebounce.IsEnabled || _xray is null)
            return;
        var process = _xray;
        var token = (_probeSession ??= new CancellationTokenSource()).Token;
        _silentWatchChecking = true;
        try
        {
            var r = await Probe.LinkHealth(XrayConfig.SpdPort, token);
            if (token.IsCancellationRequested || process != _xray || State != VpnState.On) return;
            if (_checkingLink || MeasuringSpeed) return;
            bool ok = r.Ms>0;
            long now=Environment.TickCount64;
            if(ok)
            {
                _plan.healthy();
                _restarts=0;
                _watchdog.Interval=TimeSpan.FromSeconds(60);
                Health=TunnelHealth.Ok;
                CheckMs=r.Ms;
                CheckedAt=DateTime.Now;
                HealthDetail="";
                Changed?.Invoke();
                if(!_plan.backup || now<_plan.nextSample)return;
            }
            else
            {
                if(_networkKey.Length==0)
                {
                    Health=TunnelHealth.Failed;
                    HealthDetail="Нет подключения к сети";
                    _watchdog.Interval=TimeSpan.FromSeconds(60);
                    Changed?.Invoke();
                    return;
                }
                if(!_plan.failed(now))
                {
                    _watchdog.Interval=TimeSpan.FromSeconds(_plan.failures==1 ? 15 : 60);
                    return;
                }
                Health=TunnelHealth.Failed;
                HealthDetail=r.Detail;
                CheckMs=-1;
                Changed?.Invoke();
            }
            if (token.IsCancellationRequested || State!=VpnState.On || process!=_xray) return;
            var backup=_s.BackupProfile();
            if(!ok && (!_plan.retried || backup==null))
            {
                _plan.restarted(now);
                await RecoverTunnel("Связь через VPN пропала. Переподключаю…");
                return;
            }
            if(backup==null)return;
            bool returning=_plan.backup;
            string primary=_s.Selected;
            if(ConnectedLink!=(returning?backup.Link:primary))return;
            bool passed=false;
            try { passed=await Task.Run(()=>Probe.Reachable(returning?primary:backup.Link,token),token); }
            catch(Exception) { if(token.IsCancellationRequested)return; passed=false; }
            if(token.IsCancellationRequested || process!=_xray || _checkingLink || MeasuringSpeed ||
                State!=VpnState.On || _plan.backup!=returning || _s.Selected!=primary ||
                _s.BackupProfile()?.Link!=backup.Link)return;
            now=Environment.TickCount64;
            if(returning)
            {
                if(!_plan.sample(passed,now))return;
            }
            else if(!passed)
            {
                _plan.restarted(now);
                await RecoverTunnel("Резерв недоступен. Повтор основного подключения…");
                return;
            }
            else if(Health!=TunnelHealth.Failed || !_plan.retried)return;
            _primary=primary;
            _standby=backup.Link;
            _plan.switched(!returning,now);
            await RecoverTunnel(returning?"Основной сервер снова доступен…":"Подключаю резерв…");
        }
        catch (OperationCanceledException) { }
        finally { if (!token.IsCancellationRequested) _silentWatchChecking = false; }
    }
    void Log(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        try { File.AppendAllText(LogPath, line + "\r\n"); } catch { }
    }

    void OnExited(Process p)
    {
        if (p != _xray) return;
        _xray = null; Since = null;
        if (!_stopping && _s.KillSwitch && TestSocksPort == 0)
        {
            try { ApplyDnsGuard(0, Path.Combine(CoreDir, "xray.exe")); } catch { }
        }
        else
        {
            ReleaseDnsGuard();
        }
        if (_stopping) { Set(VpnState.Off); return; }
        _networkRecovery.Reset();
        ScheduleRetry("Движок остановился.");
    }

    void ScheduleRetry(string reason)
    {
        if (_disposed || _stopping) return;
        int delay = RetryDelays[Math.Min(_restarts, RetryDelays.Length - 1)];
        _restarts++;
        int generation = _connectionGeneration;
        Set(VpnState.Connecting, $"{reason} Повтор через {delay} с…");
        _ = RestartAfterDelay(delay, generation);
    }

    async Task RestartAfterDelay(int seconds, int generation)
    {
        await Task.Delay(seconds * 1000);
        if (!_disposed && !_stopping && _xray is null && State == VpnState.Connecting && generation == _connectionGeneration)
            await StartCore();
    }

    public void Stop()
    {
        _plan.reset();
        _networkRecovery.Reset();
        StopCore(keepKillSwitch: false);
    }

    void StopCore(bool keepKillSwitch = false)
    {
        _stopping = true;
        ++_connectionGeneration;
        ResetHealth();
        var p = _xray;
        try { if (p is not null && !p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch { }
        try { if (File.Exists(ConfigPath)) File.Delete(ConfigPath); } catch { }
        if (keepKillSwitch && _s.KillSwitch && TestSocksPort == 0)
        {
            try { ApplyDnsGuard(0, Path.Combine(CoreDir, "xray.exe")); } catch { }
        }
        else
        {
            ReleaseDnsGuard();
        }
        FlushDnsCache();
        _xray = null; Since = null;
        IsAutoConnected = false;
        ActiveAutoNames = [];
        ActiveAutoLinks = [];
        Set(VpnState.Off);
    }

    void ApplyDnsGuard(int tunIndex, string xrayExePath)
    {
        var next = DnsLeakGuard.Start(tunIndex, _s.BlockIpv6, _s.KillSwitch, xrayExePath);
        var prev = _dnsGuard;
        _dnsGuard = next;
        prev?.Dispose();
    }

    Task RecoverAfterNetworkChange() => RecoverTunnel("Сеть изменилась. Переподключаю VPN…");

    async Task RecoverTunnel(string message)
    {
        StopCore(keepKillSwitch: true);
        int generation = _connectionGeneration;
        Set(VpnState.Connecting, message);
        await Task.Delay(500);
        if (!_disposed && generation == _connectionGeneration) await StartCore();
    }

    void ReleaseDnsGuard()
    {
        _dnsGuard?.Dispose();
        _dnsGuard = null;
    }

    public void Reconnect()
    {
        ServerName = _s.Current()?.Name ?? "";
        if (State is not (VpnState.On or VpnState.Connecting)) { _ui.Post(_ => Changed?.Invoke(), null); return; }
        _networkRecovery.Reset();
        _plan.reset();
        StopCore(keepKillSwitch: true);
        Thread.Sleep(500);
        Connect();
    }

    static NetworkInterface? Tun() =>
        NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == XrayConfig.TunName);

    /// <summary>Байты за сеанс (принято, отправлено).</summary>
    public (long Rx, long Tx) Traffic()
    {
        if (State != VpnState.On || TestSocksPort > 0) return (0, 0);
        try
        {
            var st = Tun()?.GetIPStatistics();
            return st is null ? (0, 0) : (st.BytesReceived - _rx0, st.BytesSent - _tx0);
        }
        catch { return (0, 0); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= NetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= NetworkChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Stop();
        _watchdog.Stop();
        _networkDebounce.Stop();
    }
}
