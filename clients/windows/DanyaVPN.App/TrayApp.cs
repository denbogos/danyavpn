using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DanyaVPN.UI;
using WinForms = System.Windows.Forms;

namespace DanyaVPN;

/// <summary>Значок в трее + окно Avalonia + VPN. Все команды интерфейса проходят здесь.</summary>
public sealed class TrayApp : IDisposable
{
    public AppSettings Settings { get; }
    public VpnService Vpn { get; }
    readonly IClassicDesktopStyleApplicationLifetime _desktop;
    readonly WinForms.NotifyIcon _tray;
    readonly TrayMenuRenderer _trayRenderer;
    readonly System.Drawing.Font _trayFont = new("Segoe UI", 9.5f);
    readonly MainWindow _window;
    readonly PcRemoteAgent? _remoteAgent;
    DispatcherTimer? _testTimer;
    VpnState _lastState = VpnState.Off;

    // Результаты замеров (живут, пока работает программа)
    double _down = -1, _up = -1;
    bool _speeding;
    string _line = "", _lineKind = "";
    string _speedLine = "", _speedAt = "";
    string? _pinging;

    public TrayApp(IClassicDesktopStyleApplicationLifetime desktop, AppSettings s, bool autostart,
        int testSocksPort = 0, bool autoConnect = false, bool forceConnect = false, string? shotPath = null)
    {
        _desktop = desktop;
        Settings = s;
        Vpn = new VpnService(s) { TestSocksPort = testSocksPort };
        MainWindow.ShotPath = shotPath;
        _window = new MainWindow(this);
        _desktop.MainWindow = _window;

        _tray = new WinForms.NotifyIcon { Visible = true, Icon = Gfx.LogoIcon(32, VpnState.Off, tray: true), Text = "DanyaVPN — отключён" };
        _tray.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) Dispatcher.UIThread.Post(ShowWindow); };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) Dispatcher.UIThread.Post(ShowWindow); };
        _tray.BalloonTipClicked += (_, _) => { if (_balloonIsUpdate) Dispatcher.UIThread.Post(ShowWindow); };
        _trayRenderer = new TrayMenuRenderer(IsDark);
        var menu = new WinForms.ContextMenuStrip
        {
            Renderer = _trayRenderer,
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Padding = new WinForms.Padding(0, 6, 0, 6),
            Font = _trayFont,
            BackColor = TrayMenuRenderer.BackColorFor(IsDark()),
        };
        menu.HandleCreated += (_, _) => Gfx.DarkTitleBar(menu.Handle, IsDark());
        menu.Opened += (_, _) => Gfx.DarkTitleBar(menu.Handle, IsDark());
        menu.Opening += (_, _) => BuildTrayMenu(menu);
        _tray.ContextMenuStrip = menu;

        Vpn.Changed += OnVpnChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnSystemThemeChanged;

        if (!autostart) ShowWindow();
        if (forceConnect || ((autostart || autoConnect) && s.WasConnected))
        {
            if (!s.WasConnected) { s.WasConnected = true; s.Save(); }
            Vpn.Connect();
        }
        if (testSocksPort > 0) StartTestControl();
        if (testSocksPort == 0 && !string.IsNullOrWhiteSpace(s.RemoteToken))
        {
            _remoteAgent = new PcRemoteAgent(s, GetRemoteStatus, RunRemoteCommand);
            _remoteAgent.Start();
        }
    }

    RemotePcStatus GetRemoteStatus() => new(
        State: Vpn.State switch
        {
            VpnState.On => "on",
            VpnState.Connecting => "connecting",
            VpnState.Error => "error",
            _ => "off",
        },
        Health: Vpn.Health switch
        {
            TunnelHealth.Ok => "ok",
            TunnelHealth.Failed => "failed",
            TunnelHealth.Checking => "checking",
            _ => "none",
        },
        PingMs: Vpn.CheckMs,
        Server: SplitFlag(Vpn.ServerName).name,
        Mode: Settings.Mode,
        KillSwitch: Settings.KillSwitch,
        WasConnected: Settings.WasConnected,
        Version: Program.AppVersion,
        Message: !string.IsNullOrWhiteSpace(Vpn.Message) ? Vpn.Message : Vpn.HealthDetail);

    Task<(bool ok, string detail)> RunRemoteCommand(string name, string label) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            switch (name)
            {
                case "connect":
                    if (Vpn.State is not (VpnState.On or VpnState.Connecting))
                    {
                        _down = _up = -1; _speedLine = ""; _line = "";
                        Vpn.Connect();
                    }
                    Settings.WasConnected = true;
                    Settings.Save();
                    PushUi();
                    return (true, "Команда подключения принята.");
                case "disconnect":
                    Vpn.Stop();
                    Settings.WasConnected = false;
                    Settings.Save();
                    PushUi();
                    return (true, "VPN отключён.");
                case "reconnect":
                    _down = _up = -1; _speedLine = ""; _line = "";
                    if (Vpn.State is VpnState.On or VpnState.Connecting)
                        Vpn.Reconnect();
                    else
                        Vpn.Connect();
                    Settings.WasConnected = true;
                    Settings.Save();
                    PushUi();
                    return (true, "Переподключение запущено.");
                case "mode":
                    if (label is not ("ai" or "noru" or "full"))
                        return (false, "Неизвестный режим маршрута.");
                    if (Settings.Mode != label)
                    {
                        Settings.Mode = label;
                        Settings.Save();
                        if (Vpn.State is VpnState.On or VpnState.Connecting) Vpn.Reconnect();
                        PushUi();
                    }
                    return (true, $"Режим: {AppSettings.ModeTitle(label)}.");
                case "killswitch":
                    if (label is not ("on" or "off"))
                        return (false, "Ожидалось on или off.");
                    bool target = label == "on";
                    if (Settings.KillSwitch != target)
                    {
                        Settings.KillSwitch = target;
                        Settings.Save();
                        if (Vpn.State is VpnState.On or VpnState.Connecting) Vpn.Reconnect();
                        PushUi();
                    }
                    return (true, target ? "Kill Switch включён." : "Kill Switch выключен.");
                default:
                    return (false, $"Неизвестная команда: {name}");
            }
        }).GetTask();

    void OnSystemThemeChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Settings.Theme == "auto")
            Dispatcher.UIThread.Post(_window.ApplyTheme);
    }

    /// <summary>
    /// Только тестовый режим (--test): команды из файла testcmd.txt — «shot путь.png», «dlg settings», «cmd {json}», «wait мс», «size ш в».
    /// Нужно, чтобы проверять окно с ПК, не трогая экран пользователя.
    /// </summary>
    void StartTestControl()
    {
        var file = Path.Combine(AppSettings.Dir, "testcmd.txt");
        var logFile = Path.Combine(AppSettings.Dir, "testcmd.log");
        void LogError(string msg) { try { File.AppendAllText(logFile, $"{DateTime.Now:HH:mm:ss.fff} {msg}{Environment.NewLine}"); } catch { } }
        _testTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        bool busy = false;
        _testTimer.Tick += async (_, _) =>
        {
            if (busy || !File.Exists(file)) return;
            string[] lines;
            try { lines = File.ReadAllLines(file); File.Delete(file); } catch (Exception ex) { LogError("Read error: " + ex); return; }
            busy = true;
            try
            {
                foreach (var l in lines)
                {
                    if (string.IsNullOrWhiteSpace(l)) continue;
                    if (l.StartsWith("shot ")) await _window.Shot(l[5..].Trim());
                    else if (l.StartsWith("dlg ")) _window.OpenDialogByName(l[4..].Trim());
                    else if (l.StartsWith("cmd "))
                    {
                        var m = JsonNode.Parse(l[4..])!.AsObject();
                        Command(m["cmd"]!.GetValue<string>(), m);
                    }
                    else if (l.StartsWith("openmenu ")) _window.OpenGroupMenuForTest(l[9..].Trim());
                    else if (l.StartsWith("preview "))
                    {
                        var p = JsonNode.Parse(l[8..])!.AsObject();
                        var baseState = StateForUi();
                        bool? dark = p["dark"]?.GetValue<bool>();
                        string? vpnState = p["state"]?.GetValue<string>();
                        bool? speeding = p["speeding"]?.GetValue<bool>();
                        long? latMs = p["latMs"]?.GetValue<long>();
                        double? down = p["down"]?.GetValue<double>();
                        double? up = p["up"]?.GetValue<double>();
                        string? healthTitle = p["healthTitle"]?.GetValue<string>();
                        string? healthState = p["healthState"]?.GetValue<string>();
                        string? selectedId = p["selectedLink"]?.GetValue<string>();
                        string? expandGroup = p["expandGroup"]?.GetValue<string>();
                        bool? collapseOwn = p["collapseOwn"]?.GetValue<bool>();
                        string? mode = p["mode"]?.GetValue<string>();
                        string? uptime = p["uptime"]?.GetValue<string>();
                        string? rx = p["rx"]?.GetValue<string>();
                        string? tx = p["tx"]?.GetValue<string>();

                        var groups = baseState.Groups.Select(g =>
                        {
                            bool collapsed = g.Id == "own"
                                ? (collapseOwn ?? g.Collapsed)
                                : (expandGroup is not null ? g.Id != expandGroup : g.Collapsed);
                            var all = g.All.Select(srv =>
                            {
                                bool isSel = selectedId is not null ? srv.Link == selectedId : srv.Sel;
                                bool isConn = (vpnState ?? baseState.State) == "On" && isSel;
                                return srv with { Sel = isSel, Connected = isConn };
                            }).ToList();
                            return g with { Collapsed = collapsed, All = all };
                        }).ToList();

                        var nextState = baseState with
                        {
                            Dark = dark ?? baseState.Dark,
                            State = vpnState ?? baseState.State,
                            Test = false,
                            Uptime = uptime ?? (vpnState == "On" ? "1:06:09" : baseState.Uptime),
                            Rx = rx ?? (vpnState == "On" ? "3,1 ГБ" : baseState.Rx),
                            Tx = tx ?? (vpnState == "On" ? "129 МБ" : baseState.Tx),
                            Mode = mode ?? baseState.Mode,
                            Groups = groups,
                            Health = baseState.Health with
                            {
                                Title = healthTitle ?? (vpnState == "On" ? "Трафик через VPN идёт" : baseState.Health.Title),
                                State = healthState ?? (vpnState == "On" ? "Ok" : baseState.Health.State),
                            },
                            Check = baseState.Check with
                            {
                                Ms = latMs ?? baseState.Check.Ms,
                                Down = down ?? baseState.Check.Down,
                                Up = up ?? baseState.Check.Up,
                                Speeding = speeding ?? baseState.Check.Speeding,
                                Phase = p["phase"]?.GetValue<int>() ?? 0,
                            },
                        };
                        var activeSrv = groups.SelectMany(g => g.All).FirstOrDefault(x => x.Sel || x.Connected);
                        if (activeSrv is not null)
                        {
                            nextState = nextState with
                            {
                                Server = activeSrv.FullName,
                                ServerFlag = activeSrv.Flag,
                                ServerLabel = activeSrv.Name,
                                Current = new UiCurrentServer(activeSrv.Flag, activeSrv.Name, activeSrv.Desc),
                            };
                        }
                        _window.Push(nextState);
                    }
                    else if (l.StartsWith("wait ")) await Task.Delay(int.Parse(l[5..].Trim()));
                    else if (l.StartsWith("size "))
                    {
                        var p = l[5..].Trim().Split(' ');
                        _window.Width = int.Parse(p[0]);
                        _window.Height = int.Parse(p[1]);
                    }
                }
            }
            catch (Exception ex) { LogError("ERROR: " + ex); }
            finally { busy = false; }
        };
        _testTimer.Start();
    }

    public bool IsDark() => Settings.Theme == "amoled" || Settings.Theme == "dark" || (Settings.Theme == "auto" && Palette.SystemIsDark());

    WindowsUpdate.Plan? _pending;
    WindowsUpdate.PublicRelease? _pendingPublic;
    bool _updating, _quitting, _balloonIsUpdate;
    public bool IsQuitting => _quitting;
    DateTime _nextCheck, _nextShowCheck;
    string _updateText = BuildConfig.IsPersonal ? "Проверка через подключение к серверу DanyaVPN" : "Проверка обновлений через GitHub Releases";
    public string UpdateText => _updateText;
    public bool UpdateBusy => _updating;
    public bool HasUpdate => _pending != null || _pendingPublic != null;

    async Task Update(bool install, bool automatic = false, bool notifyResult = false)
    {
        if (!BuildConfig.IsPersonal)
        {
            await UpdatePublicAsync(install, automatic, notifyResult);
            return;
        }
        if (_updating || _quitting) return;
        _updating = true;
        _updateText = "Проверяю обновления…";
        PushUi();
        try
        {
            bool endpointChanged = false;
            try { endpointChanged = await EndpointManifest.FetchAndApplyAsync(Settings); }
            catch { }
            if (_quitting) return;
            if (endpointChanged)
            {
                if (Vpn.State == VpnState.On)
                {
                    Vpn.Reconnect();
                    _updateText = "Адрес сервера DanyaVPN обновлён — переподключаю VPN";
                }
                else
                {
                    _updateText = "Адрес сервера DanyaVPN обновлён — можно подключаться";
                }
                return;
            }
            if (Vpn.State != VpnState.On || Vpn.TestSocksPort != 0)
            {
                _updateText = "Сначала подключитесь к серверу DanyaVPN";
                if (notifyResult) { if (_window.IsVisible) _window.Toast(_updateText); else Balloon(_updateText); }
                return;
            }
            var plan = await WindowsUpdate.Check();
            if (_quitting) return;
            if (plan is null || plan.Changes.Count == 0)
            {
                _pending = null;
                _updateText = plan is null
                    ? "Установленная версия новее версии канала"
                    : "Установлены последние версии";
                if (notifyResult) { if (_window.IsVisible) _window.Toast(_updateText); else Balloon(_updateText); }
            }
            else if (!install || _pending == null || !_pending.Manifest.SequenceEqual(plan.Manifest))
            {
                _pending = plan;
                _updateText = plan.Description;
                if (notifyResult && _window.IsVisible) _window.Toast("Доступно обновление · " + _updateText);
                if (automatic || (notifyResult && !_window.IsVisible))
                    Balloon("Доступно обновление · " + _updateText + ". Нажмите, чтобы открыть.", isUpdate: true);
            }
            else
            {
                var progress = new Progress<string>(text =>
                {
                    if (!_quitting && _updating) { _updateText = text; PushUi(); }
                });
                var worker = await Task.Run(() => WindowsUpdate.Stage(plan, progress));
                if (_quitting) return;
                Settings.WasConnected = Vpn.State == VpnState.On;
                Settings.Save();
                if (_window.IsVisible)
                {
                    try { File.WriteAllText(Path.Combine(AppSettings.Dir, ".ota-reopen"), "1"); } catch { }
                }
                WindowsUpdate.Launch(worker);
                Quit();
            }
        }
        catch (Exception ex)
        {
            _updateText = ex switch
            {
                System.Security.Cryptography.CryptographicException => "Подпись или сумма файла не совпала. Установка отменена.",
                HttpRequestException or TaskCanceledException => "Канал недоступен. Проверьте подключение к серверу DanyaVPN.",
                _ => "Обновление не выполнено · " + ex.GetType().Name
            };
            if (notifyResult) { if (_window.IsVisible) _window.Toast(_updateText); else Balloon(_updateText); }
            if (automatic) _nextCheck = DateTime.UtcNow.AddMinutes(30);
        }
        finally
        {
            _updating = false;
            if (!_quitting) PushUi();
        }
    }

    async Task UpdatePublicAsync(bool install, bool automatic, bool notifyResult)
    {
        if (_updating || _quitting) return;
        _updating = true;
        _updateText = "Проверяю обновления…";
        PushUi();
        try
        {
            var rel = await WindowsUpdate.CheckPublicAsync();
            if (_quitting) return;
            if (rel == null)
            {
                _pendingPublic = null;
                _updateText = "Установлена последняя версия";
                if (notifyResult) { if (_window.IsVisible) _window.Toast(_updateText); else Balloon(_updateText); }
            }
            else if (!install || _pendingPublic?.Version != rel.Version)
            {
                _pendingPublic = rel;
                _updateText = $"Доступна версия {rel.Version}";
                if (notifyResult && _window.IsVisible) _window.Toast("Доступно обновление · " + _updateText);
                if (automatic || (notifyResult && !_window.IsVisible))
                    Balloon("Доступно обновление · " + _updateText + ". Нажмите, чтобы открыть.", isUpdate: true);
            }
            else
            {
                var progress = new Progress<string>(text =>
                {
                    if (!_quitting && _updating) { _updateText = text; PushUi(); }
                });
                var path = await WindowsUpdate.DownloadPublicAssetAsync(rel, progress);
                if (_quitting) return;
                if (path != null)
                {
                    _updateText = $"Файл проверен и сохранён: {Path.GetFileName(path)}";
                    Open(path);
                }
                else if (Uri.TryCreate(rel.HtmlUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
                    && string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                {
                    _updateText = $"Открываю страницу релиза {rel.Version}";
                    Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            _updateText = ex switch
            {
                System.Security.Cryptography.CryptographicException => "Контрольная сумма файла не совпала. Загрузка отменена.",
                HttpRequestException or TaskCanceledException => "GitHub Releases недоступен. Попробуйте позже.",
                _ => "Обновление не выполнено · " + ex.GetType().Name
            };
            if (notifyResult) { if (_window.IsVisible) _window.Toast(_updateText); else Balloon(_updateText); }
            if (automatic) _nextCheck = DateTime.UtcNow.AddMinutes(30);
        }
        finally
        {
            if (!_quitting && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Settings.GeoUpdatedAt > 24L * 3600_000)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (updated, _) = await GeoUpdater.UpdateAsync(Settings, VpnService.CoreDir);
                        if (updated && !_quitting)
                            Dispatcher.UIThread.Post(() => { if (Vpn.State == VpnState.On) Vpn.Reconnect(); PushUi(); });
                    }
                    catch { }
                });
            }
            _updating = false;
            if (!_quitting) PushUi();
        }
    }

    void PushUi() => Dispatcher.UIThread.Post(() => { if (!_quitting) _window.Push(StateForUi()); });

    void OnVpnChanged()
    {
        if (_quitting) return;
        bool canAutoCheck = BuildConfig.IsPersonal
            ? (Vpn.State == VpnState.On && Vpn.Health == TunnelHealth.Ok)
            : true;
        if (canAutoCheck && Settings.AutoUpdates
            && Vpn.TestSocksPort == 0 && DateTime.UtcNow >= _nextCheck)
        {
            _nextCheck = DateTime.UtcNow.AddHours(2);
            _ = Update(false, true);
        }
        _tray.Icon = Gfx.LogoIcon(32, Vpn.State, tray: true);
        var t = Vpn.State switch
        {
            VpnState.On => $"DanyaVPN — {Vpn.HealthTitle} · {SplitFlag(Vpn.ServerName).name}",
            VpnState.Connecting => "DanyaVPN — подключается",
            VpnState.Error => "DanyaVPN — ошибка",
            _ => "DanyaVPN — отключён",
        };
        _tray.Text = t.Length > 63 ? t[..63] : t;
        if (Vpn.State == VpnState.Error && _lastState != VpnState.Error && !_window.IsVisible)
            _tray.ShowBalloonTip(5000, "DanyaVPN", Vpn.Message, WinForms.ToolTipIcon.Warning);
        if (Vpn.State != VpnState.On || Vpn.Since != _speedSession) _speedCancel?.Cancel();
        if (Vpn.State != VpnState.On) { _down = _up = -1; _speedLine = ""; _speedAt = ""; if (!_speeding) _line = ""; }
        _lastState = Vpn.State;
        _remoteAgent?.NotifyStateChanged();
        PushUi();
    }

    public void Balloon(string text, bool isUpdate = false)
    {
        _balloonIsUpdate = isUpdate;
        _tray.ShowBalloonTip(4000, "DanyaVPN", text, WinForms.ToolTipIcon.Info);
    }

    public void NotifyUpdated(string version)
    {
        var text = "Обновление установлено · " + version;
        if (_window.IsVisible) _window.Toast(text);
        else Balloon(text);
    }

    public void OnWindowShown()
    {
        _ = Task.Run(async () =>
        {
            await Subscriptions.RefreshStale(Settings);
            PushUi();
        });
        bool canCheckOnShow = BuildConfig.IsPersonal
            ? (Vpn.State == VpnState.On && Vpn.Health == TunnelHealth.Ok)
            : true;
        if (Settings.AutoUpdates && canCheckOnShow
            && Vpn.TestSocksPort == 0 && !_updating && DateTime.UtcNow >= _nextShowCheck)
        {
            _nextShowCheck = DateTime.UtcNow.AddMinutes(5);
            _ = Update(false, automatic: true);
        }
    }

    // ==================== Команды интерфейса ====================

    public void Command(string cmd, JsonObject? m = null)
    {
        string S(string k) => m?[k]?.GetValue<string>() ?? "";
        switch (cmd)
        {
            case "autoUpdates": Settings.AutoUpdates = !Settings.AutoUpdates; Settings.Save(); break;
            case "checkUpdate": _ = Update(false); break;
            case "checkUpdateNotify": _ = Update(false, notifyResult: true); break;
            case "installUpdate": _ = Update(true); break;
            case "toggle": Toggle(); break;
            case "select": Select(S("link")); break;
            case "mode":
                if (Settings.Mode != S("key")) { Settings.Mode = S("key"); Settings.Save(); Vpn.Reconnect(); }
                break;
            case "toggleGroup": { var g = S("id"); Settings.SetCollapsed(g, !Settings.Collapsed(g)); Settings.Save(); break; }
            case "groupMove": Settings.Move(S("id"), m?["dir"]?.GetValue<int>() ?? 0); Settings.Save(); break;
            case "cancelPing": _pingCancel?.Cancel(); break;
            case "pingAll": Ping(Settings.AllServers().Select(x => x.Link).ToList(), "all"); break;
            case "pingGroup":
            {
                var id = S("id");
                var list = id == "own" ? Settings.Servers : Settings.Subs.FirstOrDefault(x => x.Id == id)?.Servers ?? [];
                Ping(list.Select(x => x.Link).ToList(), id);
                break;
            }
            case "check": Check(); break;
            case "speed": Speed(); break;
            case "addClipboard":
            {
                string clip = "";
                try { if (WinForms.Clipboard.ContainsText()) clip = WinForms.Clipboard.GetText(); } catch { }
                AddText(clip);
                break;
            }
            case "importFile": _ = ImportFileAsync(); return;
            case "addSub": AddSub(S("url")); break;
            case "rename":
            {
                var s = Settings.Servers.FirstOrDefault(x => x.Link == S("link"));
                if (s is not null) { s.Name = S("name"); Settings.Save(); if (Settings.Current() == s) Vpn.Reconnect(); }
                break;
            }
            case "srvMove":
            {
                var s = Settings.Servers.FirstOrDefault(x => x.Link == S("link"));
                if (s is null) break;
                int i = Settings.Servers.IndexOf(s), j = i + (m?["dir"]?.GetValue<int>() ?? 0);
                if (j < 0 || j >= Settings.Servers.Count) break;
                (Settings.Servers[i], Settings.Servers[j]) = (Settings.Servers[j], Settings.Servers[i]);
                Settings.Save();
                break;
            }
            case "delete":
            {
                var s = Settings.Servers.FirstOrDefault(x => x.Link == S("link"));
                if (s is null) break;
                var wasCur = Settings.Current() == s;
                Settings.Servers.Remove(s);
                if (wasCur) { Settings.Selected = Settings.Current()?.Link ?? ""; if (Settings.Current() is null) Vpn.Stop(); else Vpn.Reconnect(); }
                Settings.Save();
                break;
            }
            case "copy":
                try { WinForms.Clipboard.SetText(S("link")); } catch { }
                _window.Toast("Ссылка скопирована. Не пересылайте её чужим — это как пароль.");
                break;
            case "subRefresh":
            {
                var sub = Settings.Subs.FirstOrDefault(x => x.Id == S("id"));
                if (sub is null) break;
                _window.Toast("Обновляю подписку…");
                _ = Task.Run(async () =>
                {
                    var r = await Subscriptions.RefreshOne(Settings, sub);
                    Dispatcher.UIThread.Post(() => { _window.Toast(r); _window.Push(StateForUi()); });
                });
                break;
            }
            case "subRename":
            {
                var sub = Settings.Subs.FirstOrDefault(x => x.Id == S("id"));
                if (sub is not null) { sub.Name = S("name"); Settings.Save(); }
                break;
            }
            case "subDelete":
            {
                var sub = Settings.Subs.FirstOrDefault(x => x.Id == S("id"));
                if (sub is null) break;
                var wasCur = Settings.Current() is { } c && sub.Servers.Contains(c);
                Settings.Subs.Remove(sub);
                if (wasCur) { Settings.Selected = Settings.Current()?.Link ?? ""; if (Settings.Current() is null) Vpn.Stop(); else Vpn.Reconnect(); }
                Settings.Save();
                break;
            }
            case "blockIpv6": Settings.BlockIpv6 = !Settings.BlockIpv6; Settings.Save(); _window.Toast(Settings.BlockIpv6 ? "Блокировка IPv6 включена" : "Блокировка IPv6 выключена"); Vpn.Reconnect(); break;
            case "killSwitch": Settings.KillSwitch = !Settings.KillSwitch; Settings.Save(); _window.Toast(Settings.KillSwitch ? "Kill Switch включён" : "Kill Switch выключен"); Vpn.Reconnect(); break;
            case "updateGeo":
            {
                if (BuildConfig.IsPersonal) { _window.Toast("Базы обновляются через «Проверить обновления»"); break; }
                _window.Toast("Проверяю базы маршрутизации…");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (updated, msg) = await GeoUpdater.UpdateAsync(Settings, VpnService.CoreDir);
                        Dispatcher.UIThread.Post(() =>
                        {
                            _window.Toast(msg);
                            if (updated && Vpn.State == VpnState.On) Vpn.Reconnect();
                            _window.Push(StateForUi());
                        });
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.UIThread.Post(() => { _window.Toast("Ошибка обновления баз: " + ex.Message); _window.Push(StateForUi()); });
                    }
                });
                break;
            }
            case "autostart": try { Autostart.Set(!Autostart.IsOn()); } catch (Exception ex) { _window.Toast(ex.Message); } break;
            case "theme": Settings.Theme = Settings.Theme == "auto" ? "dark" : Settings.Theme == "dark" ? "light" : "auto"; Settings.Save(); _window.ApplyTheme(); return;
            case "setTheme": Settings.Theme = S("v"); Settings.Save(); _window.ApplyTheme(); return;
            case "getLog":
            {
                string text;
                try
                {
                    using var fs = new FileStream(VpnService.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs);
                    var all = sr.ReadToEnd();
                    text = all.Length > 20000 ? all[^20000..] : all;
                }
                catch { text = ""; }
                _window.SetLog(text);
                return;
            }
            case "log": Open(VpnService.LogPath); break;
            case "folder": Open(AppSettings.Dir); break;
            case "quit": Quit(); return;
        }
        PushUi();
    }

    public void Toggle()
    {
        if (Vpn.State is VpnState.On or VpnState.Connecting) { Vpn.Stop(); Settings.WasConnected = false; }
        else { _down = _up = -1; _speedLine = ""; _line = ""; Vpn.Connect(); Settings.WasConnected = true; }
        Settings.Save();
    }

    void Select(string link)
    {
        if (string.Equals(link, AppSettings.AutoSelectKey, StringComparison.OrdinalIgnoreCase))
        {
            if (Settings.IsAuto) return;
            Settings.Selected = AppSettings.AutoSelectKey;
        }
        else
        {
            if (!Vpn.OnBackup && !Settings.IsAuto && Settings.Current()?.Link == link) return;
            Settings.Selected = link;
        }
        Settings.Save();
        _down = _up = -1; _speedLine = ""; _line = "";
        Vpn.Reconnect();
    }

    async Task ImportFileAsync()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Импорт конфигурации VPN",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Конфиги VPN") { Patterns = ["*.yaml", "*.yml", "*.json", "*.txt"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0) return;
        try
        {
            var localPath = files[0].TryGetLocalPath();
            if (string.IsNullOrEmpty(localPath)) { _window.Toast("Не удалось открыть выбранный файл"); return; }
            var fi = new FileInfo(localPath);
            if (fi.Length > 1024 * 1024) { _window.Toast("Файл слишком большой (максимум 1 МБ)"); return; }
            var text = await File.ReadAllTextAsync(localPath, System.Text.Encoding.UTF8);
            AddText(text);
            PushUi();
        }
        catch (Exception ex) { _window.Toast("Не удалось прочитать файл: " + ex.Message); }
    }

    CancellationTokenSource? _pingCancel, _speedCancel;
    int _pingDone, _pingTotal, _phase;
    DateTime? _speedSession;
    bool _checkAfter;

    async void Ping(List<string> links, string group)
    {
        if (_pinging != null) return;
        if (links.Count == 0) { _window.Toast("Сначала добавьте сервер"); return; }
        using var run = new CancellationTokenSource();
        _pingCancel = run;
        _pinging = group;
        _pingDone = 0;
        _pingTotal = links.Distinct().Count();
        PushUi();
        try
        {
            var results = await Task.Run(() => Probe.PingAll(links, run.Token, n =>
                Dispatcher.UIThread.Post(() => {
                    if (_pingCancel != run || run.IsCancellationRequested) return;
                    _pingDone = n;
                    PushUi();
                })));
            if (run.IsCancellationRequested) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var kv in results) Settings.SetPing(kv.Key, kv.Value, now);
            Settings.Save();
            if (Settings.IsAuto && Vpn.State == VpnState.On)
            {
                var nextTop = Settings.TopAutoCandidates(3).Select(x => x.Link).ToList();
                if (!nextTop.SequenceEqual(Vpn.ActiveAutoLinks, StringComparer.Ordinal))
                    Vpn.Reconnect();
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        catch { _window.Toast("Не удалось проверить задержку"); }
        finally { _pinging = null; _pingCancel = null; PushUi(); }
    }

    void Check()
    {
        if (_speeding) { _checkAfter = true; _window.Toast("Проверю задержку после замера скорости"); return; }
        SetLine("", "");
        Vpn.StartHealthCheck();
    }

    async void Speed()
    {
        if (_speedCancel != null) { _speedCancel.Cancel(); return; }
        if (Vpn.State != VpnState.On) return;
        using var run = new CancellationTokenSource();
        _speedCancel = run;
        _speedSession = Vpn.Since;
        var previous = (_down, _up, _speedAt, _speedLine);
        Vpn.MeasuringSpeed = _speeding = true; _phase = 1; _down = _up = -1; _speedLine = _speedAt = "";
        SetLine("", "");
        try
        {
            var (d, u) = await Task.Run(() => Probe.Speed(run.Token, (phase, down, up) =>
                Dispatcher.UIThread.Post(() => {
                    if (_speedCancel != run || run.IsCancellationRequested || Vpn.Since != _speedSession) return;
                    _phase = phase; _down = down; _up = up;
                    PushUi();
                })));
            if (run.IsCancellationRequested || Vpn.Since != _speedSession || Vpn.State != VpnState.On) return;
            _down = d; _up = u;
            if (d < 0 && u < 0) SetLine("Скорость измерить не удалось", "err");
            else { _speedAt = DateTime.Now.ToString("HH:mm"); _speedLine = $"Измерено в {_speedAt} · {Vpn.ServerName}"; }
        }
        catch { _down = _up = -1; if (!run.IsCancellationRequested) SetLine("Ошибка замера скорости", "err"); }
        finally
        {
            bool same = Vpn.State == VpnState.On && Vpn.Since == _speedSession;
            if (same && run.IsCancellationRequested) (_down, _up, _speedAt, _speedLine) = previous;
            _speedCancel = null; Vpn.MeasuringSpeed = _speeding = false; _phase = 0;
            if (_checkAfter && same) Check();
            _checkAfter = false;
            PushUi();
        }
    }
    void SetLine(string text, string kind) { _line = text; _lineKind = kind; PushUi(); }

    void AddText(string text)
    {
        text = text.Trim();
        if (Subscriptions.LooksLikeSub(text)) { AddSub(text); return; }
        var links = Link.ParseAll(text);
        if (links.Count == 0) links = ClashParser.Parse(text);
        if (links.Count == 0) try { links = Link.ParseAll(Link.B64(text)); } catch { }
        if (links.Count == 0) { _window.Toast("В буфере нет ссылки на сервер или подписку"); return; }
        var first = Settings.Current() is null;
        Server? last = null; bool added = false;
        foreach (var l in links) { var (s, a) = Settings.AddServer(l); last = s; added |= a; }
        if (first && last is not null) Settings.Selected = Settings.Servers[0].Link;
        Settings.Save();
        _window.Toast(links.Count > 1 ? $"Добавлено серверов: {links.Count}" : (added ? "Сервер добавлен: " : "Сервер обновлён: ") + last!.Name);
        if (Settings.Current() == last && !added) Vpn.Reconnect();
        PushUi();
    }

    void AddSub(string url)
    {
        _window.Toast("Загружаю подписку…");
        _ = Task.Run(async () =>
        {
            var r = await Subscriptions.Add(Settings, url);
            Dispatcher.UIThread.Post(() => { _window.Toast(r); _window.Push(StateForUi()); });
        });
    }

    // ==================== Состояние для UI ====================

    static (string flag, string name) SplitFlag(string name)
    {
        var n = (name ?? "").Trim();
        if (n.Length >= 4 && char.IsSurrogate(n[0]))
        {
            int c1 = char.ConvertToUtf32(n, 0), c2 = char.ConvertToUtf32(n, 2);
            if (c1 is >= 0x1F1E6 and <= 0x1F1FF && c2 is >= 0x1F1E6 and <= 0x1F1FF) return (n[..4], n[4..].Trim());
        }
        return ("🌐", n);
    }

    static string Short(string name, string desc)
    {
        var bar = name.LastIndexOf('|');
        return bar > 0 && desc.StartsWith(name[(bar + 1)..].Trim(), StringComparison.OrdinalIgnoreCase) ? name[..bar].Trim() : name;
    }

    static string Plural(int n, string one, string few, string many)
    {
        int m10 = n % 10, m100 = n % 100;
        return $"{n} " + (m10 == 1 && m100 != 11 ? one : m10 is >= 2 and <= 4 && (m100 < 12 || m100 > 14) ? few : many);
    }

    static string Ago(long ms)
    {
        if (ms <= 0) return "—";
        var m = (DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(ms)).TotalMinutes;
        return m < 1 ? "только что" : m < 60 ? $"{(int)m} мин назад" : m < 48 * 60 ? $"{(int)(m / 60)} ч назад" : $"{(int)(m / 1440)} дн назад";
    }

    (string? text, string? more) PingSummary(List<Server> list)
    {
        int known = 0, ok = 0; long best = long.MaxValue; string bestName = "";
        foreach (var s in list)
        {
            if (!Settings.TryGetPing(s.Link, out var v)) continue;
            known++;
            if (v > 0) { ok++; if (v < best) { best = v; bestName = s.Name; } }
        }
        if (known == 0) return (null, null);
        var last = list.Select(s => Settings.TryGetPingAt(s.Link, out var a) ? a : 0).DefaultIfEmpty(0).Max();
        var when = last > 0 ? "Проверено " + Ago(last) + "." : "";
        if (ok == 0) return ($"Не ответил ни один из {list.Count}", when + " Нет ответа — не обязательно блокировка.");
        var bar = bestName.LastIndexOf('|');
        if (bar > 0) bestName = bestName[..bar].Trim();
        return ($"Ответили {ok} из {list.Count} · минимальная задержка {best} мс",
            $"Быстрее всех ответил: {bestName} ({best} мс). {when} Малая задержка не гарантирует, что сервер работает — проверьте связь после подключения.");
    }

    UiGroup Group(string id, string title, string subline, bool isSub, List<Server> list, long updated)
    {
        var cur = Vpn.OnBackup ? Settings.Servers.FirstOrDefault(x=>x.Link==Vpn.ConnectedLink) : Settings.Current();
        var col = Settings.Collapsed(id);
        var selHere = cur is not null && list.Contains(cur);
        var (pingInfo, pingMore) = PingSummary(list);
        var servers = list.Select(s =>
        {
            var desc = Desc(s.Link);
            var (flag, name) = SplitFlag(s.Name);
            return new UiServer(
                Link: s.Link,
                Flag: flag,
                Name: Short(name.Length > 0 ? name : "Сервер", desc),
                FullName: s.Name,
                Desc: desc,
                Ms: Settings.TryGetPing(s.Link, out var v) ? v : null,
                Age: Settings.TryGetPingAt(s.Link, out var at) ? (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at) / 60000 : null,
                Sel: !Settings.IsAuto && s == cur,
                Connected: Vpn.State == VpnState.On && !Vpn.IsAutoConnected && s.Link == Vpn.ConnectedLink);
        }).ToList();

        return new UiGroup(
            Id: id,
            Title: title,
            Subline: subline,
            IsSub: isSub,
            Collapsed: col,
            Updated: Ago(updated),
            Selected: selHere ? cur!.Name : null,
            PingInfo: pingInfo,
            PingMore: pingMore,
            Pinging: _pinging == id || _pinging == "all",
            All: servers);
    }

    public UiTick TickForUi()
    {
        var since = Vpn.Since;
        var up = since is null ? "" : (DateTime.Now - since.Value) is var t && t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        var (rx, tx) = Vpn.Traffic();
        var has = Vpn.State == VpnState.On && Vpn.TestSocksPort == 0;
        return new UiTick(up, has ? Fmt.Bytes(rx) : "", has ? Fmt.Bytes(tx) : "");
    }

    static readonly Dictionary<string, string> _desc = new();
    static string Desc(string link)
    {
        lock (_desc)
        {
            if (_desc.TryGetValue(link, out var d)) return d;
            try { d = Link.Parse(link).Describe(); } catch { d = "ссылка испорчена"; }
            if (_desc.Count > 2000) _desc.Clear();
            return _desc[link] = d;
        }
    }

    public UiState StateForUi()
    {
        var groups = new List<UiGroup>();
        foreach (var g in Settings.Order())
        {
            if (g == "own") groups.Add(Group("own", "DanyaVPN", Plural(Settings.Servers.Count, "сервер", "сервера", "серверов"), false, Settings.Servers, 0));
            else if (Settings.Subs.FirstOrDefault(x => x.Id == g) is { } sb)
            {
                string title = sb.Name, extra = "";
                var bar = title.IndexOf('|');
                if (bar > 0) { extra = title[(bar + 1)..].Trim(); title = title[..bar].Trim(); }
                var info = string.Join(" · ", sb.Info.Split(" · ", StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.EndsWith("Б") && char.IsDigit(p[0]) ? "осталось " + p : p));
                var line = Plural(sb.Servers.Count, "сервер", "сервера", "серверов") + (info.Length > 0 ? " · " + info : extra.Length > 0 ? " · " + extra : "");
                groups.Add(Group(sb.Id, title, line, true, sb.Servers, sb.Updated));
            }
        }
        var cur = Vpn.OnBackup ? Settings.Servers.FirstOrDefault(x=>x.Link==Vpn.ConnectedLink) : Settings.Current();
        UiCurrentServer? current = null;
        if (cur is not null)
        {
            var (fl, nm) = SplitFlag(cur.Name);
            var d = Desc(cur.Link);
            current = new UiCurrentServer(fl, Short(nm.Length > 0 ? nm : "Сервер", d), d);
        }
        var tick = TickForUi();
        var topCandidates = Settings.TopAutoCandidates(3).Select(s =>
        {
            var (fl, nm) = SplitFlag(s.Name);
            var d = Desc(s.Link);
            return new UiAutoCandidate(s.Link, fl, Short(nm.Length > 0 ? nm : "Сервер", d), Settings.TryGetPing(s.Link, out var v) ? v : null);
        }).ToList();

        var rawServer = Vpn.State == VpnState.On ? Vpn.ServerName : cur?.Name ?? "";
        var (srvFlag, srvLabel) = SplitFlag(rawServer);
        if (string.IsNullOrWhiteSpace(srvLabel)) srvLabel = rawServer;

        return new UiState(
            IsPersonal: BuildConfig.IsPersonal,
            Dark: IsDark(),
            State: Vpn.State.ToString(),
            Message: Vpn.Message,
            Server: rawServer,
            ServerFlag: srvFlag,
            ServerLabel: srvLabel,
            Current: current,
            PingingAll: _pinging == "all",
            Auto: new UiAutoState(Settings.AllServers().Count() >= 2, Settings.IsAuto, Vpn.State == VpnState.On && Vpn.IsAutoConnected, topCandidates),
            Uptime: tick.Uptime,
            Rx: tick.Rx,
            Tx: tick.Tx,
            Test: Vpn.TestSocksPort > 0,
            TestPort: Vpn.TestSocksPort,
            Health: new UiHealth(Vpn.HealthTitle, Vpn.Health.ToString(), Vpn.HealthDetail, Vpn.CheckedAt?.ToString("HH:mm") ?? ""),
            Check: new UiCheck(Vpn.CheckMs, _down, _up, _speeding, _line, _lineKind, _speedLine, _speedAt, Vpn.CheckedAt?.ToString("HH:mm") ?? "", _phase, _pingDone, _pingTotal),
            Groups: groups,
            Updates: new UiUpdates(Settings.AutoUpdates, _updating, HasUpdate, _updateText, _pending?.Release.Version ?? _pendingPublic?.Version ?? ""),
            Geo: new UiGeo(GeoAssets.ActiveSource(VpnService.CoreDir), Ago(Settings.GeoUpdatedAt)),
            Mode: Settings.Mode,
            Modes: AppSettings.Modes.Select(x => new UiModeOption(x.Key, x.Title)).ToList(),
            BlockIpv6: Settings.BlockIpv6,
            KillSwitch: Settings.KillSwitch,
            Autostart: Autostart.IsOn(),
            Theme: Settings.Theme,
            Version: Program.AppVersion,
            Xray: XrayVersion());
    }

    static string? _xrayVer;
    static string XrayVersion()
    {
        if (_xrayVer is not null) return _xrayVer;
        try
        {
            var p = Process.Start(new ProcessStartInfo(Path.Combine(VpnService.CoreDir, "xray.exe"), "version") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var first = p.StandardOutput.ReadLine() ?? "";
            p.WaitForExit(2000);
            _xrayVer = first.Split(' ').ElementAtOrDefault(1) ?? "?";
        }
        catch { _xrayVer = "?"; }
        return _xrayVer;
    }

    // ==================== Трей ====================

    public void ShowWindow() => _window.BringToFrontReliably();

    void BuildTrayMenu(WinForms.ContextMenuStrip m)
    {
        bool dark = IsDark();
        int py = TrayMenuRenderer.S(6f, TrayMenuRenderer.ScaleFor(m));
        m.BackColor = TrayMenuRenderer.BackColorFor(dark);
        m.Padding = new WinForms.Padding(0, py, 0, py);
        if (m.IsHandleCreated) Gfx.DarkTitleBar(m.Handle, dark);

        m.Items.Clear();

        var srvName = SplitFlag(Vpn.ServerName).name;
        var (statusText, statusTag) = Vpn.State switch
        {
            VpnState.On => ((Vpn.Health == TunnelHealth.Ok ? "Подключён" : Vpn.HealthTitle)
                + (string.IsNullOrWhiteSpace(srvName) ? "" : " · " + srvName), "status:on"),
            VpnState.Connecting => ("Подключаюсь…", "status:wait"),
            VpnState.Error => ("Ошибка", "status:err"),
            _ => ("Отключено", "status:off"),
        };
        m.Items.Add(new TrayMenuItem(statusText) { Enabled = false, Tag = statusTag });
        m.Items.Add(new TrayMenuSeparator());

        var toggleItem = new TrayMenuItem(
            Vpn.State is VpnState.On or VpnState.Connecting ? "Выключить VPN" : "Включить VPN",
            null,
            (_, _) => Dispatcher.UIThread.Post(() => { Toggle(); PushUi(); }));
        m.Items.Add(toggleItem);

        var routes = new TrayMenuItem("Маршрут");
        if (routes.DropDown is WinForms.ToolStripDropDownMenu sub)
        {
            int spy = TrayMenuRenderer.S(6f, TrayMenuRenderer.ScaleFor(sub));
            sub.Renderer = _trayRenderer;
            sub.ShowImageMargin = false;
            sub.ShowCheckMargin = false;
            sub.Padding = new WinForms.Padding(0, spy, 0, spy);
            sub.Font = _trayFont;
            sub.BackColor = TrayMenuRenderer.BackColorFor(dark);
            sub.HandleCreated += (_, _) => Gfx.DarkTitleBar(sub.Handle, IsDark());
            sub.Opened += (_, _) => Gfx.DarkTitleBar(sub.Handle, IsDark());
        }
        foreach (var (key, title, _) in AppSettings.Modes)
            routes.DropDownItems.Add(new TrayMenuItem(
                title,
                null,
                (_, _) => Dispatcher.UIThread.Post(() => { Settings.Mode = key; Settings.Save(); Vpn.Reconnect(); }))
            {
                Checked = Settings.Mode == key,
                Tag = "route",
            });
        m.Items.Add(routes);

        m.Items.Add(new TrayMenuItem("Мини-панель", null, (_, _) => Dispatcher.UIThread.Post(_window.ShowMini)));
        m.Items.Add(new TrayMenuItem("Открыть окно", null, (_, _) => Dispatcher.UIThread.Post(ShowWindow)));

        if (HasUpdate)
            m.Items.Add(new TrayMenuItem(
                $"Обновить сейчас ({_pending?.Description ?? ("DanyaVPN " + _pendingPublic!.Version)})",
                null,
                (_, _) => Dispatcher.UIThread.Post(() => { Balloon("Загружаю обновление…"); _ = Update(true); }))
            { Tag = "accent" });
        else
            m.Items.Add(new TrayMenuItem(
                "Проверить обновления",
                null,
                (_, _) => Dispatcher.UIThread.Post(() => _ = Update(false, notifyResult: true))));

        m.Items.Add(new TrayMenuSeparator());
        m.Items.Add(new TrayMenuItem("Выход", null, (_, _) => Dispatcher.UIThread.Post(Quit)) { Tag = "danger" });
    }

    static void Open(string path)
    {
        if (File.Exists(path) || Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _testTimer?.Stop();
        _remoteAgent?.Dispose();
        Vpn.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        _window.ShutdownCleanly();
        _desktop.Shutdown();
    }

    public void Dispose()
    {
        _testTimer?.Stop();
        _remoteAgent?.Dispose();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnSystemThemeChanged;
        Vpn.Dispose();
        _tray.Dispose();
        _trayFont.Dispose();
    }
}
