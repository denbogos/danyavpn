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
    Microsoft.Win32.SafeHandles.SafeFileHandle? _coreJob;

    // Xray reads the profile from stdin only after assignment. A failed
    // assignment cannot leave a configured tunnel without its WFP owner.
    internal static Microsoft.Win32.SafeHandles.SafeFileHandle OwnCore(Process child)
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        try
        {
            if (job.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var limits = new JobLimits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobLimits>()) ||
                !AssignProcessToJobObject(job, child.SafeHandle))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return job;
        }
        catch { job.Dispose(); throw; }
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, Windows x64 only.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    struct JobLimits { [FieldOffset(16)] public uint Flags; }
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job, int type, ref JobLimits limits, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(Microsoft.Win32.SafeHandles.SafeFileHandle job, Microsoft.Win32.SafeHandles.SafeProcessHandle process);
    DnsLeakGuard? _dnsGuard;
    bool _guardRefreshFailed;
    bool IsFullMode => string.Equals(_s.Mode, "full", StringComparison.OrdinalIgnoreCase);
    public bool KillSwitchBlocking => _dnsGuard != null && _s.KillSwitch && State == VpnState.Error;
    internal string QBitStatus => TestSocksPort != 0 ? "Тестовый режим" :
        _guardRefreshFailed ? "Действуют прежние правила" :
        State == VpnState.Connecting ? "Подключение…" :
        _dnsGuard == null ? "Правила не активны" :
        IsFullMode ? "Заблокировано (режим «Всё через VPN»)" :
        !_s.QBitDirect ? "Заблокировано" :
        !_dnsGuard.QBitInstalled ? "Нет стандартной установки" :
        _dnsGuard.QBitAllowed ? "Прямой IPv4 разрешён" : "Нет разрешённого маршрута";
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
    public bool MeasuringSpeed { get; set; }
    string _networkKey = "";
    static readonly TimeSpan EndpointCacheTtl = TimeSpan.FromMinutes(10);
    readonly Dictionary<string, (string Ip, DateTime At)> _resolvedEndpoints = new(StringComparer.OrdinalIgnoreCase);
    string? _currentEndpointHost;
    bool _checkingLink, _disposed;

    public TunnelHealth Health { get; private set; }
    public long CheckMs { get; private set; } = -1;
    public DateTime? CheckedAt { get; private set; }
    public string HealthDetail { get; private set; } = "";

    // Session-local only. Do not write profile addresses or timestamps to disk.
    DateTime? _lastOk;
    string _lastOkLink = "";
    void RecordSuccess()
    {
        _lastOkLink = ConnectedLink ?? "";
        _lastOk = DateTime.Now;
    }
    public DateTime? LastSuccess => _lastOkLink.Length>0 && _lastOkLink==_s.Selected ? _lastOk : null;
    public bool NoNetwork => TestSocksPort==0 && State==VpnState.On && Health==TunnelHealth.Failed && _networkKey.Length==0;
    public bool Recovering { get; private set; }
    public string HealthTitle => Health switch
    {
        TunnelHealth.Ok => TestSocksPort > 0 ? "Трафик через прокси идёт" : "Трафик через VPN идёт",
        TunnelHealth.Failed when NoNetwork => "Нет сети",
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
            if (State == VpnState.On && TestSocksPort == 0) RefreshProtection();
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
        if (st != VpnState.Connecting) Recovering=false;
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

    bool TryGetCachedEndpoint(string host, out string ip)
    {
        if (_resolvedEndpoints.TryGetValue(host, out var entry) &&
            entry.Ip.Length > 0 &&
            DateTime.UtcNow - entry.At < EndpointCacheTtl)
        {
            ip = entry.Ip;
            return true;
        }
        _resolvedEndpoints.Remove(host);
        ip = "";
        return false;
    }

    void InvalidateCurrentEndpoint()
    {
        if (!string.IsNullOrEmpty(_currentEndpointHost))
            _resolvedEndpoints.Remove(_currentEndpointHost);
    }

    void FailStartPreservingKillSwitch(string message)
    {
        if (TestSocksPort == 0 && _dnsGuard is not null && _s.KillSwitch)
        {
            Set(VpnState.Error, message + " Kill Switch блокирует трафик — выберите сервер или выключите Kill Switch.");
            return;
        }
        ReleaseDnsGuard();
        Set(VpnState.Error, message);
    }

    void ApplyPreTunGuardOrLog(string context)
    {
        try
        {
            // A missing core must not prevent replacing the active tunnel's permits.
            var path = Path.Combine(CoreDir, "xray.exe");
            ApplyDnsGuard(0, File.Exists(path) ? path : null);
        }
        catch (Exception ex)
        {
            _guardRefreshFailed = true;
            Log($"Не удалось обновить Kill Switch ({context}): {ex.Message}");
        }
    }

    async Task StartCore()
    {
        _stopping = false;
        int generation = ++_connectionGeneration;
        try
        {
            var single = _s.Current();
            if (single is null) { FailStartPreservingKillSwitch(_s.AllServers().Any() ? "Выберите сервер вручную" : "Нет сервера — нажмите ＋ и добавьте ссылку или подписку."); return; }
            if (TestSocksPort == 0)
            {
                var foreign = ForeignVpn();
                if (foreign is not null) { FailStartPreservingKillSwitch($"Сначала выключите другой VPN ({foreign}) — два сразу мешают друг другу."); return; }
            }
            var xray = Path.Combine(CoreDir, "xray.exe");
            if (!File.Exists(xray)) { FailStartPreservingKillSwitch("Нет движка: " + xray); return; }

            var profile = RouteProfile.Load(_s.ProfilePath(), _s.Mode,
                GeoAssets.IsRunetfreedomActive(CoreDir),
                Path.Combine(AppSettings.Dir, "routing-overlay.user.json"));

            System.Text.Json.Nodes.JsonObject cfg;
            System.Text.Json.Nodes.JsonObject snapshot;
            string logTitle;

            {
                var cur = single;
                var link = Link.Parse(cur.Link);
                ServerName = cur.Name;
                ConnectedLink = cur.Link;
                _currentEndpointHost = link.Host;
                logTitle = cur.Name;
                Set(VpnState.Connecting, "Подключаюсь…");

                // H1: ставим pre-TUN WFP-защиту ДО любого DNS-резолва домена сервера,
                // чтобы исключить утечку на открытый порт 53 даже при первом подключении.
                if (TestSocksPort == 0)
                {
                    ApplyDnsGuard(0, xray);
                }

                string? endpointIp = null;
                if (TestSocksPort == 0 && !System.Net.IPAddress.TryParse(link.Host, out _))
                {
                    if (TryGetCachedEndpoint(link.Host, out var cached))
                    {
                        endpointIp = cached;
                    }
                    else
                    {
                        endpointIp = await ResolveEndpointViaDohAsync(link.Host);
                        if (_disposed || generation != _connectionGeneration) return;
                        _resolvedEndpoints[link.Host] = (endpointIp, DateTime.UtcNow);
                    }
                }
                else if (TestSocksPort == 0)
                {
                    _resolvedEndpoints[link.Host] = (link.Host, DateTime.UtcNow);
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
            _xray = p;
            _coreJob = OwnCore(p);
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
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
            InvalidateCurrentEndpoint();
            if (TestSocksPort == 0 && !_stopping && ex is not FormatException and not ArgumentException)
            {
                StopCore(keepKillSwitch: true);
                _stopping = false;
                ScheduleRetry(ex.Message);
            }
            else if (TestSocksPort == 0 && !_stopping && _dnsGuard is not null && _s.KillSwitch)
            {
                StopCore(keepKillSwitch: true);
                Set(VpnState.Error, ex.Message + " Kill Switch блокирует трафик — выберите другой сервер или выключите VPN.");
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
        try
        {
            for (int i = 0; i < 40 && p == _xray && !p.HasExited; i++)
            {
                var ni = Tun();
                if (ni is not null && ni.OperationalStatus == OperationalStatus.Up)
                {
                    var ipv4 = ni.GetIPProperties().GetIPv4Properties()
                        ?? throw new InvalidOperationException("У адаптера VPN нет индекса IPv4.");
                    ApplyDnsGuard(ipv4.Index, Path.Combine(CoreDir, "xray.exe"));
                    FlushDnsCache();
                    var st = ni.GetIPStatistics();
                    _rx0 = st.BytesReceived; _tx0 = st.BytesSent;
                    SetReady(p);
                    return;
                }
                await Task.Delay(250);
            }
            if (p == _xray && !p.HasExited)
            {
                InvalidateCurrentEndpoint();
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
        catch (Exception ex)
        {
            if (_disposed || p != _xray) return;
            InvalidateCurrentEndpoint();
            Log("Ошибка ожидания адаптера VPN: " + ex.Message);
            if (!_stopping && _s.KillSwitch && TestSocksPort == 0)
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
            RecordSuccess();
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
                RecordSuccess();
                _plan.healthy();
                _restarts=0;
                _watchdog.Interval=TimeSpan.FromSeconds(60);
                Health=TunnelHealth.Ok;
                CheckMs=r.Ms;
                CheckedAt=DateTime.Now;
                HealthDetail="";
                Changed?.Invoke();
                return;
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
            if (BuildConfig.IsPersonal && _s.Current()?.Link != ConnectedLink) return;
            _plan.restarted(now);
            await RecoverTunnel("Связь через VPN пропала. Переподключаю…");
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
        _coreJob?.Dispose();
        _coreJob = null;
        _xray = null; Since = null;
        if (!_stopping && _s.KillSwitch && TestSocksPort == 0)
        {
            ApplyPreTunGuardOrLog("OnExited");
        }
        else
        {
            ReleaseDnsGuard();
        }
        if (_stopping) { Set(VpnState.Off); return; }
        InvalidateCurrentEndpoint();
        _networkRecovery.Reset();
        ScheduleRetry("Движок остановился.");
    }

    void ScheduleRetry(string reason)
    {
        if (_disposed || _stopping) return;
        InvalidateCurrentEndpoint();
        int delay = RetryDelays[Math.Min(_restarts, RetryDelays.Length - 1)];
        _restarts++;
        int generation = _connectionGeneration;
        Recovering = true;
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

    void StopCore(bool keepKillSwitch = false, bool waitForExit = true)
    {
        Recovering = false;
        _stopping = true;
        ++_connectionGeneration;
        ResetHealth();
        var p = _xray;
        _coreJob?.Dispose();
        _coreJob = null;
        try { if (p is not null && !p.HasExited) { p.Kill(); if (waitForExit) p.WaitForExit(3000); } } catch { }
        try { if (File.Exists(ConfigPath)) File.Delete(ConfigPath); } catch { }
        if (keepKillSwitch && _s.KillSwitch && TestSocksPort == 0)
        {
            ApplyPreTunGuardOrLog("StopCore");
        }
        else
        {
            ReleaseDnsGuard();
        }
        FlushDnsCache();
        _xray = null; Since = null;
        Set(VpnState.Off);
    }

    void ApplyDnsGuard(int tunIndex, string? xrayExePath)
    {
        bool allowQBit = _s.QBitDirect && !IsFullMode && (tunIndex > 0 || !_s.KillSwitch);
        var next = DnsLeakGuard.Start(tunIndex, _s.BlockIpv6, _s.KillSwitch, xrayExePath, allowQBit);
        var prev = _dnsGuard;
        _dnsGuard = next;
        _guardRefreshFailed = false;
        prev?.Dispose();
    }

    // Install the replacement before releasing the old WFP session.
    // Never use the pre-TUN rule set to replace an active tunnel on lookup failure.
    internal bool RefreshProtection()
    {
        if (_disposed || TestSocksPort != 0 || _dnsGuard == null) return true;
        try
        {
            int index = 0;
            if (State == VpnState.On)
                index = Tun()?.GetIPProperties().GetIPv4Properties()?.Index
                    ?? throw new InvalidOperationException("Нет индекса активного адаптера");
            ApplyDnsGuard(index, Path.Combine(CoreDir, "xray.exe"));
            return true;
        }
        catch (Exception ex)
        {
            _guardRefreshFailed = true;
            Log("Не удалось обновить правила сети: " + ex.Message);
            return false;
        }
        finally { Changed?.Invoke(); }
    }

    Task RecoverAfterNetworkChange() => RecoverTunnel("Сеть изменилась. Переподключаю VPN…");

    async Task RecoverTunnel(string message)
    {
        int startGen = _connectionGeneration;
        // При восстановлении того же сервера сбрасываем кэш IP, чтобы подхватить смену адреса через DoH.
        var selected = _s.Current();
        if (selected is not null && string.Equals(selected.Link, ConnectedLink, StringComparison.Ordinal))
            InvalidateCurrentEndpoint();

        // Если переходим на другой доменный сервер, пока старый туннель ещё поднят — заранее кэшируем IP.
        if (TestSocksPort == 0 && State == VpnState.On && selected is not null &&
            !string.Equals(selected.Link, ConnectedLink, StringComparison.Ordinal))
        {
            try
            {
                var nextLink = Link.Parse(selected.Link);
                if (!System.Net.IPAddress.TryParse(nextLink.Host, out _) && !TryGetCachedEndpoint(nextLink.Host, out _))
                {
                    var addrs = await System.Net.Dns.GetHostAddressesAsync(nextLink.Host).WaitAsync(TimeSpan.FromSeconds(3));
                    if (_disposed || startGen != _connectionGeneration) return;
                    var ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
                    if (ip is not null) _resolvedEndpoints[nextLink.Host] = (ip.ToString(), DateTime.UtcNow);
                }
            }
            catch { }
        }
        if (_disposed || startGen != _connectionGeneration) return;
        var previous = _xray;
        StopCore(keepKillSwitch: true, waitForExit: false);
        int generation = _connectionGeneration;
        Recovering = true;
        Set(VpnState.Connecting, message);
        if (previous != null)
        {
            try { await previous.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (InvalidOperationException) { }
            catch (TimeoutException)
            {
                if (!_disposed && generation == _connectionGeneration)
                    Set(VpnState.Error, "Ядро не остановилось. Повторите подключение.");
                return;
            }
        }
        await Task.Delay(500);
        if (!_disposed && generation == _connectionGeneration) await StartCore();
    }

    static async Task<string> ResolveEndpointViaDohAsync(string host)
    {
        byte[] query = BuildDnsAQuery(host);
        (string Ip, string Sni)[] resolvers =
        [
            ("77.88.8.8", "common.dot.dns.yandex.net"),
            ("77.88.8.1", "common.dot.dns.yandex.net"),
            ("1.1.1.1", "cloudflare-dns.com"),
            ("8.8.8.8", "dns.google"),
        ];
        Exception? lastErr = null;
        foreach (var (ip, sni) in resolvers)
        {
            try
            {
                using var handler = new System.Net.Http.SocketsHttpHandler
                {
                    UseProxy = false,
                    ConnectTimeout = TimeSpan.FromSeconds(3),
                    ConnectCallback = async (_, ct) =>
                    {
                        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                        try
                        {
                            await s.ConnectAsync(System.Net.IPAddress.Parse(ip), 443, ct);
                            return new NetworkStream(s, ownsSocket: true);
                        }
                        catch { s.Dispose(); throw; }
                    },
                };
                using var client = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, $"https://{sni}/dns-query")
                {
                    Content = new System.Net.Http.ByteArrayContent(query),
                };
                req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");
                req.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/dns-message"));
                using var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) continue;
                var wire = await resp.Content.ReadAsByteArrayAsync();
                var addr = ParseFirstARecord(wire);
                if (addr is not null) return addr;
            }
            catch (Exception ex) { lastErr = ex; }
        }
        throw new InvalidOperationException($"Не удалось определить IP для {host} через DoH.", lastErr);
    }

    static byte[] BuildDnsAQuery(string host)
    {
        var labels = host.TrimEnd('.').Split('.');
        using var ms = new MemoryStream(64);
        ms.Write([0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        foreach (var label in labels)
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(label);
            if (bytes.Length == 0 || bytes.Length > 63) throw new FormatException("Недопустимое доменное имя сервера.");
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.Write([0x00, 0x00, 0x01, 0x00, 0x01]);
        return ms.ToArray();
    }

    static string? ParseFirstARecord(byte[] buf)
    {
        if (buf.Length < 12 || (buf[3] & 0x0F) != 0) return null;
        int qd = (buf[4] << 8) | buf[5];
        int an = (buf[6] << 8) | buf[7];
        int off = 12;
        static int SkipName(byte[] b, int o)
        {
            int guard = 0;
            while (o < b.Length && guard++ < 64)
            {
                byte len = b[o];
                if (len == 0) return o + 1;
                if ((len & 0xC0) == 0xC0) return o + 2 <= b.Length ? o + 2 : -1;
                o += 1 + len;
            }
            return -1;
        }
        for (int i = 0; i < qd; i++)
        {
            off = SkipName(buf, off);
            if (off < 0 || off + 4 > buf.Length) return null;
            off += 4;
        }
        for (int i = 0; i < an; i++)
        {
            off = SkipName(buf, off);
            if (off < 0 || off + 10 > buf.Length) return null;
            int type = (buf[off] << 8) | buf[off + 1];
            int cls = (buf[off + 2] << 8) | buf[off + 3];
            int rdlen = (buf[off + 8] << 8) | buf[off + 9];
            off += 10;
            if (off + rdlen > buf.Length) return null;
            if (type == 1 && cls == 1 && rdlen == 4)
                return new System.Net.IPAddress(buf.AsSpan(off, 4)).ToString();
            off += rdlen;
        }
        return null;
    }

    void ReleaseDnsGuard()
    {
        _guardRefreshFailed = false;
        _dnsGuard?.Dispose();
        _dnsGuard = null;
    }

    public void Reconnect()
    {
        ServerName = _s.Current()?.Name ?? "";
        if (State == VpnState.Error && _dnsGuard is not null)
        {
            if (!_s.KillSwitch) { Stop(); return; }
            _networkRecovery.Reset();
            _plan.reset();
            _restarts = 0;
            _ = RecoverTunnel("Применяю настройки…");
            return;
        }
        if (State is not (VpnState.On or VpnState.Connecting)) { _ui.Post(_ => Changed?.Invoke(), null); return; }
        _networkRecovery.Reset();
        _plan.reset();
        _restarts = 0;
        _ = RecoverTunnel("Применяю настройки…");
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
