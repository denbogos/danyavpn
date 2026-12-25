using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DanyaVPN;

/// <summary>
/// Окно. Интерфейс — HTML (wwwroot/index.html) в WebView2, как на телефоне: AMOLED/светлая тема, стекло, Manrope, флаги.
/// Батарея/память: страница существует, только пока окно открыто; закрыли — WebView2 освобождается.
/// </summary>
public sealed class MainForm : Form
{
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style &= ~0x00C00000; // WS_CAPTION only — keep sizing border, Snap, system menu
            return cp;
        }
    }

    const int WM_NCCALCSIZE = 0x0083;
    const int SM_CYFRAME = 33, SM_CXPADDEDBORDER = 92;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct NCCALCSIZE_PARAMS { public RECT rgrc0, rgrc1, rgrc2; public IntPtr lppos; }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    void DragWindow() { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            var p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
            int origTop = p.rgrc0.Top;
            base.WndProc(ref m);
            p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
            int frameY = GetSystemMetricsForDpi(SM_CYFRAME, (uint)DeviceDpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, (uint)DeviceDpi);
            p.rgrc0.Top = IsZoomed(Handle) ? origTop + frameY : origTop;
            Marshal.StructureToPtr(p, m.LParam, false);
            return;
        }
        base.WndProc(ref m);
    }

    // Горизонтальное окно под ПК: слева управление, справа серверы (узкое — как на телефоне)
    const int W = 1060, H = 660;
    readonly TrayApp _app;
    WebView2? _web;
    bool _ready;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };

    public MainForm(TrayApp app)
    {
        _app = app;
        Text = "DanyaVPN";
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimumSize = new Size(900, 560);
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;
        Icon = Gfx.LogoIcon(64);
        BackColor = Color.Black;
        Resize += (_, _) => { if (_ready) SendJson(new { maximized = WindowState == FormWindowState.Maximized }); };
        // Раз в секунду — только время в сети и трафик (полное состояние шлём при изменениях)
        _tick.Tick += (_, _) => PushTick();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var k = DeviceDpi / 96f;
        ClientSize = new Size((int)(W * k), (int)(H * k));
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        var dark = _app.IsDark();
        BackColor = dark ? Color.FromArgb(0x0A, 0x0D, 0x13) : Color.FromArgb(0xEE, 0xF1, 0xF6);
        if (IsHandleCreated) Gfx.DarkTitleBar(Handle, dark);
        Push();
    }

    /// <summary>Поставить окно по центру рабочей области текущего монитора с учётом DPI.</summary>
    public void PlaceNearTray()
    {
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        var k = DeviceDpi / 96f;
        int w = IsHandleCreated ? Width : (int)(W * k) + 2;
        int h = IsHandleCreated ? Height : (int)(H * k) + 2;
        int x = wa.Left + (wa.Width - w) / 2;
        int y = wa.Top + (wa.Height - h) / 2;
        x = Math.Max(wa.Left, Math.Min(x, wa.Right - Math.Min(w, wa.Width)));
        y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Math.Min(h, wa.Height)));
        Location = new Point(x, y);
    }

    public void BringToFrontReliably()
    {
        if (IsDisposed) return;
        if (!Visible)
        {
            PlaceNearTray();
            Show();
        }
        if (WindowState == FormWindowState.Minimized)
        {
            ShowWindow(Handle, 9); // SW_RESTORE
            WindowState = FormWindowState.Normal;
        }
        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(Bounds)))
            PlaceNearTray();
        BringToFront();
        Activate();
        SetForegroundWindow(Handle);
        if (GetForegroundWindow() != Handle)
        {
            TopMost = true;
            TopMost = false;
            Activate();
            SetForegroundWindow(Handle);
        }
    }

    protected override async void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        int id = ++_generation;
        if (!Visible)
        {
            _tick.Stop();
            ClearLoading();
            try
            {
                if (_web?.CoreWebView2 is { } core)
                    core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            }
            catch { }
            if (_simple != null && !_simpleForced && !_installingWebView) ClearFallback();
            return;
        }
        if (_web is not null && _ready && _simple == null)
        {
            try
            {
                if (_web.CoreWebView2 is { } core)
                    core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }
            catch { }
            _tick.Start();
            Push();
            _app.OnWindowShown();
            return;
        }
        await StartUiAsync(id);
    }

    int _generation;
    Action? _simple;
    Label? _notice;
    Panel? _fallbackHost;
    Panel? _loadingHost;
    bool _simpleForced;
    bool _installingWebView;

    async Task StartUiAsync(int id)
    {
        if (Environment.GetCommandLineArgs().Contains("--simple") && _simple == null)
        {
            _simpleForced = true;
            ShowFallbackInterface(null);
        }
        else if (_simple == null)
        {
            ShowLoading();
            try
            {
                await EnsureWeb().WaitAsync(TimeSpan.FromSeconds(45));
                if (id != _generation || IsDisposed || !Visible) return;
                ClearLoading();
            }
            catch (Exception ex)
            {
                if (id != _generation || IsDisposed || !Visible) return;
                ClearLoading();
                ShowFallbackInterface(ex);
            }
        }
        if (id != _generation || IsDisposed || !Visible) return;
        if (_simple == null) _tick.Start(); else _simple();
        _app.OnWindowShown();
    }

    async Task RetryWebViewAsync()
    {
        if (_installingWebView || IsDisposed) return;
        _simpleForced = false;
        int id = ++_generation;
        ClearFallback();
        await StartUiAsync(id);
    }

    Panel BuildSimpleTitleBar(string titleText)
    {
        var simpleBar = new Panel { Dock = DockStyle.Top, Height = (int)(36 * (DeviceDpi / 96f)), BackColor = Color.FromArgb(10, 13, 19) };
        var simpleLine = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Color.FromArgb(34, 42, 56) };
        var simpleTitle = new Label
        {
            Text = titleText, AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(162, 174, 189),
            Font = new Font("Segoe UI", 9.5f), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0)
        };
        simpleBar.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) DragWindow(); };
        simpleTitle.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) DragWindow(); };
        Button SimpleCtrl(string glyph, Color hover, Action onClick)
        {
            var b = new Button
            {
                Text = glyph, Dock = DockStyle.Right, Width = (int)(44 * (DeviceDpi / 96f)), FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(10, 13, 19), ForeColor = Color.FromArgb(220, 231, 243),
                Font = new Font("Segoe UI", 10f), TabStop = false
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = hover;
            b.Click += (_, _) => onClick();
            return b;
        }
        var btnClose = SimpleCtrl("✕", Color.FromArgb(0xC4, 0x2B, 0x38), Close);
        var btnMin = SimpleCtrl("—", Color.FromArgb(34, 42, 56), () => WindowState = FormWindowState.Minimized);
        simpleBar.Controls.Add(simpleTitle);
        simpleBar.Controls.Add(btnMin);
        simpleBar.Controls.Add(btnClose);
        simpleBar.Controls.Add(simpleLine);
        return simpleBar;
    }

    void ShowLoading()
    {
        ClearLoading();
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(0x0A, 0x0D, 0x13) };
        var lbl = new Label
        {
            Text = "Загрузка интерфейса…",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(0xA2, 0xAE, 0xBD),
            Font = new Font("Segoe UI", 12f),
            TextAlign = ContentAlignment.MiddleCenter
        };
        host.Controls.Add(lbl);
        host.Controls.Add(BuildSimpleTitleBar("DanyaVPN"));
        _loadingHost = host;
        Controls.Add(host);
        host.BringToFront();
    }

    void ClearLoading()
    {
        if (_loadingHost is null) return;
        var h = _loadingHost;
        _loadingHost = null;
        Controls.Remove(h);
        h.Dispose();
    }

    void ClearFallback()
    {
        _simple = null;
        _notice = null;
        Text = "DanyaVPN";
        if (_fallbackHost is null) return;
        var h = _fallbackHost;
        _fallbackHost = null;
        Controls.Remove(h);
        h.Dispose();
    }

    static bool HasEvergreenWebView2()
    {
        const string guid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        string[] paths =
        [
            $@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{guid}",
            $@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{guid}",
        ];
        foreach (var root in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            foreach (var sub in paths)
            {
                try
                {
                    using var key = root.OpenSubKey(sub);
                    var pv = key?.GetValue("pv") as string;
                    if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0") return true;
                }
                catch { }
            }
        }
        return false;
    }

    static string? FindSystemWebViewFolder()
    {
        string?[] roots =
        [
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            Environment.GetEnvironmentVariable("ProgramFiles"),
        ];
        var candidates = new List<(Version ver, string name, string path)>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var appDir = Path.Combine(root, "Microsoft", "EdgeWebView", "Application");
            if (!Directory.Exists(appDir)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(appDir))
                {
                    if (!File.Exists(Path.Combine(dir, "msedgewebview2.exe"))) continue;
                    var name = Path.GetFileName(dir);
                    var ver = Version.TryParse(name, out var v) ? v : new Version(0, 0);
                    candidates.Add((ver, name, dir));
                }
            }
            catch { }
        }
        return candidates
            .OrderByDescending(c => c.ver)
            .ThenByDescending(c => c.name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault().path;
    }

    async Task InstallWebView2Async(Button btn, Label info)
    {
        if (_installingWebView || IsDisposed) return;
        _installingWebView = true;
        btn.Enabled = false;
        btn.Text = "Установка…";
        info.Text = "Скачивание Microsoft Edge WebView2 Runtime…";
        var setupPath = Path.Combine(Path.GetTempPath(), "MicrosoftEdgeWebview2Setup.exe");
        const string url = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        try
        {
            Exception? lastErr = null;
            bool downloaded = false;
            var attempts = new[] { false, true };
            foreach (var useProxy in attempts)
            {
                try
                {
                    using var handler = new System.Net.Http.SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(12) };
                    if (useProxy)
                    {
                        handler.UseProxy = true;
                        handler.Proxy = new System.Net.WebProxy($"socks5://127.0.0.1:{XrayConfig.SpdPort}")
                        {
                            Credentials = new System.Net.NetworkCredential(XrayConfig.SpdUser, XrayConfig.SpdPass),
                        };
                    }
                    else
                    {
                        handler.UseProxy = false;
                    }
                    using var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
                    var bytes = await http.GetByteArrayAsync(url);
                    if (bytes.Length < 100_000)
                        throw new InvalidDataException($"Получен слишком маленький файл ({bytes.Length} байт).");
                    await File.WriteAllBytesAsync(setupPath, bytes);
                    downloaded = true;
                    break;
                }
                catch (Exception ex) { lastErr = ex; }
            }
            if (!downloaded) throw lastErr ?? new IOException("Не удалось скачать установщик WebView2.");
            if (IsDisposed) return;
            info.Text = "Установка WebView2 Runtime (до 3 минут)…";
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = setupPath,
                Arguments = "/silent /install",
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new IOException("Не удалось запустить установщик WebView2.");
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await proc.WaitForExitAsync(cts.Token);
            if (proc.ExitCode != 0)
                throw new InvalidOperationException($"Установщик WebView2 завершился с кодом {proc.ExitCode}.");
            try { File.Delete(setupPath); } catch { }
            _installingWebView = false;
            if (!IsDisposed) await RetryWebViewAsync();
        }
        catch (Exception ex)
        {
            _installingWebView = false;
            try { if (File.Exists(setupPath)) File.Delete(setupPath); } catch { }
            if (!IsDisposed)
            {
                info.Text = $"Не удалось установить WebView2: {ex.Message}";
                btn.Text = "Установить WebView2";
                btn.Enabled = true;
            }
        }
    }

    void ShowFallbackInterface(Exception? error)
    {
        DropWeb();
        ClearFallback();
        Text = "DanyaVPN — простой режим";

        var k = DeviceDpi / 96f;
        int S(int v) => (int)Math.Round(v * k);

        var bg = Color.FromArgb(0x0A, 0x0D, 0x13);
        var cardBg = Color.FromArgb(0x17, 0x1E, 0x29);
        var cardBorder = Color.FromArgb(0x24, 0x30, 0x42);
        var btnBg = Color.FromArgb(0x1F, 0x29, 0x37);
        var btnHover = Color.FromArgb(0x2B, 0x38, 0x4B);
        var btnBorder = Color.FromArgb(0x33, 0x41, 0x55);
        var btnDisBg = Color.FromArgb(0x13, 0x1A, 0x24);
        var btnDisFg = Color.FromArgb(0x64, 0x74, 0x8B);
        var inputBg = Color.FromArgb(0x0F, 0x14, 0x1D);
        var textMain = Color.FromArgb(0xED, 0xF2, 0xF7);
        var textMuted = Color.FromArgb(0xA2, 0xAE, 0xBD);
        var accent = Color.FromArgb(0x3D, 0xE4, 0xAF);
        var accentDark = Color.FromArgb(0x04, 0x19, 0x12);
        var warnBg = Color.FromArgb(0x22, 0x1C, 0x12);
        var warnBorder = Color.FromArgb(0x66, 0x4E, 0x22);
        var warnText = Color.FromArgb(0xF2, 0xB3, 0x3D);

        var host = new Panel { Dock = DockStyle.Fill, BackColor = bg, ForeColor = textMain };
        var body = new Panel { Dock = DockStyle.Fill, BackColor = bg, Padding = new Padding(S(20), S(16), S(20), S(16)), AutoScroll = true };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = bg,
            Margin = Padding.Empty
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Button StyleButton(Button b, bool primary = false, int height = 38)
        {
            b.Height = S(height);
            b.FlatStyle = FlatStyle.Flat;
            b.Cursor = Cursors.Hand;
            b.Font = new Font("Segoe UI", primary ? 10.5f : 9.5f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = btnBorder;
            b.BackColor = primary ? accent : btnBg;
            b.ForeColor = primary ? accentDark : textMain;
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(0x55, 0xEC, 0xBC) : btnHover;
            b.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(0x2B, 0xC8, 0x95) : Color.FromArgb(0x24, 0x30, 0x42);
            b.Paint += (_, pe) =>
            {
                if (b.Enabled) return;
                pe.Graphics.Clear(btnDisBg);
                using var pen = new Pen(cardBorder);
                pe.Graphics.DrawRectangle(pen, 0, 0, b.Width - 1, b.Height - 1);
                TextRenderer.DrawText(pe.Graphics, b.Text, b.Font, b.ClientRectangle, btnDisFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            return b;
        }

        TableLayoutPanel MakeCard(Padding margin)
        {
            var p = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 0,
                BackColor = cardBg,
                Padding = new Padding(S(18)),
                Margin = margin
            };
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            p.Paint += (_, pe) =>
            {
                using var pen = new Pen(cardBorder);
                pe.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            return p;
        }

        T AddRow<T>(TableLayoutPanel t, T c, int top = 0, int bottom = 6) where T : Control
        {
            int r = t.RowCount++;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            c.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            c.Margin = new Padding(0, S(top), 0, S(bottom));
            t.Controls.Add(c, 0, r);
            return c;
        }

        Label MakeCaption(string text, bool section = false) => new()
        {
            Text = text,
            AutoSize = true,
            ForeColor = section ? accent : textMuted,
            Font = new Font("Segoe UI", section ? 9.5f : 9f, section ? FontStyle.Bold : FontStyle.Regular)
        };

        ComboBox MakeCombo() => new()
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = inputBg,
            ForeColor = textMain,
            Font = new Font("Segoe UI", 10f)
        };

        void Run(string cmd, JsonObject data)
        {
            try { _app.Command(cmd, data, this); }
            catch (Exception ex) { Toast($"Ошибка {ex.GetType().Name} (0x{ex.HResult:X8})"); }
        }

        Button ActionBtn(string label, string cmd, bool primary = false, int height = 38)
        {
            var b = StyleButton(new Button { Text = label }, primary, height);
            b.Click += (_, _) => Run(cmd, new());
            return b;
        }

        // Верхний диагностический баннер (всегда виден, без прокрутки)
        bool runtimeMissing = error is WebView2RuntimeNotFoundException || (FindSystemWebViewFolder() == null && !HasEvergreenWebView2());
        var banner = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = error != null ? warnBg : cardBg,
            Padding = new Padding(S(14), S(10), S(14), S(10)),
            Margin = new Padding(0, 0, 0, S(14))
        };
        var bBorderColor = error != null ? warnBorder : cardBorder;
        banner.Paint += (_, pe) =>
        {
            using var pen = new Pen(bBorderColor);
            pe.Graphics.DrawRectangle(pen, 0, 0, banner.Width - 1, banner.Height - 1);
        };
        var bannerGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            BackColor = banner.BackColor,
            Margin = Padding.Empty
        };
        bannerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bannerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var bannerInfo = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = error != null ? warnText : textMuted,
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(0, 0, S(12), 0),
            Text = error is WebView2RuntimeNotFoundException
                ? "Не найден Microsoft Edge WebView2 Runtime — показан упрощённый интерфейс."
                : error != null
                    ? $"WebView2 не запустился: {error.GetType().Name} (0x{error.HResult:X8})."
                    : "Включён упрощённый интерфейс DanyaVPN."
        };
        var bannerActions = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = banner.BackColor
        };
        if (runtimeMissing)
        {
            var installWebBtn = StyleButton(new Button { Text = "Установить WebView2", AutoSize = false, Width = S(190), Margin = new Padding(0, 0, S(8), 0) }, primary: true, height: 34);
            installWebBtn.Click += async (_, _) => await InstallWebView2Async(installWebBtn, bannerInfo);
            bannerActions.Controls.Add(installWebBtn);
        }
        var retryBtn = StyleButton(new Button { Text = "Открыть обычный интерфейс", AutoSize = false, Width = S(260), Margin = Padding.Empty }, primary: !runtimeMissing, height: 34);
        retryBtn.Click += async (_, _) => await RetryWebViewAsync();
        bannerActions.Controls.Add(retryBtn);
        bannerGrid.Controls.Add(bannerInfo, 0, 0);
        bannerGrid.Controls.Add(bannerActions, 1, 0);
        banner.Controls.Add(bannerGrid);
        grid.Controls.Add(banner, 0, 0);
        grid.SetColumnSpan(banner, 2);

        // Левая карточка: статус, подключение, режим
        var leftCard = MakeCard(new Padding(0, 0, S(8), 0));
        var status = AddRow(leftCard, new Label
        {
            Text = "DanyaVPN",
            AutoSize = true,
            ForeColor = accent,
            Font = new Font("Segoe UI", 16f, FontStyle.Bold)
        }, top: 0, bottom: 14);
        var toggle = AddRow(leftCard, ActionBtn("Подключить", "toggle", primary: true, height: 48), top: 2, bottom: 18);
        AddRow(leftCard, MakeCaption("Режим подключения"), top: 4, bottom: 4);
        var modes = AddRow(leftCard, MakeCombo(), top: 0, bottom: 16);
        modes.Items.AddRange(AppSettings.Modes.Select(m => m.Title).ToArray());
        _notice = AddRow(leftCard, new Label
        {
            Text = "",
            AutoSize = true,
            MaximumSize = new Size(S(400), 0),
            ForeColor = textMuted,
            Font = new Font("Segoe UI", 9.5f)
        }, top: 4, bottom: 0);
        grid.Controls.Add(leftCard, 0, 1);

        // Правая карточка: сервер, обновления, YouTube
        var rightCard = MakeCard(new Padding(S(8), 0, 0, 0));
        AddRow(rightCard, MakeCaption("Сервер", section: true), top: 0, bottom: 4);
        var servers = AddRow(rightCard, MakeCombo(), top: 0, bottom: 8);
        AddRow(rightCard, ActionBtn("Добавить ссылку из буфера", "addClipboard", height: 36), top: 0, bottom: 12);

        AddRow(rightCard, new Panel { Height = 1, BackColor = cardBorder }, top: 2, bottom: 10);
        AddRow(rightCard, MakeCaption("Обновления", section: true), top: 0, bottom: 4);
        var updates = AddRow(rightCard, new Label
        {
            Text = "",
            AutoSize = true,
            MaximumSize = new Size(S(440), 0),
            ForeColor = textMuted,
            Font = new Font("Segoe UI", 9.5f)
        }, top: 0, bottom: 8);
        var updRow = AddRow(rightCard, new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = cardBg,
            Margin = Padding.Empty
        }, top: 0, bottom: 6);
        updRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        updRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        updRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var check = ActionBtn("Проверить обновления", "checkUpdate", height: 36);
        check.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        check.Margin = new Padding(0, 0, S(4), 0);
        var install = ActionBtn("Обновить и перезапустить", "installUpdate", primary: true, height: 36);
        install.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        install.Margin = new Padding(S(4), 0, 0, 0);
        updRow.Controls.Add(check, 0, 0);
        updRow.Controls.Add(install, 1, 0);
        var auto = AddRow(rightCard, ActionBtn("Автопроверка", "autoUpdates", height: 34), top: 0, bottom: 0);
        grid.Controls.Add(rightCard, 1, 1);

        Server[] items = [];
        servers.SelectionChangeCommitted += (_, _) =>
        {
            if (servers.SelectedIndex >= 0) Run("select", new() { ["link"] = items[servers.SelectedIndex].Link });
        };
        modes.SelectionChangeCommitted += (_, _) =>
        {
            if (modes.SelectedIndex >= 0) Run("mode", new() { ["key"] = AppSettings.Modes[modes.SelectedIndex].Key });
        };
        _simple = () =>
        {
            var settings = _app.Settings;
            updates.Text = "DanyaVPN " + Application.ProductVersion.Split('+')[0] + " · " + _app.UpdateText;
            check.Enabled = install.Enabled = !_app.UpdateBusy;
            install.Visible = _app.HasUpdate;
            auto.Text = settings.AutoUpdates ? "Автопроверка включена" : "Автопроверка выключена";
            items = settings.AllServers().ToArray();
            if (!servers.Items.Cast<string>().SequenceEqual(items.Select(s => s.Name)))
            {
                servers.Items.Clear();
                servers.Items.AddRange(items.Select(s => s.Name).ToArray());
            }
            servers.SelectedIndex = Array.IndexOf(items, settings.Current());
            modes.SelectedIndex = Array.FindIndex(AppSettings.Modes, m => m.Key == settings.Mode);
            var vpn = _app.Vpn;
            var active = vpn.State is VpnState.On or VpnState.Connecting;
            toggle.Enabled = active || items.Length > 0;
            toggle.Text = active ? "Отключить" : "Подключить";
            status.Text = vpn.State switch
            {
                VpnState.On => "DanyaVPN • " + vpn.HealthTitle,
                VpnState.Connecting => "Подключение…",
                VpnState.Error => "Ошибка • " + vpn.Message,
                _ => items.Length == 0 ? "Добавьте ссылку VPN справа" : "DanyaVPN • Отключён"
            };
        };

        body.Controls.Add(grid);
        host.Controls.Add(body);
        host.Controls.Add(BuildSimpleTitleBar(Text));
        _fallbackHost = host;
        Controls.Add(host);
        host.BringToFront();
        _simple();
    }

    async Task EnsureWeb()
    {
        if (_web is not null && _ready) return;
        if (_web is not null) DropWeb();
        string primaryFolder = Path.Combine(AppSettings.Dir, "webview");
        string fallbackFolder = Path.Combine(Path.GetTempPath(), "DanyaVPN-webview");
        string[] folders = [primaryFolder, fallbackFolder];
        for (int i = 0; i < folders.Length; i++)
        {
            try
            {
                await EnsureWebWithFolder(folders[i]);
                return;
            }
            catch (Exception ex) when (i == 0 && ex is UnauthorizedAccessException or IOException or COMException)
            {
                DropWeb();
            }
        }
    }

    async Task EnsureWebWithFolder(string userDataFolder)
    {
        _ready = false;
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        _web = view;
        Controls.Add(view);
        _loadingHost?.BringToFront();
        var envOptions = new CoreWebView2EnvironmentOptions("--no-proxy-server");
        var bundled = Path.Combine(AppSettings.Dir, "Browser");
        string? browserFolder = File.Exists(Path.Combine(bundled, "msedgewebview2.exe")) ? bundled : null;
        CoreWebView2Environment env;
        try
        {
            env = await CoreWebView2Environment.CreateAsync(browserFolder, userDataFolder, envOptions);
        }
        catch (WebView2RuntimeNotFoundException) when (browserFolder is null)
        {
            var sysFolder = FindSystemWebViewFolder();
            if (sysFolder is null) throw;
            env = await CoreWebView2Environment.CreateAsync(sysFolder, userDataFolder, envOptions);
        }
        if (_web != view) return;
        await view.EnsureCoreWebView2Async(env);
        if (_web != view) return;
        var c = view.CoreWebView2;
        c.Settings.AreDevToolsEnabled = false;
        c.Settings.IsStatusBarEnabled = false;
        c.Settings.AreDefaultContextMenusEnabled = false;
        c.Settings.IsZoomControlEnabled = false;
        c.Settings.IsNonClientRegionSupportEnabled = true;
        c.SetVirtualHostNameToFolderMapping("app.danya", Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Deny);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        c.NavigationCompleted += (_, a) =>
        {
            if (_web != view) return;
            if (!a.IsSuccess && !_ready)
                ready.TrySetException(new InvalidOperationException($"WebView2 navigation failed: {a.WebErrorStatus}"));
        };
        c.ProcessFailed += (_, a) =>
        {
            if (_web != view) return;
            if (!_ready)
                ready.TrySetException(new InvalidOperationException($"WebView2 process failed: {a.ProcessFailedKind}"));
        };
        c.WebMessageReceived += (_, a) =>
        {
            if (_web != view) return;
            OnMessage(a.WebMessageAsJson);
            if (_ready) ready.TrySetResult();
        };
        c.NewWindowRequested += (_, a) => a.Handled = true;
        c.Navigate("https://app.danya/index.html");
        await ready.Task;
    }

    /// <summary>Окно скрыто — освобождаем браузерный движок (~100 МБ памяти).</summary>
    void DropWeb()
    {
        if (_web is null) return;
        var view = _web;
        _web = null;
        _ready = false;
        Controls.Remove(view);
        try { view.Dispose(); } catch (System.Runtime.InteropServices.COMException) { }
    }

    void OnMessage(string json)
    {
        try
        {
            var m = JsonNode.Parse(json)!.AsObject();
            var cmd = m["cmd"]!.GetValue<string>();
            if (cmd == "ready")
            {
                _ready = true;
                Push();
                SendJson(new { maximized = WindowState == FormWindowState.Maximized });
                if (ShotPath is not null) _ = Shot();
                return;
            }
            if (cmd == "winMin") { WindowState = FormWindowState.Minimized; return; }
            if (cmd == "winZoom") { WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; return; }
            if (cmd == "winClose") { BeginInvoke(Hide); return; }
            _app.Command(cmd, m, this);
        }
        catch (Exception ex) { Toast("Ошибка: " + ex.Message); }
    }

    /// <summary>Проверка вида: --shot файл.png — снимок страницы (повторяется при каждом вызове Shot).</summary>
    public static string? ShotPath;

    public async Task Shot(string? path = null)
    {
        await Task.Delay(1500);
        if (_web?.CoreWebView2 is null) return;
        await using var fs = File.Create(path ?? ShotPath!);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
    }

    /// <summary>Выполнить JS на странице (для проверки с ПК: нажатия и т. п.).</summary>
    public Task<string> Js(string code) => _web?.CoreWebView2?.ExecuteScriptAsync(code) ?? Task.FromResult("");

    public void Push()
    {
        // WebView2 доступен только из потока окна
        if (InvokeRequired) { if (IsHandleCreated) BeginInvoke(Push); return; }
        if (_simple != null) { _simple(); return; }
        if (!_ready || _web?.CoreWebView2 is null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { state = _app.StateForUi() })); } catch { }
    }

    public void SendJson(object o)
    {
        if (!_ready || _web?.CoreWebView2 is null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o)); } catch { }
    }

    void PushTick()
    {
        if (!_ready || _web?.CoreWebView2 is null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { tick = _app.TickForUi() })); } catch { }
    }

    public void Toast(string text)
    {
        if (InvokeRequired) { if (IsHandleCreated) BeginInvoke(() => Toast(text)); return; }
        if (_notice != null) { _notice.Text = text; return; }
        if (!_ready || _web?.CoreWebView2 is null) { _app.Balloon(text); return; }
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { toast = text })); } catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Крестик (и WM_CLOSE без WS_CAPTION, который WinForms помечает как TaskManagerClosing) прячет окно в трей
        if (!_app.IsQuitting && e.CloseReason is CloseReason.UserClosing or CloseReason.TaskManagerClosing or CloseReason.None)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tick.Dispose();
            DropWeb();
        }
        base.Dispose(disposing);
    }
}
