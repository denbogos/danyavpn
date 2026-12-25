using System.Diagnostics;
using System.Text.Json.Nodes;

namespace DanyaVPN;

/// <summary>Значок в трее + окно + VPN. Все команды интерфейса проходят здесь.</summary>
public sealed class TrayApp : ApplicationContext
{
    public AppSettings Settings { get; }
    public VpnService Vpn { get; }
    readonly NotifyIcon _tray;
    readonly MainForm _form;
    VpnState _lastState = VpnState.Off;

    // Результаты замеров (живут, пока работает программа)
    double _down = -1, _up = -1;
    bool _speeding;
    string _line = "", _lineKind = "";
    /// <summary>«Измерено в 11:53 · Fornex» — живёт вместе с результатами скорости, проверка связи его не стирает.</summary>
    string _speedLine = "";
    string? _pinging;

    public TrayApp(AppSettings s, bool autostart, int testSocksPort = 0, bool autoConnect = false, bool forceConnect = false)
    {
        Settings = s;
        Vpn = new VpnService(s) { TestSocksPort = testSocksPort };
        _form = new MainForm(this);
        _tray = new NotifyIcon { Visible = true, Icon = Gfx.LogoIcon(32, VpnState.Off, tray: true), Text = "DanyaVPN — отключён" };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        _tray.BalloonTipClicked += (_, _) => { if (_balloonIsUpdate) ShowWindow(); };
        _tray.ContextMenuStrip = new ContextMenuStrip();
        _tray.ContextMenuStrip.Opening += (_, _) => BuildTrayMenu(_tray.ContextMenuStrip);
        Vpn.Changed += OnVpnChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Settings.Theme == "auto") _form.ApplyTheme();
        };
        if (!autostart) ShowWindow();
        if (forceConnect || ((autostart || autoConnect) && s.WasConnected))
        {
            if (!s.WasConnected) { s.WasConnected = true; s.Save(); }
            Vpn.Connect();
        }
        if (testSocksPort > 0) StartTestControl();
    }

    /// <summary>
    /// Только тестовый режим (--test): команды из файла testcmd.txt — «js …», «shot путь.png», «cmd {json}».
    /// Нужно, чтобы проверять окно с ПК, не трогая экран пользователя.
    /// </summary>
    void StartTestControl()
    {
        var file = Path.Combine(AppSettings.Dir, "testcmd.txt");
        var t = new System.Windows.Forms.Timer { Interval = 400 };
        t.Tick += async (_, _) =>
        {
            if (!File.Exists(file)) return;
            string[] lines;
            try { lines = File.ReadAllLines(file); File.Delete(file); } catch { return; }
            foreach (var l in lines)
            {
                if (l.StartsWith("js ")) await _form.Js(l[3..]);
                else if (l.StartsWith("shot ")) await _form.Shot(l[5..]);
                else if (l.StartsWith("cmd ")) { var m = JsonNode.Parse(l[4..])!.AsObject(); Command(m["cmd"]!.GetValue<string>(), m, _form); }
                else if (l.StartsWith("wait ")) await Task.Delay(int.Parse(l[5..]));
                else if (l.StartsWith("size ")) { var p = l[5..].Split(' '); _form.ClientSize = new(int.Parse(p[0]), int.Parse(p[1])); }
            }
        };
        t.Start();
    }

    public bool IsDark() => Settings.Theme == "dark" || (Settings.Theme == "auto" && SystemIsDark());

    static bool SystemIsDark()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return true; }
    }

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
        _form.Push();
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
                if (notifyResult) { if (_form.Visible) _form.Toast(_updateText); else Balloon(_updateText); }
                return;
            }
            var plan = await WindowsUpdate.Check();
            if (_quitting) return;
            if (plan.Changes.Count == 0)
            {
                _pending = null;
                _updateText = "Установлены последние версии";
                if (notifyResult) { if (_form.Visible) _form.Toast(_updateText); else Balloon(_updateText); }
            }
            else if (!install || _pending == null || !_pending.Manifest.SequenceEqual(plan.Manifest))
            {
                _pending = plan;
                _updateText = plan.Description;
                if (notifyResult && _form.Visible) _form.Toast("Доступно обновление · " + _updateText);
                if (automatic || (notifyResult && !_form.Visible))
                    Balloon("Доступно обновление · " + _updateText + ". Нажмите, чтобы открыть.", isUpdate: true);
            }
            else
            {
                var progress = new Progress<string>(text => {
                    if (!_quitting && _updating) { _updateText = text; _form.Push(); }
                });
                var worker = await Task.Run(() => WindowsUpdate.Stage(plan,progress));
                if (_quitting) return;
                Settings.WasConnected = Vpn.State == VpnState.On;
                Settings.Save();
                if (_form.Visible)
                {
                    try { File.WriteAllText(Path.Combine(AppSettings.Dir, ".ota-reopen"), "1"); } catch { }
                }
                WindowsUpdate.Launch(worker);
                Quit();
            }
        }
        catch (Exception ex)
        {
            _updateText = ex switch {
                System.Security.Cryptography.CryptographicException => "Подпись или сумма файла не совпала. Установка отменена.",
                HttpRequestException or TaskCanceledException => "Канал недоступен. Проверьте подключение к серверу DanyaVPN.",
                _ => "Обновление не выполнено · " + ex.GetType().Name
            };
            if (notifyResult) { if (_form.Visible) _form.Toast(_updateText); else Balloon(_updateText); }
            if (automatic) _nextCheck = DateTime.UtcNow.AddMinutes(30);
        }
        finally
        {
            _updating = false;
            if (!_quitting) _form.Push();
        }
    }

    async Task UpdatePublicAsync(bool install, bool automatic, bool notifyResult)
    {
        if (_updating || _quitting) return;
        _updating = true;
        _updateText = "Проверяю обновления…";
        _form.Push();
        try
        {
            var rel = await WindowsUpdate.CheckPublicAsync();
            if (_quitting) return;
            if (rel == null)
            {
                _pendingPublic = null;
                _updateText = "Установлена последняя версия";
                if (notifyResult) { if (_form.Visible) _form.Toast(_updateText); else Balloon(_updateText); }
            }
            else if (!install || _pendingPublic?.Version != rel.Version)
            {
                _pendingPublic = rel;
                _updateText = $"Доступна версия {rel.Version}";
                if (notifyResult && _form.Visible) _form.Toast("Доступно обновление · " + _updateText);
                if (automatic || (notifyResult && !_form.Visible))
                    Balloon("Доступно обновление · " + _updateText + ". Нажмите, чтобы открыть.", isUpdate: true);
            }
            else
            {
                var progress = new Progress<string>(text => {
                    if (!_quitting && _updating) { _updateText = text; _form.Push(); }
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
            _updateText = ex switch {
                System.Security.Cryptography.CryptographicException => "Контрольная сумма файла не совпала. Загрузка отменена.",
                HttpRequestException or TaskCanceledException => "GitHub Releases недоступен. Попробуйте позже.",
                _ => "Обновление не выполнено · " + ex.GetType().Name
            };
            if (notifyResult) { if (_form.Visible) _form.Toast(_updateText); else Balloon(_updateText); }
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
                            _form.BeginInvoke(() => { if (Vpn.State == VpnState.On) Vpn.Reconnect(); _form.Push(); });
                    }
                    catch { }
                });
            }
            _updating = false;
            if (!_quitting) _form.Push();
        }
    }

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
            _ = Update(false,true);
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
        if (Vpn.State == VpnState.Error && _lastState != VpnState.Error && !_form.Visible)
            _tray.ShowBalloonTip(5000, "DanyaVPN", Vpn.Message, ToolTipIcon.Warning);
        if (Vpn.State != VpnState.On) { _down = _up = -1; _speedLine = ""; if (!_speeding) _line = ""; }
        _lastState = Vpn.State;
        _form.Push();
    }

    public void Balloon(string text, bool isUpdate = false)
    {
        _balloonIsUpdate = isUpdate;
        _tray.ShowBalloonTip(4000, "DanyaVPN", text, ToolTipIcon.Info);
    }

    public void NotifyUpdated(string version)
    {
        var text = "Обновление установлено · " + version;
        if (_form.Visible) _form.Toast(text);
        else Balloon(text);
    }

    public void OnWindowShown()
    {
        _ = Task.Run(async () =>
        {
            await Subscriptions.RefreshStale(Settings);
            if (_form.IsHandleCreated && !_form.IsDisposed) _form.BeginInvoke(_form.Push);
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

    public void Command(string cmd, JsonObject m, MainForm f)
    {
        string S(string k) => m[k]?.GetValue<string>() ?? "";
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
            case "groupMove": Settings.Move(S("id"), m["dir"]!.GetValue<int>()); Settings.Save(); break;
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
            case "addClipboard": AddText(Clipboard.ContainsText() ? Clipboard.GetText() : "", f); break;
            case "importFile": ImportFile(f); break;
            case "addSub": AddSub(S("url"), f); break;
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
                int i = Settings.Servers.IndexOf(s), j = i + m["dir"]!.GetValue<int>();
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
                Clipboard.SetText(S("link"));
                f.Toast("Ссылка скопирована. Не пересылайте её чужим — это как пароль.");
                break;
            case "subRefresh":
            {
                var sub = Settings.Subs.FirstOrDefault(x => x.Id == S("id"));
                if (sub is null) break;
                f.Toast("Обновляю подписку…");
                _ = Task.Run(async () => { var r = await Subscriptions.RefreshOne(Settings, sub); f.BeginInvoke(() => { f.Toast(r); f.Push(); }); });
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
            case "blockIpv6": Settings.BlockIpv6 = !Settings.BlockIpv6; Settings.Save(); f.Toast(Settings.BlockIpv6 ? "Блокировка IPv6 включена" : "Блокировка IPv6 выключена"); Vpn.Reconnect(); break;
            case "killSwitch": Settings.KillSwitch = !Settings.KillSwitch; Settings.Save(); f.Toast(Settings.KillSwitch ? "Kill Switch включён" : "Kill Switch выключен"); Vpn.Reconnect(); break;
            case "updateGeo":
            {
                if (BuildConfig.IsPersonal) { f.Toast("Базы обновляются через «Проверить обновления»"); break; }
                f.Toast("Проверяю базы маршрутизации…");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (updated, msg) = await GeoUpdater.UpdateAsync(Settings, VpnService.CoreDir);
                        f.BeginInvoke(() =>
                        {
                            f.Toast(msg);
                            if (updated && Vpn.State == VpnState.On) Vpn.Reconnect();
                            f.Push();
                        });
                    }
                    catch (Exception ex)
                    {
                        f.BeginInvoke(() => { f.Toast("Ошибка обновления баз: " + ex.Message); f.Push(); });
                    }
                });
                break;
            }
            case "autostart": try { Autostart.Set(!Autostart.IsOn()); } catch (Exception ex) { f.Toast(ex.Message); } break;
            case "theme": Settings.Theme = Settings.Theme == "auto" ? "dark" : Settings.Theme == "dark" ? "light" : "auto"; Settings.Save(); f.ApplyTheme(); break;
            case "setTheme": Settings.Theme = S("v"); Settings.Save(); f.ApplyTheme(); break;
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
                f.SendJson(new { log = text });
                return;
            }
            case "log": Open(VpnService.LogPath); break;
            case "folder": Open(AppSettings.Dir); break;
            case "quit": Quit(); return;
        }
        f.Push();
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
            if (!Settings.IsAuto && Settings.Current()?.Link == link) return;
            Settings.Selected = link;
        }
        Settings.Save();
        _down = _up = -1; _speedLine = ""; _line = "";
        Vpn.Reconnect();
    }

    void ImportFile(MainForm f)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Импорт конфигурации VPN",
            Filter = "Конфиги VPN (*.yaml;*.yml;*.json;*.txt)|*.yaml;*.yml;*.json;*.txt|Все файлы (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(f) != DialogResult.OK) return;
        try
        {
            var fi = new FileInfo(dlg.FileName);
            if (fi.Length > 1024 * 1024) { f.Toast("Файл слишком большой (максимум 1 МБ)"); return; }
            var text = File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8);
            AddText(text, f);
        }
        catch (Exception ex) { f.Toast("Не удалось прочитать файл: " + ex.Message); }
    }

    void Ping(List<string> links, string group)
    {
        if (_pinging is not null) { _form.Toast("Уже проверяю…"); return; }
        if (links.Count == 0) { _form.Toast("Сначала добавьте сервер"); return; }
        _pinging = group;
        _ = Task.Run(async () =>
        {
            var r = await Probe.PingAll(links);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var kv in r) { Settings.Pings[kv.Key] = kv.Value; Settings.PingAt[kv.Key] = now; }
            Settings.Save();
            // Итог показывается в строке каждой группы — рядом с кнопкой проверки
            _form.BeginInvoke(() =>
            {
                _pinging = null;
                if (Settings.IsAuto && Vpn.State == VpnState.On)
                {
                    var nextTop = Settings.TopAutoCandidates(3).Select(x => x.Link).ToList();
                    if (!nextTop.SequenceEqual(Vpn.ActiveAutoLinks, StringComparer.Ordinal))
                        Vpn.Reconnect();
                }
                _form.Push();
            });
        });
        _form.Push();
    }

    void Check()
    {
        SetLine("", "");
        Vpn.StartHealthCheck();
    }

    void Speed()
    {
        if (_speeding) return;
        _speeding = true; _down = _up = -1; _speedLine = "";
        SetLine("Меряю скорость… (до 20 секунд)", "");
        _ = Task.Run(async () =>
        {
            var (d, u) = await Probe.Speed();
            _form.BeginInvoke(() =>
            {
                _speeding = false; _down = d; _up = u;
                // Ошибка теста скорости — не отключение VPN
                if (d < 0 && u < 0) SetLine("Скорость измерить не удалось. Подключение при этом не разорвано", "err");
                else { _speedLine = $"Измерено в {DateTime.Now:HH:mm} · {Vpn.ServerName}"; SetLine("", ""); }
            });
        });
        _form.Push();
    }

    void SetLine(string text, string kind) { _line = text; _lineKind = kind; _form.Push(); }

    void AddText(string text, MainForm f)
    {
        text = text.Trim();
        if (Subscriptions.LooksLikeSub(text)) { AddSub(text, f); return; }
        var links = Link.ParseAll(text);
        if (links.Count == 0) links = ClashParser.Parse(text);
        if (links.Count == 0) try { links = Link.ParseAll(Link.B64(text)); } catch { }
        if (links.Count == 0) { f.Toast("В буфере нет ссылки на сервер или подписку"); return; }
        var first = Settings.Current() is null;
        Server? last = null; bool added = false;
        foreach (var l in links) { var (s, a) = Settings.AddServer(l); last = s; added |= a; }
        if (first && last is not null) Settings.Selected = Settings.Servers[0].Link;
        Settings.Save();
        f.Toast(links.Count > 1 ? $"Добавлено серверов: {links.Count}" : (added ? "Сервер добавлен: " : "Сервер обновлён: ") + last!.Name);
        if (Settings.Current() == last && !added) Vpn.Reconnect();
        f.Push();
    }

    void AddSub(string url, MainForm f)
    {
        f.Toast("Загружаю подписку…");
        _ = Task.Run(async () =>
        {
            var r = await Subscriptions.Add(Settings, url);
            f.BeginInvoke(() => { f.Toast(r); f.Push(); });
        });
    }

    // ==================== Состояние для страницы ====================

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
        // «Стокгольм #1 | Vless» — протокол и так написан строкой ниже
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

    /// <summary>Итог проверки задержки группы: короткая строка + подробности (самый быстрый, когда меряли).</summary>
    (string? text, string? more) PingSummary(List<Server> list)
    {
        int known = 0, ok = 0; long best = long.MaxValue; string bestName = "";
        foreach (var s in list)
        {
            if (!Settings.Pings.TryGetValue(s.Link, out var v)) continue;
            known++;
            if (v > 0) { ok++; if (v < best) { best = v; bestName = s.Name; } }
        }
        if (known == 0) return (null, null);
        var last = list.Select(s => Settings.PingAt.TryGetValue(s.Link, out var a) ? a : 0).DefaultIfEmpty(0).Max();
        var when = last > 0 ? "Проверено " + Ago(last) + "." : "";
        if (ok == 0) return ($"Не ответил ни один из {list.Count}", when + " Нет ответа — не обязательно блокировка.");
        var bar = bestName.LastIndexOf('|');
        if (bar > 0) bestName = bestName[..bar].Trim();
        return ($"Ответили {ok} из {list.Count} · минимальная задержка {best} мс",
            $"Быстрее всех ответил: {bestName} ({best} мс). {when} Малая задержка не гарантирует, что сервер работает — проверьте связь после подключения.");
    }

    object Group(string id, string title, string subline, bool isSub, List<Server> list, long updated)
    {
        var cur = Settings.Current();
        var col = Settings.Collapsed(id);
        var selHere = cur is not null && list.Contains(cur);
        var (pingInfo, pingMore) = PingSummary(list);
        return new
        {
            id, title, subline, isSub, collapsed = col, updated = Ago(updated),
            selected = selHere ? cur!.Name : null,
            pingInfo, pingMore,
            pinging = _pinging == id || _pinging == "all",
            all = list.Select(s =>
            {
                var desc = Desc(s.Link);
                var (flag, name) = SplitFlag(s.Name);
                return (object)new
                {
                    link = s.Link, flag, name = Short(name.Length > 0 ? name : "Сервер", desc), fullName = s.Name, desc,
                    ms = Settings.Pings.TryGetValue(s.Link, out var v) ? v : (long?)null,
                    // сколько минут назад меряли (старые замеры показываем приглушённо)
                    age = Settings.PingAt.TryGetValue(s.Link, out var at) ? (long?)((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at) / 60000) : null,
                    sel = !Settings.IsAuto && s == cur,
                    connected = Vpn.State == VpnState.On && !Vpn.IsAutoConnected && s.Link == Vpn.ConnectedLink,
                };
            }).ToList(),
        };
    }

    /// <summary>Лёгкое обновление раз в секунду: время в сети и трафик.</summary>
    public object TickForUi()
    {
        var since = Vpn.Since;
        var up = since is null ? "" : (DateTime.Now - since.Value) is var t && t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        var (rx, tx) = Vpn.Traffic();
        var has = Vpn.State == VpnState.On && Vpn.TestSocksPort == 0;
        return new { uptime = up, rx = has ? Fmt.Bytes(rx) : "", tx = has ? Fmt.Bytes(tx) : "" };
    }

    /// <summary>Подписи «VLESS · XHTTP · Reality» — считаем один раз на ссылку.</summary>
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

    public object StateForUi()
    {
        var groups = new List<object>();
        foreach (var g in Settings.Order())
        {
            if (g == "own") groups.Add(Group("own", "DanyaVPN", Plural(Settings.Servers.Count, "сервер", "сервера", "серверов"), false, Settings.Servers, 0));
            else if (Settings.Subs.FirstOrDefault(x => x.Id == g) is { } sb)
            {
                string title = sb.Name, extra = "";
                var bar = title.IndexOf('|');
                if (bar > 0) { extra = title[(bar + 1)..].Trim(); title = title[..bar].Trim(); }
                // Старые сохранённые данные: «до … · 2,9 ТБ» — дописываем, что это остаток
                var info = string.Join(" · ", sb.Info.Split(" · ", StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.EndsWith("Б") && char.IsDigit(p[0]) ? "осталось " + p : p));
                var line = Plural(sb.Servers.Count, "сервер", "сервера", "серверов") + (info.Length > 0 ? " · " + info : extra.Length > 0 ? " · " + extra : "");
                groups.Add(Group(sb.Id, title, line, true, sb.Servers, sb.Updated));
            }
        }
        var cur = Settings.Current();
        object? current = null;
        if (cur is not null) { var (fl, nm) = SplitFlag(cur.Name); var d = Desc(cur.Link); current = new { flag = fl, name = Short(nm.Length > 0 ? nm : "Сервер", d), desc = d }; }
        var tick = TickForUi();
        var topCandidates = Settings.TopAutoCandidates(3).Select(s =>
        {
            var (fl, nm) = SplitFlag(s.Name);
            var d = Desc(s.Link);
            return (object)new
            {
                link = s.Link,
                flag = fl,
                name = Short(nm.Length > 0 ? nm : "Сервер", d),
                ms = Settings.Pings.TryGetValue(s.Link, out var v) ? v : (long?)null,
            };
        }).ToList();
        return new
        {
            isPersonal = BuildConfig.IsPersonal,
            dark = IsDark(), state = Vpn.State.ToString(), message = Vpn.Message,
            server = Vpn.State == VpnState.On ? Vpn.ServerName : cur?.Name ?? "",
            current, pingingAll = _pinging == "all",
            auto = new
            {
                available = Settings.AllServers().Count() >= 2,
                selected = Settings.IsAuto,
                connected = Vpn.State == VpnState.On && Vpn.IsAutoConnected,
                top = topCandidates,
            },
            uptime = ((dynamic)tick).uptime, rx = ((dynamic)tick).rx, tx = ((dynamic)tick).tx, test = Vpn.TestSocksPort > 0, testPort = Vpn.TestSocksPort,
            health = new { title = Vpn.HealthTitle, state = Vpn.Health.ToString(), detail = Vpn.HealthDetail,
                at = Vpn.CheckedAt?.ToString("HH:mm") ?? "" },
            check = new { ms = Vpn.CheckMs, down = _down, up = _up, speeding = _speeding, line = _line,
                kind = _lineKind, speedLine = _speedLine, at = Vpn.CheckedAt?.ToString("HH:mm") ?? "" },
            groups,
            updates = new { auto = Settings.AutoUpdates, busy = _updating, available = HasUpdate, text = _updateText, version = _pending?.Release.Version ?? _pendingPublic?.Version ?? "" },
            geo = new
            {
                activeSource = GeoAssets.ActiveSource(VpnService.CoreDir),
                updated = Ago(Settings.GeoUpdatedAt),
            },
            mode = Settings.Mode,
            modes = AppSettings.Modes.Select(x => new { key = x.Key, title = x.Title }),
            blockIpv6 = Settings.BlockIpv6, killSwitch = Settings.KillSwitch, autostart = Autostart.IsOn(), theme = Settings.Theme,
            version = Application.ProductVersion.Split('+')[0], xray = XrayVersion(),
        };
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

    public void ShowWindow() => _form.BringToFrontReliably();

    void BuildTrayMenu(ContextMenuStrip m)
    {
        m.Items.Clear();
        m.Items.Add(new ToolStripMenuItem(Vpn.State switch
        {
            VpnState.On => Vpn.HealthTitle + " · " + Vpn.ServerName,
            VpnState.Connecting => "● Подключаюсь…",
            VpnState.Error => "● Ошибка",
            _ => "○ Отключено",
        }) { Enabled = false });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(Vpn.State is VpnState.On or VpnState.Connecting ? "Выключить VPN" : "Включить VPN", null, (_, _) => { Toggle(); _form.Push(); });
        var routes = new ToolStripMenuItem("Маршрут");
        foreach (var (key, title, _) in AppSettings.Modes)
            routes.DropDownItems.Add(new ToolStripMenuItem(title, null, (_, _) => { Settings.Mode = key; Settings.Save(); Vpn.Reconnect(); }) { Checked = Settings.Mode == key });
        m.Items.Add(routes);
        m.Items.Add("Открыть окно", null, (_, _) => ShowWindow());
        if (HasUpdate)
            m.Items.Add($"Обновить сейчас ({_pending?.Description ?? ("DanyaVPN " + _pendingPublic!.Version)})", null, (_, _) => { Balloon("Загружаю обновление…"); _ = Update(true); });
        else
            m.Items.Add("Проверить обновления", null, (_, _) => _ = Update(false, notifyResult: true));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Выход", null, (_, _) => Quit());
    }

    static void Open(string path)
    {
        if (File.Exists(path) || Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    void Quit()
    {
        _quitting = true;
        Vpn.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Vpn.Dispose(); _tray.Dispose(); _form.Dispose(); }
        base.Dispose(disposing);
    }
}
