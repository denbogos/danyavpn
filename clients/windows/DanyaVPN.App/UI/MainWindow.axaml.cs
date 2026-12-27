using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace DanyaVPN.UI;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    readonly TrayApp _app;
    readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    UiState? _state;
    string? _openDlg;
    Action<string>? _askCb;
    Action? _confirmCb;
    int _focusIdx = -1;
    readonly List<(string Link, string Gid, Button Btn)> _rowsFlat = [];
    bool _proxyNoteOpen;
    bool _initialShotTaken;
    double _animPhase;

    // Спиннер кнопки обновлений и дыхание ореола
    RotateTransform? _updSpinTransform;
    RotateTransform? _pwSpinTransform;
    ScaleTransform? _haloScale;
    ScaleTransform? _wave1Scale;
    ScaleTransform? _wave2Scale;

    // Стабильные кнопки сегментов (чтобы работали скользящие пилюли)
    readonly List<(string Key, Button Btn)> _modeBtns = [];
    readonly List<(string Key, Button Btn)> _themeBtns = [];
    int _activeModeIdx;
    int _activeThemeIdx;
    bool _modeThumbPlaced;
    bool _themeThumbPlaced;

    // Count-up анимация цифр в плитках «Задержка / Скорость»
    long _lastLatTarget = -1;
    double _latStartVal, _latCurrentVal, _latTargetVal;
    double _latAnimStart = -1;
    TextBlock? _latValTb;

    double _lastDownTarget = -1;
    double _downStartVal, _downCurrentVal, _downTargetVal;
    double _downAnimStart = -1;
    TextBlock? _downValTb;

    double _lastUpTarget = -1;
    double _upStartVal, _upCurrentVal, _upTargetVal;
    double _upAnimStart = -1;
    TextBlock? _upValTb;

    bool _countUpActive;
    const double CountUpDurationSec = 0.45;

    // Счётчики поколений для плавного скрытия диалогов и тоста
    int _overlayGen;
    int _toastGen;

    public static string? ShotPath { get; set; }

    static readonly FontFeatureCollection TnumFeatures = [FontFeature.Parse("tnum")];

    static readonly Dictionary<string, string> RouteDesc = new()
    {
        ["ai"] = "ИИ-сервисы и заблокированное — через VPN. Остальное — напрямую.",
        ["noru"] = "Российские сайты — напрямую. Остальные — через VPN.",
        ["full"] = "Весь интернет — через VPN.",
    };

    static readonly Dictionary<string, string> RouteProxyDesc = new()
    {
        ["ai"] = "Для приложений, использующих прокси: ИИ-сервисы, Telegram, Instagram, X, Discord — через прокси, остальное — напрямую.",
        ["noru"] = "Для приложений, использующих прокси: российские сайты — напрямую, остальные — через прокси.",
        ["full"] = "Для приложений, использующих прокси: весь их трафик — через прокси.",
    };

    static string RouteMoreText(string mode, bool proxy)
    {
        var via = proxy ? "прокси" : "VPN";
        var body = mode switch
        {
            "ai" => $"Через {via} — по списку доменов: ChatGPT, Claude, Gemini и другие ИИ-сервисы, Telegram, Instagram и Facebook, X, Discord, LinkedIn, Signal и часть заблокированных сайтов. Всё остальное — напрямую. Сайт, которого нет в списке, пойдёт напрямую, даже если он заблокирован.",
            "noru" => $"Напрямую идут сайты в зонах .ru, .su, .рф и российские сервисы (банки, Госуслуги, MAX, Яндекс, VK, Ozon, Wildberries, Avito, 2GIS) с локальным Split-DNS через Яндекс DoH. Остальное и ИИ — через {via} и 1.1.1.1.",
            "full" => $"Через {via} идёт всё, включая российские сайты. Напрямую — только домашняя сеть и адрес самого сервера.",
            _ => "",
        };
        return body + (proxy ? "\n\nСейчас работает только прокси: правила действуют для приложений, настроенных на него." : "");
    }

    static readonly Dictionary<string, string> GeoLabels = new()
    {
        ["server"] = "сервер DanyaVPN",
        ["runetfreedom"] = "runetfreedom",
        ["bundled"] = "встроенные",
    };

    public MainWindow()
    {
        _app = null!;
        InitializeComponent();
    }

    public MainWindow(TrayApp app)
    {
        _app = app;
        InitializeComponent();
        RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);

        StatRx.FontFeatures = TnumFeatures;
        StatTx.FontFeatures = TnumFeatures;
        StatUp.FontFeatures = TnumFeatures;
        TrafficText.FontFeatures = TnumFeatures;
        DnsPillText.FontFeatures = TnumFeatures;

        TrySetWindowIcon();
        SetupStaticIcons();
        SetupAnimations();

        TopBar.PointerPressed += OnTopBarPointerPressed;
        TitleDragArea.PointerPressed += OnTopBarPointerPressed;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        _tickTimer.Tick += (_, _) => PushTick(_app.TickForUi());
        _animTimer.Tick += OnAnimTick;
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToast();
        };

        ModesGrid.SizeChanged += (_, _) => PositionThumb(ModesGrid, ModeThumb, _activeModeIdx, animate: false);
        ThemeGrid.SizeChanged += (_, _) => PositionThumb(ThemeGrid, ThemeThumb, _activeThemeIdx, animate: false);

        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                UpdateZoomIcon();
                RootPanel.Margin = WindowState == WindowState.Maximized ? OffScreenMargin : new Thickness(0);
            }
            else if (e.Property == BoundsProperty)
            {
                SearchHint.IsVisible = Bounds.Width >= 1000;
            }
            else if (e.Property == IsVisibleProperty)
            {
                if (IsVisible)
                {
                    _tickTimer.Start();
                    UpdateAnimTimer();
                    Push(_app.StateForUi());
                    _app.OnWindowShown();
                }
                else
                {
                    _tickTimer.Stop();
                    _animTimer.Stop();
                }
            }
        };

        Opened += async (_, _) =>
        {
            ApplyTheme();
            UpdateZoomIcon();
            Push(_app.StateForUi());
            if (!_initialShotTaken && !string.IsNullOrEmpty(ShotPath))
            {
                _initialShotTaken = true;
                await Shot(ShotPath);
            }
        };
    }

    void TrySetWindowIcon()
    {
        try
        {
            using var s = Avalonia.Platform.AssetLoader.Open(new Uri("avares://DanyaVPN/app.ico"));
            Icon = new WindowIcon(s);
        }
        catch { }
    }

    void SetupStaticIcons()
    {
        LogoHost.Content = Icons.Make("logo", 24, 3.1, "AccBrush");
        AddIconHost.Content = Icons.Make("plus", 18, 2.0, "AccTextBrush");
        GearBtn.Content = Icons.Make("gear", 18, 1.9, "TextBrush");
        WinMinBtn.Content = Icons.Make("winMin", 15, 1.55, "TextBrush");
        WinCloseBtn.Content = Icons.Make("winClose", 15, 1.55, "TextBrush");
        SearchIconHost.Content = Icons.Make("search", 17, 1.9, "DimBrush");
        ProxyNoteIcon.Content = Icons.Make("info", 15, 1.9, "WarnBrush");
        OptClipIcon.Content = Icons.Make("clip", 20, 1.9, "AccTextBrush");
        OptLinkIcon.Content = Icons.Make("link", 20, 1.9, "AccTextBrush");
        OptFileIcon.Content = Icons.Make("file", 20, 1.9, "AccTextBrush");
        FolderChevIcon.Content = Icons.Make("chev", 18, 1.9, "DimBrush");

        DlgAddClose.Content = Icons.Make("x", 18, 1.9, "TextBrush");
        DlgSettingsClose.Content = Icons.Make("x", 18, 1.9, "TextBrush");
        DlgStatsClose.Content = Icons.Make("x", 18, 1.9, "TextBrush");
        DlgLogClose.Content = Icons.Make("x", 18, 1.9, "TextBrush");
        DlgAboutClose.Content = Icons.Make("x", 18, 1.9, "TextBrush");
        DlgRouteClose.Content = Icons.Make("x", 18, 1.9, "TextBrush");

        LogRefreshBtn.Content = IconLabel("refresh", "Обновить", 16, "TextBrush");

        UpdateZoomIcon();
    }

    static Control IconLabel(string iconName, string text, double iconSize, string brushKey)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(Icons.Make(iconName, iconSize, 1.9, brushKey));
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    void SetupAnimations()
    {
        _haloScale = new ScaleTransform(1, 1);
        PwHalo.RenderTransform = _haloScale;

        _wave1Scale = new ScaleTransform(1, 1);
        _wave2Scale = new ScaleTransform(1, 1);
        PwWave1.RenderTransform = _wave1Scale;
        PwWave2.RenderTransform = _wave2Scale;

        _pwSpinTransform = new RotateTransform(0);
        PwSpinner.RenderTransform = _pwSpinTransform;
        PwSpinnerArc.Data = Geometry.Parse("M 54 3 A 51 51 0 0 1 105 54");
    }

    void UpdateZoomIcon()
    {
        bool max = WindowState == WindowState.Maximized;
        WinZoomBtn.Content = Icons.Make(max ? "winRestore" : "winExpand", 15, 1.55, "TextBrush");
        ToolTip.SetTip(WinZoomBtn, max ? "Восстановить" : "Развернуть");
    }

    void UpdateAnimTimer()
    {
        bool need = IsVisible && ((_state is { } s && (s.State == "On" || s.State == "Connecting" || s.Updates.Busy)) || _countUpActive);
        if (need && !_animTimer.IsEnabled) _animTimer.Start();
        else if (!need && _animTimer.IsEnabled) _animTimer.Stop();
    }

    void OnAnimTick(object? sender, EventArgs e)
    {
        _animPhase = (_animPhase + 0.033) % 10000.0;
        if (_state is null) return;

        if (_state.State == "On" && _haloScale is not null)
        {
            double breathe = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * ((_animPhase % 4.5) / 4.5));
            double scale = 1.0 + 0.13 * breathe;
            _haloScale.ScaleX = scale;
            _haloScale.ScaleY = scale;
            PwHalo.Opacity = 0.42 + 0.48 * breathe;
        }
        else
        {
            PwHalo.Opacity = 0;
            if (_haloScale is not null) { _haloScale.ScaleX = 1; _haloScale.ScaleY = 1; }
        }

        PwWave1.Opacity = 0;
        PwWave2.Opacity = 0;

        if (_state.State == "Connecting" && _pwSpinTransform is not null)
            _pwSpinTransform.Angle = (_animPhase * 380) % 360;

        if (_state.Updates.Busy && _updSpinTransform is not null)
            _updSpinTransform.Angle = (_animPhase * 300) % 360;

        if (_countUpActive)
        {
            bool anyRunning = false;
            anyRunning |= StepCountUp(ref _latAnimStart, _latStartVal, _latTargetVal, ref _latCurrentVal, _latValTb);
            anyRunning |= StepCountUp(ref _downAnimStart, _downStartVal, _downTargetVal, ref _downCurrentVal, _downValTb);
            anyRunning |= StepCountUp(ref _upAnimStart, _upStartVal, _upTargetVal, ref _upCurrentVal, _upValTb);
            _countUpActive = anyRunning;
            if (!_countUpActive) UpdateAnimTimer();
        }
    }

    bool StepCountUp(ref double startTime, double startVal, double targetVal, ref double currentVal, TextBlock? tb)
    {
        if (startTime < 0) return false;
        double elapsed = _animPhase - startTime;
        if (elapsed < 0) elapsed = 0;
        double t = Math.Clamp(elapsed / CountUpDurationSec, 0, 1);
        double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
        currentVal = startVal + (targetVal - startVal) * eased;
        if (tb is not null)
            tb.Text = Math.Round(currentVal).ToString(CultureInfo.InvariantCulture);
        if (t >= 1.0)
        {
            currentVal = targetVal;
            startTime = -1;
            return false;
        }
        return true;
    }

    void OnTopBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        BeginMoveDrag(e);
    }

    // ==================== Публичные методы для TrayApp ====================

    public void ApplyTheme()
    {
        var dark = _app.IsDark();
        if (Application.Current is { } app)
            ThemeResources.Apply(app.Resources, dark);
        if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
            Gfx.DarkTitleBar(hwnd, dark);
        Push(_app.StateForUi());
    }

    public void PlaceNearTray()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null) return;
        var wa = screen.WorkingArea;
        double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        int w = (int)((Bounds.Width > 100 ? Bounds.Width : Width) * scale);
        int h = (int)((Bounds.Height > 100 ? Bounds.Height : Height) * scale);
        int x = wa.X + (wa.Width - w) / 2;
        int y = wa.Y + (wa.Height - h) / 2;
        x = Math.Max(wa.X, Math.Min(x, wa.Right - Math.Min(w, wa.Width)));
        y = Math.Max(wa.Y, Math.Min(y, wa.Bottom - Math.Min(h, wa.Height)));
        Position = new PixelPoint(x, y);
    }

    public void BringToFrontReliably()
    {
        if (!IsVisible)
        {
            PlaceNearTray();
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
            if (TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero)
                ShowWindow(h, 9);
        }
        Activate();
        if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
            if (GetForegroundWindow() != hwnd)
            {
                Topmost = true;
                Topmost = false;
                Activate();
                SetForegroundWindow(hwnd);
            }
        }
    }

    public void Push(UiState? state = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Push(state));
            return;
        }
        _state = state ?? _app.StateForUi();
        if (Application.Current is { } app)
            ThemeResources.Apply(app.Resources, _state.Dark);
        if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
            Gfx.DarkTitleBar(hwnd, _state.Dark);
        Render(_state);
        UpdateAnimTimer();
    }

    public void PushTick(UiTick tick)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => PushTick(tick));
            return;
        }
        if (_state is null) return;
        _state = _state with { Uptime = tick.Uptime, Rx = tick.Rx, Tx = tick.Tx };
        RenderLive(_state);
    }

    public void SetLog(string text)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetLog(text));
            return;
        }
        LogTextBox.Text = string.IsNullOrEmpty(text) ? "Журнал пуст" : text;
        LogTextBox.CaretIndex = LogTextBox.Text.Length;
    }

    public void Toast(string text)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Toast(text));
            return;
        }
        _toastGen++;
        ToastText.Text = text;
        ToastBorder.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            ToastBorder.Classes.Add("open");
        }, DispatcherPriority.Render);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    void HideToast()
    {
        int gen = ++_toastGen;
        ToastBorder.Classes.Remove("open");
        DispatcherTimer.RunOnce(() =>
        {
            if (gen == _toastGen)
                ToastBorder.IsVisible = false;
        }, TimeSpan.FromMilliseconds(220));
    }

    public async Task Shot(string? path = null)
    {
        var outPath = path ?? ShotPath;
        if (string.IsNullOrEmpty(outPath)) return;
        await Task.Delay(500);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var target = RootPanel;
            double scale = RenderScaling > 0 ? RenderScaling : 1.0;
            int pw = Math.Max(1, (int)Math.Ceiling(target.Bounds.Width * scale));
            int ph = Math.Max(1, (int)Math.Ceiling(target.Bounds.Height * scale));
            target.UpdateLayout();
            var dpi = new Vector(96 * scale, 96 * scale);
            using var rtb = new RenderTargetBitmap(new PixelSize(pw, ph), dpi);
            rtb.Render(target);
            var dir = System.IO.Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            rtb.Save(outPath);
        }, DispatcherPriority.Render);
    }

    public void OpenDialogByName(string name)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OpenDialogByName(name));
            return;
        }
        switch (name.ToLowerInvariant())
        {
            case "add": OpenDlg("add"); break;
            case "settings": OpenDlg("settings"); break;
            case "stats": OpenDlg("stats"); break;
            case "log": OpenDlg("log"); _app.Command("getLog"); break;
            case "about": OpenDlg("about"); break;
            case "route": ShowRouteInfoDialog(); break;
            case "close": CloseAll(); break;
        }
    }

    // ==================== Рендер состояния ====================

    IBrush Res(string key) => (Application.Current?.TryFindResource(key, out var v) == true && v is IBrush b)
        ? b
        : Brushes.Transparent;

    BoxShadows ResShadow(string key) => (Application.Current?.TryFindResource(key, out var v) == true && v is BoxShadows bs)
        ? bs
        : default;

    void RenderLive(UiState s)
    {
        bool on = s.State == "On", wait = s.State == "Connecting";
        SubRow.Children.Clear();
        if (on)
        {
            if (!string.IsNullOrEmpty(s.ServerFlag))
                SubRow.Children.Add(new FlagBadge(s.ServerFlag, 15, 10.5));
            SubRow.Children.Add(new TextBlock
            {
                Text = $"{s.ServerLabel} · в сети {s.Uptime}",
                FontSize = 12,
                Foreground = Res("MutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 276,
            });
        }
        else if (wait)
        {
            bool customMsg = !string.IsNullOrEmpty(s.Message) && s.Message != "Подключаюсь…";
            if (!customMsg && !string.IsNullOrEmpty(s.ServerFlag))
                SubRow.Children.Add(new FlagBadge(s.ServerFlag, 15, 10.5));
            SubRow.Children.Add(new TextBlock
            {
                Text = customMsg ? s.Message : s.ServerLabel,
                FontSize = 12,
                Foreground = Res("MutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 290,
            });
        }
        else
        {
            SubRow.Children.Add(new TextBlock
            {
                Text = s.State == "Error"
                    ? s.Message
                    : (!string.IsNullOrEmpty(s.Server) ? "Нажмите, чтобы подключиться" : "Сначала добавьте сервер"),
                FontSize = 12.5,
                Foreground = Res(s.State == "Error" ? "ErrBrush" : "MutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 296,
            });
        }

        Sub2Row.Children.Clear();
        if (s.Auto.Selected && s.Auto.Top.Count > 0)
        {
            var first = s.Auto.Top[0];
            Sub2Row.IsVisible = true;
            if (on)
            {
                var rest = s.Auto.Top.Skip(1).ToList();
                if (rest.Count > 0)
                {
                    Sub2Row.Children.Add(new TextBlock { Text = "Резерв Топ-3:", FontSize = 12.5, Foreground = Res("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
                    for (int i = 0; i < rest.Count; i++)
                    {
                        if (i > 0) Sub2Row.Children.Add(new TextBlock { Text = "·", FontSize = 12.5, Foreground = Res("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
                        Sub2Row.Children.Add(new FlagBadge(rest[i].Flag, 16, 11));
                        Sub2Row.Children.Add(new TextBlock { Text = rest[i].Ms is > 0 ? $"{rest[i].Ms} мс" : rest[i].Name, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Res("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
                    }
                }
                else
                {
                    Sub2Row.Children.Add(new TextBlock { Text = "Авто · быстрейший узел", FontSize = 12.5, Foreground = Res("MutedBrush") });
                }
            }
            else
            {
                Sub2Row.Children.Add(new TextBlock { Text = "Авто:", FontSize = 12.5, Foreground = Res("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
                Sub2Row.Children.Add(new FlagBadge(first.Flag, 16, 11));
                Sub2Row.Children.Add(new TextBlock { Text = first.Name, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Res("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
            }
        }
        else if (!on && !wait && s.State != "Error" && s.Current is { } c)
        {
            Sub2Row.IsVisible = true;
            Sub2Row.Children.Add(new TextBlock { Text = "Выбран:", FontSize = 12.5, Foreground = Res("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
            Sub2Row.Children.Add(new FlagBadge(c.Flag, 16, 11));
            Sub2Row.Children.Add(new TextBlock { Text = c.Name, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Res("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            Sub2Row.IsVisible = false;
        }

        TrafficText.IsVisible = on && !string.IsNullOrEmpty(s.Rx);
        TrafficText.Text = TrafficText.IsVisible ? $"За сеанс: ↓ {s.Rx}  ·  ↑ {s.Tx}" : "";

        StatRx.Text = string.IsNullOrEmpty(s.Rx) ? "—" : s.Rx;
        StatTx.Text = string.IsNullOrEmpty(s.Tx) ? "—" : s.Tx;
        StatUp.Text = on ? s.Uptime : "—";
    }

    void Render(UiState s)
    {
        bool on = s.State == "On", wait = s.State == "Connecting";
        bool proxyMode = on && s.Test;

        // Размер кнопки питания (меньше в тестовом прокси-режиме)
        PwWrap.Width = proxyMode ? 92 : 108;
        PwWrap.Height = proxyMode ? 92 : 108;
        double pwSize = proxyMode ? 76 : 92;
        var pwRadius = new CornerRadius(proxyMode ? 38 : 46);
        PwBtnShadow.Width = pwSize;
        PwBtnShadow.Height = pwSize;
        PwBtnShadow.CornerRadius = pwRadius;
        PwBtnShadow.BoxShadow = ResShadow(on ? "PwOnShadow" : "PwShadow");
        PwBtn.Width = pwSize;
        PwBtn.Height = pwSize;
        PwBtn.CornerRadius = pwRadius;
        PwSpinner.Width = PwWrap.Width;
        PwSpinner.Height = PwWrap.Height;
        PwSpinner.IsVisible = wait;
        PwHalo.Width = proxyMode ? 80 : 96;
        PwHalo.Height = proxyMode ? 80 : 96;
        if (!on)
        {
            PwHalo.Opacity = 0;
            if (_haloScale is not null) { _haloScale.ScaleX = 1; _haloScale.ScaleY = 1; }
            PwWave1.Opacity = 0;
            PwWave2.Opacity = 0;
            ResetCountUp();
        }

        PwBtn.Background = Res(on ? "PwOnBrush" : wait ? "PwWaitBrush" : "PwOffBrush");
        PwBtn.BorderBrush = Res(on ? "PwOnBorderBrush" : "PwOffBorderBrush");
        PwBtn.Content = Icons.Make("power", proxyMode ? 28 : 32, 2.35, on ? "PwOnIconBrush" : wait ? "TextBrush" : "PwIconBrush");
        ToolTip.SetTip(PwBtn, on ? "Выключить VPN" : wait ? "Отменить подключение" : "Подключиться");

        bool isSplit = s.Mode != "full";
        DnsPill.IsVisible = on;
        DnsPillText.Text = isSplit ? "Split-DNS · РФ напрямую" : "Весь трафик и DNS в VPN";
        DnsTagText.Text = isSplit ? "Split-DNS · 77.88.8.8 ↔ 1.1.1.1" : "DNS · 1.1.1.1 (VPN)";

        StatusText.Text = s.State switch
        {
            "On" => string.IsNullOrEmpty(s.Health.Title) ? "Проверяю связь…" : s.Health.Title,
            "Connecting" => "Подключаемся…",
            "Error" => "Не подключено",
            _ => "Отключено",
        };
        StatusText.Foreground = (on && s.Health.State == "Failed") ? Res("ErrBrush") : Res("TextBrush");

        RenderLive(s);

        // Предупреждение тестового прокси
        ProxyNote.IsVisible = proxyMode;
        if (proxyMode)
        {
            ProxyNoteBody.Text = $"Это тестовый режим. Через VPN идут только программы, в которых указан прокси SOCKS5 127.0.0.1:{s.TestPort}. Браузер и остальные программы без этой настройки работают напрямую, без VPN.";
            ProxyNoteBody.IsVisible = _proxyNoteOpen;
        }

        // Две умные плитки 38/62 (Задержка + Скорость)
        var checkLine = s.Check.Line;
        var checkKind = s.Check.Kind;
        if (on && string.IsNullOrEmpty(checkLine) && s.Health.State == "Failed" && !string.IsNullOrEmpty(s.Health.Detail))
        {
            checkLine = s.Health.Detail;
            checkKind = "err";
        }

        SmartTilesRow.IsVisible = on;
        if (on)
            RenderSmartTiles(s);

        StatRow.Children.Clear();
        StatRow.IsVisible = false;

        var lt = on ? checkLine.TrimStart('✓', '✗', ' ') : "";
        bool showAlertLine = on && lt.Length > 0 && checkKind is "err" or "warn";
        LineRow.Children.Clear();
        LineRow.IsVisible = showAlertLine;
        if (showAlertLine)
        {
            bool errLine = checkKind == "err";
            LineRow.Children.Add(Icons.Make("info", 14, 1.9, errLine ? "ErrBrush" : "WarnBrush"));
            LineRow.Children.Add(new TextBlock
            {
                Text = lt,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = Res(errLine ? "ErrBrush" : "WarnBrush"),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 280,
            });
        }

        // Переключатель маршрутов
        RenderModes(s);

        var dict = proxyMode ? RouteProxyDesc : RouteDesc;
        var rText = dict.GetValueOrDefault(s.Mode, "");
        RouteDescText.Inlines!.Clear();
        RouteDescText.Inlines.Add(new Run(rText + " "));
        RouteDescText.Inlines.Add(new InlineUIContainer
        {
            Child = Icons.Make("info", 14, 1.9, "AccTextBrush"),
            BaselineAlignment = BaselineAlignment.Center,
        });

        var activeGeo = string.IsNullOrEmpty(s.Geo.ActiveSource) ? (s.IsPersonal ? "server" : "bundled") : s.Geo.ActiveSource;
        RuBaseText.Text = "RU-база: " + GeoLabels.GetValueOrDefault(activeGeo, activeGeo);
        RuDateText.Text = (!string.IsNullOrEmpty(s.Geo.Updated) && s.Geo.Updated != "—") ? s.Geo.Updated : "Без утечек";

        // Кнопка пинга всех
        PingAllBtn.IsEnabled = s.Groups.Count > 0;
        PingAllBtn.Content = IconLabel("gauge", s.PingingAll ? "Проверяю все…" : "Проверить задержку", 17, "TextBrush");

        // Кнопка обновлений в шапке
        RenderUpdateButton(s);

        // Список серверов
        RenderGroups(s);

        // Диалоги
        SetToggle(TgIpv6, TgIpv6Knob, s.BlockIpv6);
        SetToggle(TgKs, TgKsKnob, s.KillSwitch);
        SetToggle(TgAuto, TgAutoKnob, s.Autostart);
        SetToggle(TgUpdates, TgUpdatesKnob, s.Updates.Auto);

        UpdHintText.Text = s.IsPersonal ? "После подключения к серверу DanyaVPN" : "Через GitHub Releases (SHA-256)";
        AboutSub.Text = s.IsPersonal ? "Личный VPN: свои серверы и подписки" : "Универсальный VPN: свои серверы и подписки (GPLv3)";
        if (s.IsPersonal)
        {
            GeoStatusText.Text = "Централизованные базы с сервера DanyaVPN (через «Проверить обновления»)";
            GeoUpdWrap.IsVisible = false;
        }
        else
        {
            var dt = (!string.IsNullOrEmpty(s.Geo.Updated) && s.Geo.Updated != "—") ? " · " + s.Geo.Updated : "";
            GeoStatusText.Text = $"Источник: runetfreedom · активна: {GeoLabels.GetValueOrDefault(activeGeo, activeGeo)}{dt}";
            GeoUpdWrap.IsVisible = true;
        }

        OtaVersionText.Text = $"DanyaVPN {s.Version} · Xray {s.Xray}";
        OtaStatusText.Text = s.Updates.Text;
        OtaCheckBtn.IsEnabled = !s.Updates.Busy;
        OtaInstallBtn.IsEnabled = !s.Updates.Busy;
        OtaInstallBtn.IsVisible = s.Updates.Available;

        RenderThemeSeg(s);

        StatServer.Text = s.Current is { } cs ? $"{cs.Name} · {cs.Desc}" : "—";
        StatMode.Text = s.Modes.FirstOrDefault(m => m.Key == s.Mode)?.Title ?? "";
        AboutVer.Text = "DanyaVPN " + s.Version;
        AboutXray.Text = "Xray " + s.Xray;
    }

    void ResetCountUp()
    {
        _lastLatTarget = -1;
        _lastDownTarget = -1;
        _lastUpTarget = -1;
        _latAnimStart = -1;
        _downAnimStart = -1;
        _upAnimStart = -1;
        _latCurrentVal = 0;
        _downCurrentVal = 0;
        _upCurrentVal = 0;
        _latValTb = null;
        _downValTb = null;
        _upValTb = null;
        _countUpActive = false;
    }

    string StartOrContinueCountUp(double newTarget, ref double lastTarget, ref double startVal, ref double currentVal, ref double animStart)
    {
        if (Math.Abs(newTarget - lastTarget) > 0.01)
        {
            startVal = lastTarget >= 0 ? currentVal : 0;
            lastTarget = newTarget;
            animStart = _animPhase;
            _countUpActive = true;
            UpdateAnimTimer();
            return Math.Round(startVal).ToString(CultureInfo.InvariantCulture);
        }
        return Math.Round(animStart >= 0 ? currentVal : newTarget).ToString(CultureInfo.InvariantCulture);
    }

    void RenderSmartTiles(UiState s)
    {
        var via = s.Test ? "прокси" : "VPN";
        bool checking = s.Health.State == "Checking";
        bool failed = s.Health.State == "Failed";

        // ---------- Левая плитка (38%): Задержка ----------
        string dotBrush = "DimBrush";
        string? dotGlow = null;
        if (!checking)
        {
            if (failed || s.Check.Ms < 0) { dotBrush = "ErrBrush"; dotGlow = "DotGlowErr"; }
            else if (s.Check.Ms is > 0 and < 300) { dotBrush = "AccBrush"; dotGlow = "DotGlowAcc"; }
            else if (s.Check.Ms is >= 300 and < 800) { dotBrush = "WarnBrush"; dotGlow = "DotGlowWarn"; }
            else if (s.Check.Ms >= 800) { dotBrush = "ErrBrush"; dotGlow = "DotGlowErr"; }
        }

        var latTop = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto") };
        latTop.Children.Add(new TextBlock
        {
            Text = "Задержка",
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = Res("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = Res(dotBrush),
            BoxShadow = dotGlow is not null ? ResShadow(dotGlow) : default,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dot, 1);
        latTop.Children.Add(dot);

        var latVal = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        string latText;
        if (s.Check.Ms > 0)
        {
            double lastLat = _lastLatTarget;
            _latTargetVal = s.Check.Ms;
            latText = StartOrContinueCountUp(s.Check.Ms, ref lastLat, ref _latStartVal, ref _latCurrentVal, ref _latAnimStart);
            _lastLatTarget = (long)lastLat;
        }
        else
        {
            _lastLatTarget = -1;
            _latAnimStart = -1;
            _latCurrentVal = 0;
            latText = checking ? "…" : "—";
        }
        var latTb = new TextBlock
        {
            Text = latText,
            FontSize = 21,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = -0.5,
            FontFeatures = TnumFeatures,
            Foreground = Res(s.Check.Ms > 0 ? "TextBrush" : "DimBrush"),
            VerticalAlignment = VerticalAlignment.Bottom,
            LineHeight = 22,
        };
        _latValTb = s.Check.Ms > 0 ? latTb : null;
        latVal.Children.Add(latTb);
        if (s.Check.Ms > 0)
        {
            latVal.Children.Add(new TextBlock
            {
                Text = "мс",
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = Res("MutedBrush"),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 2),
            });
        }

        var latSub = new TextBlock
        {
            Text = checking ? "Проверяю…" : "Проверить",
            FontSize = 10.5,
            FontWeight = FontWeight.Medium,
            Foreground = Res("DimBrush"),
        };

        var latRoot = new Grid { RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"), Margin = new Thickness(11, 10, 11, 9) };
        Grid.SetRow(latTop, 0);
        Grid.SetRow(latVal, 1);
        Grid.SetRow(latSub, 2);
        latRoot.Children.Add(latTop);
        latRoot.Children.Add(latVal);
        latRoot.Children.Add(latSub);
        LatencyTileBtn.Content = latRoot;
        var atPart = string.IsNullOrEmpty(s.Health.At) ? "" : $" · проверено в {s.Health.At}";
        ToolTip.SetTip(LatencyTileBtn, $"Задержка через {via}{atPart}\nНажмите, чтобы перепроверить связь");

        // ---------- Правая плитка (62%): Скорость ----------
        bool speeding = s.Check.Speeding;
        bool hasMeasured = s.Check.Down >= 0 || s.Check.Up >= 0;
        SpeedTileBtn.IsEnabled = !speeding;

        var spdTop = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto") };
        spdTop.Children.Add(new TextBlock
        {
            Text = "Скорость",
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = Res("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var spdMeta = new TextBlock
        {
            Text = speeding ? "…" : (hasMeasured && !string.IsNullOrEmpty(s.Check.SpeedAt) ? s.Check.SpeedAt : "›"),
            FontSize = speeding || hasMeasured ? 10.5 : 13,
            FontWeight = FontWeight.Medium,
            FontFeatures = TnumFeatures,
            Foreground = Res("DimBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = speeding || hasMeasured ? default : new Thickness(0, -2, 0, 0),
        };
        Grid.SetColumn(spdMeta, 1);
        spdTop.Children.Add(spdMeta);

        var spdRoot = new Grid { Margin = new Thickness(12, 10, 12, 9) };
        if (speeding)
        {
            _lastDownTarget = -1; _lastUpTarget = -1;
            _downAnimStart = -1; _upAnimStart = -1;
            _downValTb = null; _upValTb = null;

            spdRoot.RowDefinitions = RowDefinitions.Parse("Auto,*,Auto");
            Grid.SetRow(spdTop, 0);
            spdRoot.Children.Add(spdTop);
            var mid = new TextBlock
            {
                Text = "Измеряю…",
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                Foreground = Res("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(mid, 1);
            spdRoot.Children.Add(mid);
            var bot = new TextBlock
            {
                Text = "До 20 секунд",
                FontSize = 10.5,
                FontWeight = FontWeight.Medium,
                Foreground = Res("DimBrush"),
            };
            Grid.SetRow(bot, 2);
            spdRoot.Children.Add(bot);
        }
        else if (hasMeasured)
        {
            spdRoot.RowDefinitions = RowDefinitions.Parse("Auto,*");
            Grid.SetRow(spdTop, 0);
            spdRoot.Children.Add(spdTop);

            var cols = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("*,1,*"),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var downCol = SpeedMetricCol("arrDownOpen", "AccBrush", s.Check.Down, ref _lastDownTarget, ref _downStartVal, ref _downCurrentVal, ref _downTargetVal, ref _downAnimStart, out _downValTb);
            Grid.SetColumn(downCol, 0);
            cols.Children.Add(downCol);

            var sep = new Border { Width = 1, Height = 26, Background = Res("LineBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
            Grid.SetColumn(sep, 1);
            cols.Children.Add(sep);

            var upCol = SpeedMetricCol("arrUpOpen", "UpBrush", s.Check.Up, ref _lastUpTarget, ref _upStartVal, ref _upCurrentVal, ref _upTargetVal, ref _upAnimStart, out _upValTb);
            upCol.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(upCol, 2);
            cols.Children.Add(upCol);

            Grid.SetRow(cols, 1);
            spdRoot.Children.Add(cols);
        }
        else
        {
            _lastDownTarget = -1; _lastUpTarget = -1;
            _downAnimStart = -1; _upAnimStart = -1;
            _downValTb = null; _upValTb = null;

            spdRoot.RowDefinitions = RowDefinitions.Parse("Auto,*,Auto");
            Grid.SetRow(spdTop, 0);
            spdRoot.Children.Add(spdTop);

            var cta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            cta.Children.Add(Icons.MakeDualArrows(16));
            cta.Children.Add(new TextBlock
            {
                Text = "Измерить",
                FontSize = 16,
                FontWeight = FontWeight.SemiBold,
                LetterSpacing = -0.3,
                Foreground = Res("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetRow(cta, 1);
            spdRoot.Children.Add(cta);

            var hint = new TextBlock
            {
                Text = "Загрузка и отдача",
                FontSize = 10.5,
                FontWeight = FontWeight.Medium,
                Foreground = Res("DimBrush"),
            };
            Grid.SetRow(hint, 2);
            spdRoot.Children.Add(hint);
        }

        SpeedTileBtn.Content = spdRoot;
        var spdTip = $"Измерить загрузку и отдачу через {via}";
        if (hasMeasured && !string.IsNullOrEmpty(s.Check.SpeedLine)) spdTip += "\n" + s.Check.SpeedLine;
        ToolTip.SetTip(SpeedTileBtn, spdTip);
    }

    Control SpeedMetricCol(string iconName, string brushKey, double value,
        ref double lastTarget, ref double startVal, ref double currentVal, ref double targetVal, ref double animStart, out TextBlock? valTb)
    {
        var sp = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(Icons.Make(iconName, 11, 1.9, brushKey));
        string text;
        if (value >= 0)
        {
            targetVal = value;
            text = StartOrContinueCountUp(value, ref lastTarget, ref startVal, ref currentVal, ref animStart);
        }
        else
        {
            lastTarget = -1;
            animStart = -1;
            currentVal = 0;
            text = "—";
        }
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 16.5,
            FontWeight = FontWeight.SemiBold,
            LetterSpacing = -0.4,
            FontFeatures = TnumFeatures,
            Foreground = Res(value >= 0 ? "TextBrush" : "DimBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            LineHeight = 18,
        };
        valTb = value >= 0 ? tb : null;
        top.Children.Add(tb);
        sp.Children.Add(top);
        sp.Children.Add(new TextBlock
        {
            Text = "Мбит/с",
            FontSize = 10.5,
            FontWeight = FontWeight.Medium,
            Foreground = Res("DimBrush"),
            Margin = new Thickness(14, 0, 0, 0),
        });
        return sp;
    }

    void PositionThumb(Grid grid, Border thumb, int index, bool animate)
    {
        double w = grid.Bounds.Width;
        if (w <= 0) return;
        double x = index * (w / 3.0);
        var target = TransformOperations.Parse($"translateX({x.ToString("0.##", CultureInfo.InvariantCulture)}px)");
        if (!animate)
        {
            var saved = thumb.Transitions;
            thumb.Transitions = null;
            thumb.RenderTransform = target;
            Dispatcher.UIThread.Post(() => thumb.Transitions = saved, DispatcherPriority.Render);
        }
        else
        {
            thumb.RenderTransform = target;
        }
    }

    void RenderModes(UiState s)
    {
        if (_modeBtns.Count == 0 && s.Modes.Count > 0)
        {
            for (int i = 0; i < s.Modes.Count && i < 3; i++)
            {
                var m = s.Modes[i];
                var label = m.Key switch { "full" => "Всё", "ai" => "Только ИИ", _ => "Кроме РФ" };
                var btn = new Button { Content = label };
                btn.Classes.Add("segBtn");
                var key = m.Key;
                btn.Click += (_, _) => _app.Command("mode", new JsonObject { ["key"] = key });
                Grid.SetColumn(btn, i);
                ModesGrid.Children.Add(btn);
                _modeBtns.Add((key, btn));
            }
        }
        int active = 0;
        for (int i = 0; i < _modeBtns.Count; i++)
        {
            bool isAct = _modeBtns[i].Key == s.Mode;
            if (isAct)
            {
                active = i;
                _modeBtns[i].Btn.Classes.Add("active");
            }
            else
            {
                _modeBtns[i].Btn.Classes.Remove("active");
            }
        }
        _activeModeIdx = active;
        bool animate = _modeThumbPlaced && ModesGrid.Bounds.Width > 0;
        PositionThumb(ModesGrid, ModeThumb, active, animate);
        if (ModesGrid.Bounds.Width > 0) _modeThumbPlaced = true;
    }

    void RenderThemeSeg(UiState s)
    {
        if (_themeBtns.Count == 0)
        {
            (string Key, string Label)[] themes = [("auto", "Как в Windows"), ("dark", "Тёмная"), ("light", "Светлая")];
            for (int i = 0; i < themes.Length; i++)
            {
                var (k, label) = themes[i];
                var btn = new Button { Content = label };
                btn.Classes.Add("segBtn");
                btn.Click += (_, _) => _app.Command("setTheme", new JsonObject { ["v"] = k });
                Grid.SetColumn(btn, i);
                ThemeGrid.Children.Add(btn);
                _themeBtns.Add((k, btn));
            }
        }
        int active = 0;
        for (int i = 0; i < _themeBtns.Count; i++)
        {
            bool isAct = _themeBtns[i].Key == s.Theme;
            if (isAct)
            {
                active = i;
                _themeBtns[i].Btn.Classes.Add("active");
            }
            else
            {
                _themeBtns[i].Btn.Classes.Remove("active");
            }
        }
        _activeThemeIdx = active;
        bool animate = _themeThumbPlaced && ThemeGrid.Bounds.Width > 0;
        PositionThumb(ThemeGrid, ThemeThumb, active, animate);
        if (ThemeGrid.Bounds.Width > 0) _themeThumbPlaced = true;
    }

    void RenderUpdateButton(UiState s)
    {
        GearDot.IsVisible = s.Updates.Available;
        _updSpinTransform = null;
        if (s.Updates.Busy)
        {
            UpdBtn.Classes.Clear();
            UpdBtn.Classes.Add("dvBtn");
            UpdBtn.Width = double.NaN;
            UpdBtn.Padding = new Thickness(12, 0);
            UpdBtn.IsEnabled = false;
            var ic = Icons.Make("refresh", 17, 1.9, "TextBrush");
            _updSpinTransform = new RotateTransform(0);
            ic.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
            ic.RenderTransform = _updSpinTransform;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(ic);
            sp.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(s.Updates.Text) ? "Проверяю…" : s.Updates.Text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 });
            UpdBtn.Content = sp;
            ToolTip.SetTip(UpdBtn, s.Updates.Text);
        }
        else if (s.Updates.Available)
        {
            UpdBtn.Classes.Clear();
            UpdBtn.Classes.Add("dvBtn");
            UpdBtn.Classes.Add("acc");
            UpdBtn.Width = double.NaN;
            UpdBtn.Padding = new Thickness(12, 0);
            UpdBtn.IsEnabled = true;
            var lbl = (!string.IsNullOrEmpty(s.Updates.Version) && s.Updates.Version != s.Version)
                ? "Обновить до " + s.Updates.Version : "Обновить";
            UpdBtn.Content = IconLabel("down", lbl, 17, "AccTextBrush");
            ToolTip.SetTip(UpdBtn, s.Updates.Text + " — нажмите, чтобы установить и перезапустить");
        }
        else
        {
            UpdBtn.Classes.Clear();
            UpdBtn.Classes.Add("dvBtn");
            UpdBtn.Classes.Add("icon");
            UpdBtn.Width = 38;
            UpdBtn.Padding = new Thickness(0);
            UpdBtn.IsEnabled = true;
            UpdBtn.Content = Icons.Make("refresh", 18, 1.9, "TextBrush");
            ToolTip.SetTip(UpdBtn, $"Проверить обновления (сейчас {s.Version})");
        }
    }

    void SetToggle(Border track, Ellipse knob, bool on)
    {
        track.Background = Res(on ? "AccFillBrush" : "ToggleOffBrush");
        if (on) knob.Classes.Add("on");
        else knob.Classes.Remove("on");
    }

    static string FormatGroupMeta(UiGroup g)
    {
        var okServers = g.All.Where(x => x.Ms is > 0).ToList();
        bool hasAnyPing = g.All.Any(x => x.Ms is not null);
        if (!hasAnyPing) return g.Subline;

        var parts = new List<string> { $"{okServers.Count}/{g.All.Count} онлайн" };
        var bar = g.Subline.IndexOf(" · ", StringComparison.Ordinal);
        if (bar >= 0)
        {
            var extra = g.Subline[(bar + 3)..].Trim();
            if (extra.Length > 0) parts.Add(extra);
        }
        if (okServers.Count > 0)
        {
            long minMs = okServers.Min(x => x.Ms!.Value);
            parts.Add($"мин. {minMs} мс");
        }
        return string.Join(" · ", parts);
    }

    void RenderGroups(UiState s)
    {
        ListPanel.Children.Clear();
        _rowsFlat.Clear();

        var q = (SearchBox.Text ?? "").Trim().ToLowerInvariant();
        int renderedGroups = 0;

        foreach (var g in s.Groups)
        {
            var list = q.Length > 0
                ? g.All.Where(x => (x.Name + " " + x.Desc + " " + g.Title).ToLowerInvariant().Contains(q)).ToList()
                : g.All;
            if (q.Length > 0 && list.Count == 0) continue;
            renderedGroups++;

            bool open = q.Length > 0 || !g.Collapsed;
            var card = new Border
            {
                CornerRadius = new CornerRadius(22),
                Background = Res("PanelBrush"),
                BorderBrush = Res("Line2Brush"),
                BorderThickness = new Thickness(1),
                BoxShadow = ResShadow("CardShadow"),
            };
            var innerPanel = new Panel();
            innerPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(21),
                Background = Res("PanelSheenBrush"),
                IsHitTestVisible = false,
            });
            innerPanel.Children.Add(new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(20, 0, 20, 0),
                Background = Res("RimTopBrush"),
                Opacity = 0.85,
                IsHitTestVisible = false,
            });
            var groupStack = new StackPanel { Margin = new Thickness(8), Spacing = 0 };

            // Заголовок группы (Вариант C: «Тихий люкс», без вложенных рамок)
            var gid = g.Id;
            var hdrOuter = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto") };

            var hdrInfoGrid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,12,*") };
            var av = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(11),
                Background = Res("TileBrush"),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Panel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = string.IsNullOrEmpty(g.Title) ? "?" : g.Title[..1].ToUpperInvariant(),
                            FontSize = 14,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = Res("TextBrush"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new Border
                        {
                            Width = 5,
                            Height = 5,
                            CornerRadius = new CornerRadius(2.5),
                            Background = Res("AccBrush"),
                            BoxShadow = ResShadow("DotGlowAcc"),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 4, 4),
                        }
                    }
                }
            };
            Grid.SetColumn(av, 0);
            hdrInfoGrid.Children.Add(av);

            var gt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            titleRow.Children.Add(new TextBlock
            {
                Text = g.Title,
                FontSize = 14.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = Res("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = Res("TileBrush"),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = g.All.Count.ToString(),
                    FontSize = 11,
                    FontWeight = FontWeight.Medium,
                    FontFeatures = TnumFeatures,
                    Foreground = Res("MutedBrush"),
                    LineHeight = 16,
                }
            });
            gt.Children.Add(titleRow);

            var metaText = g.Pinging ? "Проверяю задержку…" : FormatGroupMeta(g);
            var metaTb = new TextBlock
            {
                Text = metaText,
                FontSize = 12,
                FontWeight = g.Pinging ? FontWeight.Medium : FontWeight.Normal,
                FontFeatures = TnumFeatures,
                Foreground = Res(g.Pinging ? "AccTextBrush" : "MutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (!g.Pinging && !string.IsNullOrEmpty(g.PingMore))
            {
                ToolTip.SetTip(metaTb, g.PingMore);
                metaTb.PointerPressed += (_, e) => { e.Handled = true; Toast(g.PingMore); };
            }
            gt.Children.Add(metaTb);
            Grid.SetColumn(gt, 2);
            hdrInfoGrid.Children.Add(gt);

            var hdrBtn = new Button { Content = hdrInfoGrid };
            hdrBtn.Classes.Add("groupHeaderBtn");
            hdrBtn.Click += (_, _) => _app.Command("toggleGroup", new JsonObject { ["id"] = gid });
            Grid.SetColumn(hdrBtn, 0);
            hdrOuter.Children.Add(hdrBtn);

            // Единая матовая капсула [спидометр | ⋯ | ⌄]
            var pillRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pingBtn = new Button { Content = Icons.Make("gauge", 15, 1.8, g.Pinging ? "AccTextBrush" : "MutedBrush") };
            pingBtn.Classes.Add("hdrPillBtn");
            ToolTip.SetTip(pingBtn, $"Проверить задержку только группы «{g.Title}»");
            pingBtn.Click += (_, _) => _app.Command("pingGroup", new JsonObject { ["id"] = gid });
            pillRow.Children.Add(pingBtn);

            pillRow.Children.Add(new Border { Width = 1, Height = 16, Background = Res("LineBrush"), VerticalAlignment = VerticalAlignment.Center });

            var dotsBtn = new Button { Content = Icons.Make("dots", 15, 1.8, "MutedBrush", fillDots: true) };
            dotsBtn.Classes.Add("hdrPillBtn");
            ToolTip.SetTip(dotsBtn, "Действия с группой");
            dotsBtn.Click += (_, _) => ShowGroupMenu(dotsBtn, g);
            pillRow.Children.Add(dotsBtn);

            pillRow.Children.Add(new Border { Width = 1, Height = 16, Background = Res("LineBrush"), VerticalAlignment = VerticalAlignment.Center });

            var chevIcon = Icons.Make("chev", 15, 1.85, "MutedBrush");
            if (open)
            {
                chevIcon.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
                chevIcon.RenderTransform = new RotateTransform(90);
            }
            var chevBtn = new Button { Content = chevIcon };
            chevBtn.Classes.Add("hdrPillBtn");
            ToolTip.SetTip(chevBtn, open ? "Свернуть группу" : "Развернуть группу");
            chevBtn.Click += (_, _) => _app.Command("toggleGroup", new JsonObject { ["id"] = gid });
            pillRow.Children.Add(chevBtn);

            var hdrPill = new Border
            {
                Margin = new Thickness(8, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = pillRow,
            };
            hdrPill.Classes.Add("hdrPillGroup");
            Grid.SetColumn(hdrPill, 1);
            hdrOuter.Children.Add(hdrPill);

            groupStack.Children.Add(hdrOuter);

            if (open)
            {
                groupStack.Children.Add(new Border
                {
                    Height = 1,
                    Background = Res("LineSoftBrush"),
                    Margin = new Thickness(10, 2, 10, 6),
                });

                var rowsPanel = new StackPanel { Spacing = 4, Margin = new Thickness(2, 0, 2, 2) };
                foreach (var srv in list)
                {
                    bool isActive = srv.Sel || srv.Connected;
                    var rowGrid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("26,12,*,Auto,Auto") };
                    var flag = new FlagBadge(srv.Flag, 20, 14);
                    Grid.SetColumn(flag, 0);
                    rowGrid.Children.Add(flag);

                    var sn = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                    sn.Children.Add(new TextBlock
                    {
                        Text = srv.Name,
                        FontSize = 14,
                        FontWeight = isActive ? FontWeight.SemiBold : FontWeight.Medium,
                        Foreground = Res("TextBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                    sn.Children.Add(new TextBlock
                    {
                        Text = srv.Desc,
                        FontSize = 12,
                        Foreground = Res("MutedBrush"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                    Grid.SetColumn(sn, 2);
                    rowGrid.Children.Add(sn);

                    if (srv.Connected)
                    {
                        var connStack = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 12,
                            Margin = new Thickness(0, 0, 12, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        connStack.Children.Add(new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new Border
                                {
                                    Width = 6,
                                    Height = 6,
                                    CornerRadius = new CornerRadius(3),
                                    Background = Res("AccBrush"),
                                    BoxShadow = ResShadow("DotGlowAcc"),
                                    VerticalAlignment = VerticalAlignment.Center,
                                },
                                new TextBlock
                                {
                                    Text = "Подключён",
                                    FontSize = 11.5,
                                    FontWeight = FontWeight.Medium,
                                    Foreground = Res("TextSoftBrush"),
                                    VerticalAlignment = VerticalAlignment.Center,
                                }
                            }
                        });
                        connStack.Children.Add(new Border
                        {
                            Width = 1,
                            Height = 22,
                            Background = Res("LineBrush"),
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                        Grid.SetColumn(connStack, 3);
                        rowGrid.Children.Add(connStack);
                    }

                    bool old = srv.Age is > 30;
                    string numText = srv.Ms is null ? "—" : srv.Ms < 0 ? "Нет" : srv.Ms.ToString()!;
                    bool hasMs = srv.Ms is > 0;
                    string dotBrushKey = srv.Ms is null ? "DimBrush"
                        : srv.Ms < 0 ? "ErrBrush"
                        : srv.Ms < 300 ? "AccBrush"
                        : srv.Ms < 800 ? "WarnBrush" : "ErrBrush";
                    string? dotGlowKey = srv.Ms is null ? null
                        : srv.Ms < 0 ? "DotGlowErr"
                        : srv.Ms < 300 ? "DotGlowAcc"
                        : srv.Ms < 800 ? "DotGlowWarn" : "DotGlowErr";

                    var pingNumStack = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 2.5,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    pingNumStack.Children.Add(new TextBlock
                    {
                        Text = numText,
                        FontSize = hasMs ? 16 : 13,
                        FontWeight = hasMs ? FontWeight.SemiBold : FontWeight.Medium,
                        FontFeatures = TnumFeatures,
                        Foreground = Res(isActive && hasMs ? "TextBrush" : hasMs ? "TextSoftBrush" : "MutedBrush"),
                        VerticalAlignment = VerticalAlignment.Bottom,
                        LineHeight = 18,
                    });
                    if (hasMs)
                    {
                        pingNumStack.Children.Add(new TextBlock
                        {
                            Text = "мс",
                            FontSize = 10.5,
                            FontWeight = FontWeight.Medium,
                            Foreground = Res("DimBrush"),
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 0, 1.5),
                        });
                    }

                    var pingDot = new Border
                    {
                        Width = 6,
                        Height = 6,
                        CornerRadius = new CornerRadius(3),
                        Background = Res(dotBrushKey),
                        Opacity = isActive || srv.Ms is null ? (srv.Ms is null ? 0.7 : 1.0) : 0.85,
                        BoxShadow = isActive && dotGlowKey is not null ? ResShadow(dotGlowKey) : default,
                        VerticalAlignment = VerticalAlignment.Center,
                    };

                    var pingBlock = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 7,
                        MinWidth = 74,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        Opacity = old ? 0.55 : 1.0,
                    };
                    pingBlock.Children.Add(pingNumStack);
                    pingBlock.Children.Add(pingDot);
                    ToolTip.SetTip(pingBlock, srv.Ms is null
                        ? "Задержку этого сервера ещё не проверяли"
                        : $"Последняя проверка сервера: {(srv.Age is < 1 ? "только что" : $"{srv.Age} мин назад")}");
                    Grid.SetColumn(pingBlock, 4);
                    rowGrid.Children.Add(pingBlock);

                    var btn = new Button { Content = rowGrid };
                    btn.Classes.Add("srvRow");
                    if (isActive) btn.Classes.Add("sel");
                    int idx = _rowsFlat.Count;
                    if (idx == _focusIdx) btn.Classes.Add("focus");
                    _rowsFlat.Add((srv.Link, g.Id, btn));

                    var link = srv.Link;
                    btn.Click += (_, _) => { _focusIdx = idx; _app.Command("select", new JsonObject { ["link"] = link }); };
                    btn.DoubleTapped += (_, _) => ConnectTo(idx);
                    btn.PointerPressed += (_, e) =>
                    {
                        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
                        {
                            e.Handled = true;
                            ShowServerMenu(btn, e.GetPosition(RootPanel), g, srv, idx);
                        }
                    };
                    rowsPanel.Children.Add(btn);
                }
                groupStack.Children.Add(rowsPanel);
            }

            innerPanel.Children.Add(groupStack);
            card.Child = innerPanel;
            ListPanel.Children.Add(card);
        }

        if (renderedGroups == 0)
        {
            if (q.Length > 0)
            {
                ListPanel.Children.Add(new TextBlock
                {
                    Text = "Ничего не найдено.\nПроверьте написание или очистите поиск (Esc).",
                    Foreground = Res("MutedBrush"),
                    FontSize = 13.5,
                    LineHeight = 22,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(20, 36),
                });
            }
            else
            {
                ListPanel.Children.Add(BuildOnboarding());
            }
        }
    }

    Control BuildOnboarding()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(20),
            Background = Res("PanelBrush"),
            BorderBrush = Res("Line2Brush"),
            BorderThickness = new Thickness(1),
            BoxShadow = ResShadow("CardShadow"),
            Padding = new Thickness(22, 26),
        };
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12, MaxWidth = 420 };
        sp.Children.Add(new Border
        {
            Width = 58, Height = 58, CornerRadius = new CornerRadius(18),
            Background = Res("AccBgBrush"), BorderBrush = Res("AccBorderBrush"), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = Icons.Make("shield", 28, 1.9, "AccTextBrush"),
        });
        sp.Children.Add(new TextBlock
        {
            Text = "Подключите любой VPN за 10 секунд",
            FontSize = 18, FontWeight = FontWeight.SemiBold,
            Foreground = Res("TextBrush"), HorizontalAlignment = HorizontalAlignment.Center,
        });
        sp.Children.Add(new TextBlock
        {
            Text = "Никаких аккаунтов и привязки к чужим серверам. Добавьте ссылку, подписку или готовый файл.",
            FontSize = 13, LineHeight = 20, Foreground = Res("MutedBrush"),
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        });
        var acts = new StackPanel { Spacing = 8, Width = 340, Margin = new Thickness(0, 4, 0, 0) };
        var bClip = new Button { Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch, Content = IconLabel("clip", "Вставить из буфера", 18, "AccTextBrush") };
        bClip.Classes.Add("dvBtn"); bClip.Classes.Add("acc");
        bClip.Click += (_, _) => _app.Command("addClipboard");
        var bSub = new Button { Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch, Content = IconLabel("link", "Добавить подписку", 18, "TextBrush") };
        bSub.Classes.Add("dvBtn");
        bSub.Click += (_, _) => Ask("Ссылка подписки", "", "https://…", v => _app.Command("addSub", new JsonObject { ["url"] = v }));
        var bFile = new Button { Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch, Content = IconLabel("file", "Импорт файла (YAML / JSON)", 18, "TextBrush") };
        bFile.Classes.Add("dvBtn");
        bFile.Click += (_, _) => _app.Command("importFile");
        acts.Children.Add(bClip); acts.Children.Add(bSub); acts.Children.Add(bFile);
        sp.Children.Add(acts);
        sp.Children.Add(new TextBlock
        {
            Text = "VLESS · VMess · Trojan · SS · Clash/Mihomo YAML · Xray JSON",
            FontSize = 11.5, Foreground = Res("DimBrush"),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
        });
        card.Child = sp;
        return card;
    }

    void ConnectTo(int idx)
    {
        if (idx < 0 || idx >= _rowsFlat.Count) return;
        _focusIdx = idx;
        var link = _rowsFlat[idx].Link;
        _app.Command("select", new JsonObject { ["link"] = link });
        if (_state?.State is not ("On" or "Connecting"))
            DispatcherTimer.RunOnce(() => _app.Command("toggle"), TimeSpan.FromMilliseconds(150));
    }

    // ==================== Меню и диалоги ====================

    void ShowMenu(List<(string Text, bool Danger, bool Disabled, bool Sep, Action? OnClick)> items, Point anchor)
    {
        CloseAll();
        MenuItems.Children.Clear();
        foreach (var it in items)
        {
            if (it.Sep)
            {
                MenuItems.Children.Add(new Border { Height = 1, Background = Res("LineBrush"), Margin = new Thickness(4, 5) });
            }
            else if (it.Disabled)
            {
                MenuItems.Children.Add(new TextBlock { Text = it.Text, FontSize = 12, Foreground = Res("DimBrush"), Padding = new Thickness(12, 7) });
            }
            else
            {
                var b = new Button { Content = it.Text };
                b.Classes.Add("menuItem");
                if (it.Danger) b.Classes.Add("danger");
                var act = it.OnClick;
                b.Click += (_, _) => { CloseAll(); act?.Invoke(); };
                MenuItems.Children.Add(b);
            }
        }
        MenuPopup.Measure(new Size(340, 600));
        double mw = Math.Max(230, MenuPopup.DesiredSize.Width);
        double mh = MenuPopup.DesiredSize.Height;
        double x = Math.Max(8, Math.Min(anchor.X, RootPanel.Bounds.Width - mw - 8));
        double y = Math.Max(8, Math.Min(anchor.Y, RootPanel.Bounds.Height - mh - 8));
        MenuPopup.Margin = new Thickness(x, y, 0, 0);
        _overlayGen++;
        Veil.Background = Res("VeilLightBrush");
        Veil.IsHitTestVisible = true;
        Veil.IsVisible = true;
        Veil.Classes.Add("open");
        MenuPopup.IsVisible = true;
    }

    void OnGearClick(object? sender, RoutedEventArgs e)
    {
        if (_state is null) return;
        var pt = GearBtn.TranslatePoint(new Point(GearBtn.Bounds.Width - 230, GearBtn.Bounds.Height + 6), RootPanel) ?? new Point(700, 56);
        var items = new List<(string, bool, bool, bool, Action?)>
        {
            (_state.Updates.Available
                ? "Обновить сейчас" + (!string.IsNullOrEmpty(_state.Updates.Version) ? $" ({_state.Updates.Version})" : "")
                : "Проверить обновления",
             false, false, false,
             () => _app.Command(_state.Updates.Available ? "installUpdate" : "checkUpdateNotify")),
            ("Настройки", false, false, false, () => OpenDlg("settings")),
            ("Статистика", false, false, false, () => OpenDlg("stats")),
            ("Журнал подключения", false, false, false, () => { OpenDlg("log"); _app.Command("getLog"); }),
            ("О программе", false, false, false, () => OpenDlg("about")),
            ("", false, false, true, null),
            ("Выйти (VPN выключится)", true, false, false, () => _app.Command("quit")),
        };
        ShowMenu(items, pt);
    }

    void ShowGroupMenu(Control el, UiGroup g)
    {
        if (_state is null) return;
        int idx = _state.Groups.IndexOf(g);
        var items = new List<(string, bool, bool, bool, Action?)>
        {
            ("Проверить задержку группы", false, false, false, () => _app.Command("pingGroup", new JsonObject { ["id"] = g.Id })),
        };
        if (g.IsSub)
        {
            items.Add(("Обновить подписку", false, false, false, () => _app.Command("subRefresh", new JsonObject { ["id"] = g.Id })));
            items.Add(("Переименовать…", false, false, false, () => Ask("Название подписки", g.Title, "", v => _app.Command("subRename", new JsonObject { ["id"] = g.Id, ["name"] = v }))));
        }
        if (idx > 0)
            items.Add(("Поднять группу выше", false, false, false, () => _app.Command("groupMove", new JsonObject { ["id"] = g.Id, ["dir"] = -1 })));
        if (idx < _state.Groups.Count - 1)
            items.Add(("Опустить ниже", false, false, false, () => _app.Command("groupMove", new JsonObject { ["id"] = g.Id, ["dir"] = 1 })));
        if (g.IsSub)
        {
            items.Add(("", false, false, true, null));
            items.Add(("Удалить подписку", true, false, false, () => Confirm("Удалить подписку", $"Удалить подписку «{g.Title}»? Пропадут все её серверы.", () => _app.Command("subDelete", new JsonObject { ["id"] = g.Id }))));
            items.Add(($"Обновлена {g.Updated}", false, true, false, null));
        }
        var pt = el.TranslatePoint(new Point(el.Bounds.Width - 230, el.Bounds.Height + 4), RootPanel) ?? new Point(600, 140);
        ShowMenu(items, pt);
    }

    void ShowServerMenu(Control el, Point pos, UiGroup g, UiServer srv, int flatIdx)
    {
        int j = g.All.IndexOf(srv);
        var items = new List<(string, bool, bool, bool, Action?)>
        {
            ("Подключиться", false, false, false, () => ConnectTo(flatIdx)),
        };
        if (g.Id == "own")
        {
            items.Add(("Переименовать…", false, false, false, () => Ask("Название сервера", srv.FullName, "Например: 🇳🇱 Fornex", v => _app.Command("rename", new JsonObject { ["link"] = srv.Link, ["name"] = v }))));
            if (j > 0) items.Add(("Выше", false, false, false, () => _app.Command("srvMove", new JsonObject { ["link"] = srv.Link, ["dir"] = -1 })));
            if (j < g.All.Count - 1) items.Add(("Ниже", false, false, false, () => _app.Command("srvMove", new JsonObject { ["link"] = srv.Link, ["dir"] = 1 })));
        }
        items.Add(("Скопировать ссылку", false, false, false, () => _app.Command("copy", new JsonObject { ["link"] = srv.Link })));
        if (g.Id == "own")
        {
            items.Add(("", false, false, true, null));
            items.Add(("Удалить", true, false, false, () => Confirm("Удалить сервер", $"Удалить «{srv.FullName}»?", () => _app.Command("delete", new JsonObject { ["link"] = srv.Link }))));
        }
        ShowMenu(items, pos);
    }

    Border[] AllDialogs => [DlgAdd, DlgAsk, DlgConfirm, DlgSettings, DlgStats, DlgLog, DlgAbout, DlgRoute];

    void OpenDlg(string id)
    {
        _overlayGen++;
        _openDlg = id;
        MenuPopup.IsVisible = false;
        Border? dlg = id switch
        {
            "add" => DlgAdd,
            "ask" => DlgAsk,
            "confirm" => DlgConfirm,
            "settings" => DlgSettings,
            "stats" => DlgStats,
            "log" => DlgLog,
            "about" => DlgAbout,
            "route" => DlgRoute,
            _ => null,
        };
        foreach (var d in AllDialogs)
        {
            if (d != dlg)
            {
                d.Classes.Remove("open");
                d.IsVisible = false;
            }
        }
        Veil.Background = Res("VeilBrush");
        Veil.IsHitTestVisible = true;
        Veil.IsVisible = true;
        if (dlg is not null) dlg.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            Veil.Classes.Add("open");
            dlg?.Classes.Add("open");
        }, DispatcherPriority.Render);
    }

    void Ask(string title, string value, string watermark, Action<string> cb)
    {
        AskTitle.Text = title;
        AskInput.Text = value;
        AskInput.Watermark = watermark;
        _askCb = cb;
        OpenDlg("ask");
        Dispatcher.UIThread.Post(() =>
        {
            AskInput.Focus();
            AskInput.SelectAll();
        });
    }

    void Confirm(string title, string body, Action onConfirm)
    {
        ConfirmTitle.Text = title;
        ConfirmBody.Text = body;
        _confirmCb = onConfirm;
        OpenDlg("confirm");
    }

    void ShowRouteInfoDialog()
    {
        if (_state is null) return;
        RouteInfoBody.Text = RouteMoreText(_state.Mode, _state.State == "On" && _state.Test);
        OpenDlg("route");
    }

    void CloseAll()
    {
        int gen = ++_overlayGen;
        _openDlg = null;
        MenuPopup.IsVisible = false;
        Veil.IsHitTestVisible = false;
        Veil.Classes.Remove("open");
        foreach (var d in AllDialogs)
            d.Classes.Remove("open");
        DispatcherTimer.RunOnce(() =>
        {
            if (gen != _overlayGen) return;
            Veil.IsVisible = false;
            foreach (var d in AllDialogs)
                d.IsVisible = false;
        }, TimeSpan.FromMilliseconds(220));
    }

    // ==================== Обработчики событий UI ====================

    void OnWinMin(object? s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnWinZoom(object? s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void OnWinClose(object? s, RoutedEventArgs e) => Hide();

    void OnUpdClick(object? s, RoutedEventArgs e)
    {
        if (_state?.Updates.Busy == true) return;
        _app.Command(_state?.Updates.Available == true ? "installUpdate" : "checkUpdateNotify");
    }

    void OnAddBtnClick(object? s, RoutedEventArgs e) => OpenDlg("add");
    void OnToggleClick(object? s, RoutedEventArgs e) => _app.Command("toggle");
    void OnCheckClick(object? s, RoutedEventArgs e) => _app.Command("check");
    void OnSpeedClick(object? s, RoutedEventArgs e) => _app.Command("speed");
    void OnPingAllClick(object? s, RoutedEventArgs e) => _app.Command("pingAll");
    void OnRouteInfoClick(object? s, RoutedEventArgs e) => ShowRouteInfoDialog();
    void OnToggleProxyNote(object? s, RoutedEventArgs e) { _proxyNoteOpen = !_proxyNoteOpen; ProxyNoteBody.IsVisible = _proxyNoteOpen; }

    void OnSearchChanged(object? s, TextChangedEventArgs e)
    {
        _focusIdx = -1;
        if (_state is not null) RenderGroups(_state);
    }

    void OnVeilPressed(object? s, PointerPressedEventArgs e) => CloseAll();
    void OnCloseAll(object? s, RoutedEventArgs e) => CloseAll();

    void OnAddClipboardClick(object? s, RoutedEventArgs e) { CloseAll(); _app.Command("addClipboard"); }
    void OnAddSubDialogClick(object? s, RoutedEventArgs e) => Ask("Ссылка подписки", "", "https://…", v => _app.Command("addSub", new JsonObject { ["url"] = v }));
    void OnImportFileClick(object? s, RoutedEventArgs e) { CloseAll(); _app.Command("importFile"); }

    void OnAskOk(object? s, RoutedEventArgs e)
    {
        var val = (AskInput.Text ?? "").Trim();
        var cb = _askCb;
        _askCb = null;
        CloseAll();
        if (!string.IsNullOrEmpty(val)) cb?.Invoke(val);
    }

    void OnAskKeyDown(object? s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; OnAskOk(s, e); }
    }

    void OnConfirmOk(object? s, RoutedEventArgs e)
    {
        var cb = _confirmCb;
        _confirmCb = null;
        CloseAll();
        cb?.Invoke();
    }

    void OnBlockIpv6Click(object? s, RoutedEventArgs e) => _app.Command("blockIpv6");
    void OnKillSwitchClick(object? s, RoutedEventArgs e) => _app.Command("killSwitch");
    void OnAutostartClick(object? s, RoutedEventArgs e) => _app.Command("autostart");
    void OnAutoUpdatesClick(object? s, RoutedEventArgs e) => _app.Command("autoUpdates");
    void OnOtaCheckClick(object? s, RoutedEventArgs e) => _app.Command("checkUpdate");
    void OnOtaInstallClick(object? s, RoutedEventArgs e) => _app.Command("installUpdate");
    void OnUpdateGeoClick(object? s, RoutedEventArgs e) => _app.Command("updateGeo");
    void OnOpenFolderClick(object? s, RoutedEventArgs e) => _app.Command("folder");
    void OnLogRefreshClick(object? s, RoutedEventArgs e) => _app.Command("getLog");

    // ==================== Горячие клавиши ====================

    void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        bool busy = _openDlg is not null || MenuPopup.IsVisible;
        if (e.Key == Key.Escape)
        {
            if (busy) { CloseAll(); e.Handled = true; }
            else if (!string.IsNullOrEmpty(SearchBox.Text)) { SearchBox.Text = ""; e.Handled = true; }
            return;
        }
        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            if (!busy) SearchBox.Focus();
            return;
        }
        if (busy) return;

        bool typing = FocusManager?.GetFocusedElement() is TextBox;
        if (e.Key is Key.Down or Key.Up)
        {
            e.Handled = true;
            if (_rowsFlat.Count == 0) return;
            _focusIdx = _focusIdx < 0
                ? (e.Key == Key.Down ? 0 : _rowsFlat.Count - 1)
                : Math.Clamp(_focusIdx + (e.Key == Key.Down ? 1 : -1), 0, _rowsFlat.Count - 1);
            for (int i = 0; i < _rowsFlat.Count; i++)
            {
                if (i == _focusIdx) _rowsFlat[i].Btn.Classes.Add("focus");
                else _rowsFlat[i].Btn.Classes.Remove("focus");
            }
            _rowsFlat[_focusIdx].Btn.BringIntoView();
        }
        else if (e.Key == Key.Enter && _focusIdx >= 0 && (typing || FocusManager?.GetFocusedElement() is null or Window))
        {
            e.Handled = true;
            ConnectTo(_focusIdx);
        }
        else if (e.Key == Key.Space && !typing)
        {
            e.Handled = true;
            _app.Command("toggle");
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_app.IsQuitting)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    public void ShutdownCleanly()
    {
        _tickTimer.Stop();
        _animTimer.Stop();
        _toastTimer.Stop();
        Close();
    }
}
