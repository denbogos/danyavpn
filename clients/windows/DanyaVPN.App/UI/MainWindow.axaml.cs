using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Microsoft.Win32;

namespace DanyaVPN.UI;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);

    const int WM_NCLBUTTONDOWN = 0x00A1;
    const int HTCAPTION = 0x0002;
    const uint SPI_GETCLIENTAREAANIMATION = 0x1042;

    static readonly SplineEasing SmoothEase = new(0.22, 1.0, 0.36, 1.0);
    static readonly CubicEaseOut FastEase = new();

    readonly TrayApp _app;
    readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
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
    bool _animationsEnabled = true;
    string? _prevVpnState;
    string? _lastSelectedLink;

    bool CanAnimate => _animationsEnabled && IsVisible && WindowState != WindowState.Minimized;

    // Спиннеры, однократная волна подключения и блик скорости
    RotateTransform? _updSpinTransform;
    RotateTransform? _pwSpinTransform;
    ScaleTransform? _haloScale;
    ScaleTransform? _wave1Scale;
    bool _rippleActive;
    double _rippleStart = -1;
    const double RippleDurationSec = 0.75;

    // Стабильные кнопки сегментов (чтобы работали скользящие пилюли)
    readonly List<(string Key, Button Btn)> _modeBtns = [];
    readonly List<(string Key, Button Btn)> _themeBtns = [];
    int _activeModeIdx;
    int _activeThemeIdx;
    bool _modeThumbPlaced;
    bool _themeThumbPlaced;

    long _lastLatTarget = -1;
    TextBlock? _latValTb, _latUnitTb, _downValTb, _downUnitTb, _upValTb, _upUnitTb;
    readonly List<ServerRowView> _pulseRows = [];
    Border _downLight = null!, _upLight = null!;
    bool _latBusy;
    // Кэшированные группы и строки серверов для инкрементального обновления без пересоздания
    sealed class ServerRowView
    {
        public required Button Btn { get; init; }
        public required FlagBadge Flag { get; init; }
        public required TextBlock NameTb { get; init; }
        public required TextBlock DescTb { get; init; }
        public required StackPanel ConnPanel { get; init; }
        public required TextBlock PingTb { get; init; }
        public required Border[] Bars { get; init; }
        public required UiServer LatestServer { get; set; }
        public required UiGroup LatestGroup { get; set; }
        public int FlatIdx { get; set; }
        public int FlagPopGen { get; set; }
    }

    sealed class GroupView
    {
        public required Border Card { get; init; }
        public required TextBlock TitleTb { get; init; }
        public required TextBlock CountTb { get; init; }
        public required TextBlock MetaTb { get; init; }
        public required Button DotsBtn { get; init; }
        public required Button ChevBtn { get; init; }
        public required Control ChevIcon { get; init; }
        public required Border BodyClip { get; init; }
        public required StackPanel BodyInner { get; init; }
        public required Border ActiveGlider { get; init; }
        public required StackPanel RowsPanel { get; init; }
        public Dictionary<string, ServerRowView> Rows { get; } = new(StringComparer.Ordinal);
        public bool IsOpen { get; set; }
        public int AnimGen { get; set; }
        public bool GliderPlaced { get; set; }
        public bool GliderPendingLayout { get; set; }
        public required UiGroup LatestGroup { get; set; }
    }

    readonly Dictionary<string, GroupView> _groupViews = new(StringComparer.Ordinal);
    Control? _emptyStateControl;
    bool? _emptyStateIsSearch;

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

        RefreshSystemAnimationPreference();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        TrySetWindowIcon();
        SetupStaticIcons();
        SetupAnimations();
        SetupSmartTiles();

        TopBar.PointerPressed += OnTopBarPointerPressed;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        _stars.Tick += (_,_) => PositionStars();
        InitAtlas();
        LensGlint.Opacity=.7;
        PwBtn.PointerEntered+=(_,_)=>{
            if(!CanAnimate || !_app.Settings.OrbitMotion || !_app.Settings.GlowEnabled)return;
            LensGlint.Transitions ??= new Transitions { new DoubleTransition {
                Property=OpacityProperty, Duration=TimeSpan.FromMilliseconds(160), Easing=new CubicEaseOut()
            }};
            LensGlint.Opacity=1;
        };
        PwBtn.PointerMoved += (_,e) => {
            if (!GlassLens.IsVisible || !CanAnimate || !_app.Settings.OrbitMotion || !_app.Settings.GlowEnabled) return;
            var p=e.GetPosition(PwBtn);
            Canvas.SetLeft(LensGlint, 13 + Math.Clamp((p.X-46)/7,-6,6));
            Canvas.SetTop(LensGlint, 7 + Math.Clamp((p.Y-46)/14,-3,3));
        };
        PwBtn.PointerExited += (_,_) => { LensGlint.Opacity=.7; Canvas.SetLeft(LensGlint,13); Canvas.SetTop(LensGlint,7); };
        _tickTimer.Tick += (_, _) => {
            if (_app.Vpn.TestSocksPort > 0 && _state is { Test: false }) return;
            PushTick(_app.TickForUi());
            Sample();
        };
        _animTimer.Tick += OnAnimTick;
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToast();
        };

        ModesGrid.SizeChanged += (_, _) => PositionThumb(ModesGrid, ModeThumb, _activeModeIdx, animate: false);
        ThemeGrid.SizeChanged += (_, _) => PositionThumb(ThemeGrid, ThemeThumb, _activeThemeIdx, animate: false);
        ModeThumb.Transitions = [new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = SmoothEase }];
        ThemeThumb.Transitions = [new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = SmoothEase }];

        WindowState prevWindowState = WindowState;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                UpdateZoomIcon();
                RootPanel.Margin = WindowState == WindowState.Maximized ? OffScreenMargin : new Thickness(0);
                if (WindowState == WindowState.Minimized)
                {
                    _tickTimer.Stop();
                _stars.Stop();
                    StopDecorativeAnimations();
                }
                else if (prevWindowState == WindowState.Minimized && IsVisible)
                {
                    _tickTimer.Start();
                SyncOrbit();
                    UpdateAnimTimer();
                    PlayWindowEntrance();
                }
                prevWindowState = WindowState;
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
                    Push(_app.StateForUi());
                    UpdateAnimTimer();
                    PlayWindowEntrance();
                    _app.OnWindowShown();
                }
                else
                {
                    _tickTimer.Stop();
                _stars.Stop();
                    StopDecorativeAnimations();
                }
            }
        };

        Opened += async (_, _) =>
        {
            ApplyTheme();
            UpdateZoomIcon();
            Push(_app.StateForUi());
            PlayWindowEntrance();
            if (!_initialShotTaken && !string.IsNullOrEmpty(ShotPath))
            {
                _initialShotTaken = true;
                await Shot(ShotPath);
            }
        };
    }

    void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
            Dispatcher.UIThread.Post(RefreshSystemAnimationPreference);
    }

    void RefreshSystemAnimationPreference()
    {
        try
        {
            _animationsEnabled = !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out var enabled, 0) || enabled;
        }
        catch
        {
            _animationsEnabled = true;
        }
        if (!_animationsEnabled)
            StopDecorativeAnimations();
        UpdateAnimTimer();
    }

    void StopDecorativeAnimations()
    {
        _animTimer.Stop();
        _rippleActive = false;
        _rippleStart = -1;
        PwWave1.Opacity = 0;
        PwWave1.IsVisible = false;
    }

    void PlayWindowEntrance()
    {
        if (!CanAnimate)
        {
            WindowStage.Transitions = null;
            WindowStage.Opacity = 1;
            WindowStage.RenderTransform = TransformOperations.Parse("scale(1)");
            return;
        }
        WindowStage.Transitions = null;
        WindowStage.Opacity = 0;
        WindowStage.RenderTransform = TransformOperations.Parse("scale(0.98)");
        Dispatcher.UIThread.Post(() =>
        {
            WindowStage.Transitions =
            [
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = FastEase },
                new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = SmoothEase },
            ];
            WindowStage.Opacity = 1;
            WindowStage.RenderTransform = TransformOperations.Parse("scale(1)");
        }, DispatcherPriority.Render);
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
        SelectSection(0);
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
        PwWave1.RenderTransform = _wave1Scale;


        _pwSpinTransform = new RotateTransform(0, 54, 54);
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
        bool need = CanAnimate && (
            (_state is { } s && (s.State == "Connecting" || s.Updates.Busy))
            || _rippleActive || ((_pulseRows.Count>0 || _latBusy) && _app.Settings.OrbitMotion));
        if (need && !_animTimer.IsEnabled) _animTimer.Start();
        else if (!need && _animTimer.IsEnabled) _animTimer.Stop();
    }

    void OnAnimTick(object? sender, EventArgs e)
    {
        _animPhase = (_animPhase + 0.016) % 10000.0;
        if (_state is null || !CanAnimate)
        {
            StopDecorativeAnimations();
            return;
        }

        if (_rippleActive && _wave1Scale is not null)
        {
            double elapsed = _animPhase - _rippleStart;
            if (elapsed < 0) elapsed = 0;
            double t = Math.Clamp(elapsed / RippleDurationSec, 0, 1);
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
            double sc = 1.0 + 0.58 * eased;
            _wave1Scale.ScaleX = sc;
            _wave1Scale.ScaleY = sc;
            PwWave1.Opacity = 0.68 * (1.0 - t);
            if (t >= 1.0)
            {
                _rippleActive = false;
                _rippleStart = -1;
                PwWave1.Opacity = 0;
                PwWave1.IsVisible = false;
            }
        }

        if (_app.Settings.OrbitMotion)
        {
            if (_latBusy && _latValTb != null) _latValTb.Opacity=.8+.2*Math.Cos(_animPhase*6);
            double center = 8*(_animPhase%1.25)/1.25-2;
            foreach (var row in _pulseRows)
                for(int i=0;i<5;i++)
                {
                    double t=Math.Max(0,1-Math.Abs(center-i)/1.45);
                    row.Bars[i].Opacity=.25+.75*t*t*(3-2*t);
                }
        }
        if (_state.State == "Connecting" && _pwSpinTransform is not null)
            _pwSpinTransform.Angle = (_animPhase * 380) % 360;

        if (_state.Updates.Busy && _updSpinTransform is not null)
            _updSpinTransform.Angle = (_animPhase * 300) % 360;

        UpdateAnimTimer();
    }

    void OnTopBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var cur = e.Source as Visual;
        while (cur is not null && cur != TopBar)
        {
            if (cur is Button) return;
            cur = cur.GetVisualParent();
        }
        if (cur != TopBar) return;
        // Native title dragging consumes the release, so clear Avalonia's capture first.
        e.Pointer.Capture(null);
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
        {
            ReleaseCapture();
            SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    // ==================== Публичные методы для TrayApp ====================

    public void ApplyTheme()
    {
        var dark = _app.IsDark();
        if (Application.Current is { } app)
            ThemeResources.Apply(app.Resources, dark, _app.Settings.Theme=="amoled");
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
            ThemeResources.Apply(app.Resources, _state.Dark, _state.Theme=="amoled");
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

    static string FormatOwnDisplayName(string name)
    {
        var s = (name ?? "").Trim();
        if (s.StartsWith("DanyaVPN", StringComparison.OrdinalIgnoreCase))
        {
            s = s["DanyaVPN".Length..].TrimStart(' ', '·', '•', '-', '—', '–', ':', '|');
        }
        s = Regex.Replace(s, @"\s*\(резерв\)\s*$", " · резерв", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s{2,}", " ").Trim();
        return s.Length > 0 ? s : (name ?? "").Trim();
    }

    static string DisplayServerName(string groupId, string name) =>
        groupId == "own" || (name ?? "").TrimStart().StartsWith("DanyaVPN", StringComparison.OrdinalIgnoreCase)
            ? FormatOwnDisplayName(name ?? "")
            : (name ?? "");

    void RenderLive(UiState s)
    {
        bool on = s.State == "On", wait = s.State == "Connecting";
        var displayLabel = DisplayServerName(s.Groups.Any(g => g.Id == "own" && g.All.Any(x => x.Connected || x.Sel)) ? "own" : "", s.ServerLabel);
        SubRow.Children.Clear();
        if (on)
        {
            if (!string.IsNullOrEmpty(s.ServerFlag))
                SubRow.Children.Add(new FlagBadge(s.ServerFlag, 15, 10.5));
            SubRow.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(s.Uptime) ? displayLabel : $"{displayLabel} · в сети {s.Uptime}",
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
                Text = customMsg ? s.Message : displayLabel,
                FontSize = 12,
                Foreground = Res("MutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 290,
            });
        }
        else if (s.State=="Error") SubRow.Children.Add(IssueButton(false,s.Message));
        else
        {
            SubRow.Children.Add(new TextBlock
            {
                Text = (!string.IsNullOrEmpty(s.Server) ? "Нажмите, чтобы подключиться" : "Сначала добавьте сервер"),
                FontSize = 12.5,
                Foreground = Res("MutedBrush"),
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
            Sub2Row.Children.Add(new TextBlock { Text = DisplayServerName("", c.Name), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Res("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            Sub2Row.IsVisible = false;
        }

        PlotCard.IsVisible = !s.Test && (on || wait || !string.IsNullOrEmpty(s.ServerLabel));
        TrafficText.IsVisible = true;
        TrafficText.Text = on && !string.IsNullOrEmpty(s.Rx) ? $"За сеанс     ↓ {s.Rx}      ↑ {s.Tx}" : wait ? "Подключение…" : "Нет активного сеанса";
        RenderAtlas(s);

        StatRx.Text = string.IsNullOrEmpty(s.Rx) ? "—" : s.Rx;
        StatTx.Text = string.IsNullOrEmpty(s.Tx) ? "—" : s.Tx;
        StatUp.Text = on ? s.Uptime : "—";
    }

    void Render(UiState s)
    {
        bool on = s.State == "On", wait = s.State == "Connecting";
        bool proxyMode = on && s.Test;

        // Размер кнопки питания (меньше в тестовом прокси-режиме)
        PwWrap.Width = 232;
        PwWrap.Height = proxyMode ? 125 : 140;
        bool recovery=wait || (on && s.Health.State=="Failed");
        Orbit.Opacity = recovery ? .94 : on ? 1 : .2;
        foreach (var ring in Orbit.Children.OfType<Ellipse>().Take(2))
        {
            if(CanAnimate && _app.Settings.OrbitMotion)
                ring.Transitions ??=new Transitions {new BrushTransition { Property=Shape.StrokeProperty,Duration=TimeSpan.FromMilliseconds(260)}};
            else ring.Transitions=null;
            ring.Stroke=Res(recovery?"WarnBrush":"AccBrush");
        }
        StarA.Background=StarB.Background=Res(recovery?"WarnBrush":"AccBrush");
        SyncOrbit();
        double pwSize = proxyMode ? 76 : 92;
        var pwRadius = new CornerRadius(proxyMode ? 38 : 46);
        PwBtnShadow.Width = pwSize;
        PwBtnShadow.Height = pwSize;
        PwBtnShadow.CornerRadius = pwRadius;
        PwBtnShadow.BoxShadow = ResShadow(on && _app.Settings.GlowEnabled ? "PwOnShadow" : "PwShadow");
        PwBtn.Width = pwSize;
        PwBtn.Height = pwSize;
        PwBtn.CornerRadius = pwRadius;
        PwSpinner.Width = PwSpinner.Height = proxyMode ? 92 : 108;
        if (_pwSpinTransform is not null)
        {
            _pwSpinTransform.CenterX = PwSpinner.Width / 2.0;
            _pwSpinTransform.CenterY = PwSpinner.Height / 2.0;
        }
        PwSpinner.IsVisible = wait;
        PwHalo.Width = proxyMode ? 80 : 96;
        PwHalo.Height = proxyMode ? 80 : 96;
        if (on)
        {
            PwHalo.Opacity = _app.Settings.GlowEnabled ? .48 : 0;
            if (_prevVpnState is "Connecting" or "Off" or "Error" && CanAnimate)
            {
                _rippleActive = true;
                _rippleStart = _animPhase;
                if (_wave1Scale is not null) { _wave1Scale.ScaleX = 1; _wave1Scale.ScaleY = 1; }
                PwWave1.Width = pwSize;
                PwWave1.Height = pwSize;
                PwWave1.Opacity = 0.68;
                PwWave1.IsVisible = true;
            }
        }
        else
        {
            PwHalo.Opacity = 0;
            if (_haloScale is not null) { _haloScale.ScaleX = 1; _haloScale.ScaleY = 1; }
            _rippleActive = false;
            _rippleStart = -1;
            PwWave1.Opacity = 0;
            PwWave1.IsVisible = false;
            PwWave2.Opacity = 0;
            PwWave2.IsVisible = false;
            _lastLatTarget=-1; _latBusy=false;
        }
        _prevVpnState = s.State;

        GlassLens.IsVisible = on && !proxyMode && s.Health.State=="Ok";
        PwBtn.Background = on && s.Health.State == "Failed" ? Res("ErrBrush") : Res(on && s.Health.State=="Ok" ? "PwOnBrush" : wait ? "PwWaitBrush" : "PwOffBrush");
        PwBtn.BorderBrush = Res(on ? "PwOnBorderBrush" : "PwOffBorderBrush");
        PwBtn.Content = Icons.Make("power", proxyMode ? 28 : 34, 2.05, on ? "PwOnIconBrush" : wait ? "TextBrush" : "PwIconBrush");
        ToolTip.SetTip(PwBtn, on ? "Выключить VPN" : wait ? "Отменить подключение" : "Подключиться");
        bool isSplit = s.Mode != "full";
        DnsPill.IsVisible = false;
        DnsPillText.Text = isSplit ? "Split-DNS · РФ напрямую" : "Весь трафик и DNS в VPN";
        DnsTagText.Text = isSplit ? "Split-DNS · 77.88.8.8 ↔ 1.1.1.1" : "DNS · 1.1.1.1 (VPN)";
        var previousStatus = StatusText.Text;
        StatusText.Text = s.State switch
        {
            "On" => s.Health.State=="Ok" ? (_app.Vpn.OnBackup?"Резерв подключён":"VPN подключён") : string.IsNullOrEmpty(s.Health.Title) ? "Проверяю связь…" : s.Health.Title,
            "Connecting" => "Подключаемся…",
            "Error" => "Не подключено",
            _ => "Отключено",
        };
        if (previousStatus!=StatusText.Text) Reveal(StatusText);
        StatusText.Foreground = (on && s.Health.State == "Failed") ? Res("ErrBrush") : Res("TextBrush");

        RenderLive(s);

        // Предупреждение тестового прокси
        ProxyNote.IsVisible = proxyMode;
        if (proxyMode)
        {
            ProxyNoteBody.Text = $"Это тестовый режим. Через VPN идут только программы, в которых указан прокси SOCKS5 127.0.0.1:{s.TestPort}. Браузер и остальные программы без этой настройки работают напрямую, без VPN.";
            ProxyNoteBody.IsVisible = _proxyNoteOpen;
        }

        // Карточка задержки и скорости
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
        if (on && s.Health.State == "Failed" && string.IsNullOrEmpty(s.Check.Line))
        {
            LineRow.IsVisible=true;
            LineRow.Children.Add(IssueButton(true,s.Health.Detail));
        }
        else if (showAlertLine)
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
        RuDateText.Text = (!string.IsNullOrEmpty(s.Geo.Updated) && s.Geo.Updated != "—") ? s.Geo.Updated : "Дата неизвестна";
        // Кнопка пинга всех

        // Кнопка обновлений в шапке
        RenderUpdateButton(s);

        // Список серверов
        RenderGroups(s);
        UpdateAnimTimer();

        // Диалоги
        SetToggle(TgIpv6, TgIpv6Knob, s.BlockIpv6);
        SetToggle(TgKs, TgKsKnob, s.KillSwitch);
        RenderBackup();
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
        StatMode.Text += " · " + DnsTagText.Text;
        AboutVer.Text = "DanyaVPN " + s.Version;
        AboutXray.Text = "Xray " + s.Xray;
    }

    static Border MetricLight(Color color) => new Border {
        IsHitTestVisible=false, CornerRadius=new CornerRadius(14), Opacity=0,
        Background=new RadialGradientBrush { GradientStops=new GradientStops {
            new GradientStop(color,0), new GradientStop(Color.FromArgb(0,color.R,color.G,color.B),1)
        }}
    };

    void Illuminate(Border light, bool active)
    {
        if (!CanAnimate || !_app.Settings.OrbitMotion) light.Transitions=null;
        else light.Transitions ??= new Transitions { new DoubleTransition {
            Property=OpacityProperty, Duration=TimeSpan.FromMilliseconds(280), Easing=new CubicEaseOut()
        }};
        light.Opacity=active?1:0;
    }
    void SetupSmartTiles()
    {
        LatencyTileBtn.Content = BuildMetricColumn("Задержка", out _latValTb, out _latUnitTb, "мс");

        var speeds = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,1,*") };
        var downCol = BuildMetricColumn("Приём", out _downValTb, out _downUnitTb, "Мбит/с", "arrDownOpen", "AccBrush");
        var divider = new Border { Margin = new Thickness(0, 14) };
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("LineBrush"));
        var upCol = BuildMetricColumn("Отдача", out _upValTb, out _upUnitTb, "Мбит/с", "arrUpOpen", "UpBrush");
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(upCol, 2);
        _downLight=MetricLight(Color.FromArgb(64,39,229,174));
        _upLight=MetricLight(Color.FromArgb(68,86,163,255));
        Grid.SetColumn(_upLight,2);
        speeds.Children.Add(_downLight);
        speeds.Children.Add(_upLight);
        speeds.Children.Add(downCol);
        speeds.Children.Add(divider);
        speeds.Children.Add(upCol);
        SpeedTileBtn.Content = speeds;
    }

    Control BuildMetricColumn(string label, out TextBlock valueTb, out TextBlock unitTb, string unit,
        string? icon = null, string brush = "MutedBrush")
    {
        var heading = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 3,
        };
        if (icon != null) heading.Children.Add(Icons.Make(icon, 11, 1.9, brush));
        var labelTb = new TextBlock
        {
            Text = label, FontSize = 11, FontWeight = FontWeight.Medium,
        };
        labelTb.Bind(TextBlock.ForegroundProperty, labelTb.GetResourceObservable("MutedBrush"));
        heading.Children.Add(labelTb);

        valueTb = new TextBlock
        {
            Text = "—", FontSize = 17, FontWeight = FontWeight.Medium, FontFeatures = TnumFeatures,
        };
        valueTb.Bind(TextBlock.ForegroundProperty, valueTb.GetResourceObservable("MutedBrush"));

        unitTb = new TextBlock
        {
            Text = unit, FontSize = 10.5, IsVisible = false,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 2),
        };
        unitTb.Bind(TextBlock.ForegroundProperty, unitTb.GetResourceObservable("MutedBrush"));

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        line.Children.Add(valueTb);
        line.Children.Add(unitTb);

        var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4, Margin = new Thickness(4, 0) };
        column.Children.Add(heading);
        // Уменьшаем только длинные значения, не меняя ширину соседних колонок.
        column.Children.Add(new Viewbox
        {
            Height = 24, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center, Child = line,
        });
        return column;
    }

    bool _wasMeasuring;
    void RenderSmartTiles(UiState s)
    {
        var via = s.Test ? "прокси" : "VPN";
        _latBusy = s.Health.State == "Checking";
        if (!_latBusy || s.Check.Ms>0) _lastLatTarget=s.Check.Ms;
        void Value(TextBlock? label, TextBlock? unit, double n, bool active)
        {
            if(label==null || unit==null) return;
            label.Text = n<0 ? "—" : n.ToString("0",CultureInfo.InvariantCulture);
            label.Foreground=Res(active?"AccBrush":n<0?"MutedBrush":"TextBrush");
            unit.IsVisible=n>=0;
        }
        Value(_latValTb,_latUnitTb,_lastLatTarget>0?_lastLatTarget:-1,_latBusy);
        if (!_latBusy && _latValTb!=null) _latValTb.Opacity=1;
        ToolTip.SetTip(LatencyTileBtn, $"Задержка через {via}\nНажмите для замера и графика за минуту");
        bool busy=s.Check.Speeding, receive=busy && s.Check.Phase!=2, send=busy && !receive;
        if(_wasMeasuring && !busy && (s.Check.Down>=0 || s.Check.Up>=0)) Reveal(SpeedTileBtn);
        _wasMeasuring=busy;
        Illuminate(_downLight,receive);
        Illuminate(_upLight,send);
        Value(_downValTb,_downUnitTb,s.Check.Down,receive);
        Value(_upValTb,_upUnitTb,s.Check.Up,send);
        ToolTip.SetTip(SpeedTileBtn,busy?"Остановить замер":$"Измерить загрузку и отдачу через {via}");
        Avalonia.Automation.AutomationProperties.SetName(SpeedTileBtn,busy?"Остановить замер":"Измерить скорость");
    }
    void PositionThumb(Grid grid, Border thumb, int index, bool animate)
    {
        double w = grid.Bounds.Width;
        if (w <= 0) return;
        double x = index * (w / grid.ColumnDefinitions.Count);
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

    void PreviewTheme(string key)
    {
        bool black=key=="amoled";
        bool dark=black || key=="dark" || key=="auto" && Palette.SystemIsDark();
        SampleName.Text=key switch { "dark"=>"Тёмная","light"=>"Светлая","amoled"=>"AMOLED",_=>"Как в Windows" };
        ThemeSample.Background=black?Brushes.Black:new SolidColorBrush(Color.Parse(dark?"#0C111B":"#E9EFF6"));
        SampleCard.Background=new SolidColorBrush(Color.Parse(dark?"#19252D":"#FFFFFF"));
        SampleName.Foreground=SampleText.Foreground=dark?Brushes.White:Brushes.Black;
        SampleDot.Fill=new SolidColorBrush(Color.Parse(dark?"#42E4B2":"#08775C"));
    }

    void RenderThemeSeg(UiState s)
    {
        if (!_themeBtns.Any(t=>t.Btn.IsPointerOver)) PreviewTheme(s.Theme);
        if (_themeBtns.Count == 0)
        {
            (string Key, string Label)[] themes = [("auto", "Авто"), ("dark", "Тёмная"), ("amoled","AMOLED"), ("light", "Светлая")];
            for (int i = 0; i < themes.Length; i++)
            {
                var (k, label) = themes[i];
                var btn = new Button { Content = label };
                btn.Classes.Add("segBtn");
                btn.Click += (_, _) => _app.Command("setTheme", new JsonObject { ["v"] = k });
                Grid.SetColumn(btn, i);
                btn.FontSize=12;
                btn.Padding=new Thickness(2,7);
                btn.PointerEntered+=(_,_)=>PreviewTheme(k);
                btn.PointerExited+=(_,_)=>PreviewTheme(_app.Settings.Theme);
                btn.GotFocus+=(_,_)=>PreviewTheme(k);
                btn.LostFocus+=(_,_)=>PreviewTheme(_app.Settings.Theme);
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
            _updSpinTransform = new RotateTransform(0, 8.5, 8.5);
            ic.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute);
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
        bool hasAnyPing = g.All.Any(x => x.Ms is not null);
        if (!hasAnyPing) return g.Subline;

        int total = g.All.Count;
        if (total == 0) return g.Subline;
        int ok = g.All.Count(x => x.Ms is > 0);
        int known = g.All.Count(x=>x.Ms != null);
        string status = known < total ? $"Проверено {known} из {total} · ответили {ok}" : $"Ответили {ok} из {total}";

        var bar = g.Subline.IndexOf(" · ", StringComparison.Ordinal);
        if (bar >= 0)
        {
            var extra = g.Subline[(bar + 3)..].Trim();
            if (extra.Length > 0) return $"{status} · {extra}";
        }
        return status;
    }

    static void BindRes(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        if (target is StyledElement se)
            target.Bind(property, se.GetResourceObservable(key));
    }

    GroupView CreateGroupView(UiGroup g)
    {
        var gid = g.Id;
        var card = new Border
        {
            CornerRadius = new CornerRadius(22),
            BorderThickness = new Thickness(1),
        };
        BindRes(card, Border.BackgroundProperty, "PanelBrush");
        BindRes(card, Border.BorderBrushProperty, "Line2Brush");
        BindRes(card, Border.BoxShadowProperty, "CardShadow");

        var innerPanel = new Panel();
        var sheen = new Border { CornerRadius = new CornerRadius(21), IsHitTestVisible = false };
        BindRes(sheen, Border.BackgroundProperty, "PanelSheenBrush");
        innerPanel.Children.Add(sheen);

        var rim = new Border
        {
            Height = 1, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 0, 20, 0), Opacity = 0.85, IsHitTestVisible = false,
        };
        BindRes(rim, Border.BackgroundProperty, "RimTopBrush");
        innerPanel.Children.Add(rim);

        var groupStack = new StackPanel { Margin = new Thickness(8, 8, 10, 8), Spacing = 0 };

        // Заголовок группы — вариант «Без букв»
        var hdrOuter = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto") };

        var titleTb = new TextBlock
        {
            Text = g.Title, FontSize = 15, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindRes(titleTb, TextBlock.ForegroundProperty, "TextBrush");

        var countTb = new TextBlock
        {
            Text = g.All.Count.ToString(), FontSize = 11, FontWeight = FontWeight.Medium,
            FontFeatures = TnumFeatures, LineHeight = 16,
        };
        BindRes(countTb, TextBlock.ForegroundProperty, "MutedBrush");
        var countBadge = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 1),
            VerticalAlignment = VerticalAlignment.Center, Child = countTb,
        };
        BindRes(countBadge, Border.BackgroundProperty, "CountBgBrush");

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(titleTb);
        titleRow.Children.Add(countBadge);

        var metaTb = new TextBlock
        {
            FontSize = 12, FontFeatures = TnumFeatures,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        BindRes(metaTb, TextBlock.ForegroundProperty, "MutedBrush");

        var gt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        if (!string.IsNullOrWhiteSpace(SearchBox.Text)) gt.Children.Add(titleRow);
        gt.Children.Add(metaTb);
        var hdrBtn = new Button { Content = gt };
        hdrBtn.Classes.Add("groupHeaderBtn");
        hdrBtn.Click += (_, _) => ShowGroupMenu(hdrBtn,g);
        Grid.SetColumn(hdrBtn, 0);
        hdrOuter.Children.Add(hdrBtn);

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0),
        };
        var dotsBtn = new Button { Content = Icons.Make("dots", 16, 1.8, "MutedBrush", fillDots: true) };
        dotsBtn.Classes.Add("hdrIconBtn");
        ToolTip.SetTip(dotsBtn, "Действия с группой");
        actionsRow.Children.Add(dotsBtn);

        var chevIcon = Icons.Make("chev", 15, 1.9, "MutedBrush");
        chevIcon.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        chevIcon.RenderTransform = TransformOperations.Parse("rotate(0deg)");
        chevIcon.Transitions =
        [
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = SmoothEase },
        ];
        var chevBtn = new Button { Content = chevIcon };
        chevBtn.Classes.Add("hdrIconBtn");
        chevBtn.Click += (_, _) => _app.Command("toggleGroup", new JsonObject { ["id"] = gid });
        chevBtn.IsVisible = false;

        Grid.SetColumn(actionsRow, 1);
        hdrOuter.Children.Add(actionsRow);
        groupStack.Children.Add(hdrOuter);

        // Тело группы (аккордеон со скользящей подсветкой)
        var divider = new Border { Height = 1, Margin = new Thickness(10, 2, 8, 8) };
        BindRes(divider, Border.BackgroundProperty, "LineSoftBrush");


        var activeGlider = new Border
        {
            CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 58, Opacity = 0, IsHitTestVisible = false,
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = TransformOperations.Parse("translateY(0px)"),
        };
        activeGlider.Background=Res("HoverBrush");
        activeGlider.BorderBrush=Brushes.Transparent;
        activeGlider.Transitions =
        [
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(270), Easing = SmoothEase },
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = FastEase },
        ];

        var rowsPanel = new StackPanel { Spacing = 4 };
        var rowsHost = new Panel { Margin = new Thickness(2, 0, 2, 4) };
        rowsHost.Children.Add(activeGlider);
        rowsHost.Children.Add(rowsPanel);

        var bodyInner = new StackPanel { Spacing = 0 };
        bodyInner.Children.Add(divider);
        bodyInner.Children.Add(rowsHost);

        var bodyClip = new Border { ClipToBounds = true, Child = bodyInner, IsVisible = false, MaxHeight = 0, Opacity = 0 };

        groupStack.Children.Add(bodyClip);
        innerPanel.Children.Add(groupStack);
        card.Child = innerPanel;

        var gv = new GroupView
        {
            Card = card, TitleTb = titleTb, CountTb = countTb, MetaTb = metaTb,
            DotsBtn = dotsBtn, ChevBtn = chevBtn, ChevIcon = chevIcon,
            BodyClip = bodyClip, BodyInner = bodyInner, ActiveGlider = activeGlider,
            RowsPanel = rowsPanel, LatestGroup = g,
        };

        dotsBtn.Click += (_, _) => ShowGroupMenu(dotsBtn, gv.LatestGroup);
        metaTb.PointerPressed += (_, e) =>
        {
            if (!gv.LatestGroup.Pinging && !string.IsNullOrEmpty(gv.LatestGroup.PingMore))
            {
                e.Handled = true;
                Toast(gv.LatestGroup.PingMore);
            }
        };

        return gv;
    }

    ServerRowView CreateServerRowView(UiGroup g, UiServer srv)
    {
        var flag = new FlagBadge(srv.Flag, 21, 14.5)
        {
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = TransformOperations.Parse("scale(1)"),
        };
        flag.Transitions =
        [
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = SmoothEase },
        ];
        Grid.SetColumn(flag, 0);

        var nameTb = new TextBlock
        {
            FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        BindRes(nameTb, TextBlock.ForegroundProperty, "TextBrush");

        var descTb = new TextBlock
        {
            FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        BindRes(descTb, TextBlock.ForegroundProperty, "MutedBrush");

        var sn = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        sn.Children.Add(nameTb);
        sn.Children.Add(descTb);
        Grid.SetColumn(sn, 2);


        var connText = new TextBlock
        {
            Text = "Подключён", FontSize = 12, FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        BindRes(connText, TextBlock.ForegroundProperty, "TextSoftBrush");

        var connPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0, IsVisible = false,
        };
        connPanel.Transitions =
        [
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = FastEase },
        ];
        connPanel.Children.Add(connText);
        Grid.SetColumn(connPanel, 3);

        var pingTb = new TextBlock
        {
            FontSize = 13, FontWeight = FontWeight.Medium, FontFeatures = TnumFeatures,
            MinWidth = 58, TextAlignment = TextAlignment.Right,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = TransformOperations.Parse("translateY(0px)"),
        };
        BindRes(pingTb, TextBlock.ForegroundProperty, "MutedBrush");
        pingTb.Transitions =
        [
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = FastEase },
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = SmoothEase },
        ];
        var metrics = new StackPanel { Spacing=5, VerticalAlignment=VerticalAlignment.Center };
        metrics.Children.Add(pingTb);
        var scale = new StackPanel { Orientation=Orientation.Horizontal, Spacing=3, HorizontalAlignment=HorizontalAlignment.Right };
        var bars = Enumerable.Range(0,5).Select(_=>new Border { Width=8, Height=3, CornerRadius=new CornerRadius(1.5) }).ToArray();
        foreach(var segment in bars)scale.Children.Add(segment);
        metrics.Children.Add(scale);
        Grid.SetColumn(metrics,4);
        var rowGrid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("26,12,*,Auto,Auto") };
        rowGrid.Children.Add(flag);
        rowGrid.Children.Add(sn);
        var badge = new Border { Child=connPanel, CornerRadius=new CornerRadius(14), Margin=new Thickness(0,0,10,0),
            Padding=new Thickness(9,4), VerticalAlignment=VerticalAlignment.Center };
        badge.Bind(IsVisibleProperty,connPanel.GetObservable(IsVisibleProperty));
        connPanel.Margin=default;
        badge.Background=Brushes.Transparent;
        Grid.SetColumn(badge,3);
        rowGrid.Children.Add(badge);
        rowGrid.Children.Add(metrics);

        var btn = new Button { Content = rowGrid };
        btn.Classes.Add("srvRow");

        var rv = new ServerRowView
        {
            Btn = btn, Flag = flag, NameTb = nameTb, DescTb = descTb,
            ConnPanel = connPanel, PingTb = pingTb, Bars = bars,
            LatestServer = srv, LatestGroup = g, FlatIdx = -1,
        };

        btn.Click += (_, _) =>
        {
            _focusIdx = rv.FlatIdx;
            _app.Command("select", new JsonObject { ["link"] = rv.LatestServer.Link });
        };
        btn.DoubleTapped += (_, _) => ConnectTo(rv.FlatIdx);
        btn.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowServerMenu(btn, e.GetPosition(RootPanel), rv.LatestGroup, rv.LatestServer, rv.FlatIdx);
            }
        };

        return rv;
    }

    void ApplyGroupOpenState(GroupView gv, bool open, bool animate)
    {
        gv.IsOpen = open;
        gv.DotsBtn.Opacity = open ? 1.0 : 0.65;
        ToolTip.SetTip(gv.ChevBtn, open ? "Свернуть группу" : "Развернуть группу");

        int gen = ++gv.AnimGen;
        if (!animate || !CanAnimate)
        {
            gv.ChevIcon.Transitions = null;
            gv.ChevIcon.RenderTransform = TransformOperations.Parse(open ? "rotate(90deg)" : "rotate(0deg)");
            gv.BodyClip.Transitions = null;
            gv.BodyClip.IsVisible = open;
            gv.BodyClip.MaxHeight = open ? double.PositiveInfinity : 0;
            gv.BodyClip.Opacity = open ? 1 : 0;
            Dispatcher.UIThread.Post(() =>
            {
                gv.ChevIcon.Transitions =
                [
                    new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = SmoothEase },
                ];
            }, DispatcherPriority.Render);
            if (open) ScheduleGliderUpdate(gv, animate: false);
            return;
        }

        gv.ChevIcon.RenderTransform = TransformOperations.Parse(open ? "rotate(90deg)" : "rotate(0deg)");
        double width = gv.BodyClip.Bounds.Width > 0 ? gv.BodyClip.Bounds.Width : Math.Max(300, ListPanel.Bounds.Width - 18);
        gv.BodyClip.IsVisible = true;
        gv.BodyInner.Measure(new Size(width, double.PositiveInfinity));
        double targetH = Math.Max(1, gv.BodyInner.DesiredSize.Height);

        gv.BodyClip.Transitions = null;
        if (open)
        {
            gv.BodyClip.MaxHeight = 0;
            gv.BodyClip.Opacity = 0;
            Dispatcher.UIThread.Post(() =>
            {
                if (gen != gv.AnimGen) return;
                gv.BodyClip.Transitions =
                [
                    new DoubleTransition { Property = Layoutable.MaxHeightProperty, Duration = TimeSpan.FromMilliseconds(280), Easing = SmoothEase },
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = FastEase },
                ];
                gv.BodyClip.MaxHeight = targetH;
                gv.BodyClip.Opacity = 1;
                ScheduleGliderUpdate(gv, animate: false);
                DispatcherTimer.RunOnce(() =>
                {
                    if (gen != gv.AnimGen || !gv.IsOpen) return;
                    gv.BodyClip.Transitions = null;
                    gv.BodyClip.MaxHeight = double.PositiveInfinity;
                }, TimeSpan.FromMilliseconds(310));
            }, DispatcherPriority.Render);
        }
        else
        {
            double curH = gv.BodyClip.Bounds.Height > 0 ? gv.BodyClip.Bounds.Height : targetH;
            gv.BodyClip.MaxHeight = curH;
            gv.BodyClip.Opacity = 1;
            Dispatcher.UIThread.Post(() =>
            {
                if (gen != gv.AnimGen) return;
                gv.BodyClip.Transitions =
                [
                    new DoubleTransition { Property = Layoutable.MaxHeightProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = SmoothEase },
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = FastEase },
                ];
                gv.BodyClip.MaxHeight = 0;
                gv.BodyClip.Opacity = 0;
                DispatcherTimer.RunOnce(() =>
                {
                    if (gen != gv.AnimGen || gv.IsOpen) return;
                    gv.BodyClip.IsVisible = false;
                }, TimeSpan.FromMilliseconds(280));
            }, DispatcherPriority.Render);
        }
    }

    void ScheduleGliderUpdate(GroupView gv, bool animate)
    {
        if (gv.GliderPendingLayout) return;
        gv.GliderPendingLayout = true;
        Dispatcher.UIThread.Post(() =>
        {
            gv.GliderPendingLayout = false;
            UpdateGroupGlider(gv, animate && CanAnimate && gv.GliderPlaced);
        }, DispatcherPriority.Loaded);
    }

    void UpdateGroupGlider(GroupView gv, bool animate)
    {
        ServerRowView? active = null;
        foreach (var child in gv.RowsPanel.Children)
        {
            if (child is Button b && b.IsVisible && gv.Rows.Values.FirstOrDefault(r => r.Btn == b) is { } rv)
            {
                if (rv.LatestServer.Sel || rv.LatestServer.Connected) { active = rv; break; }
            }
        }
        if (active is null || !gv.IsOpen)
        {
            gv.ActiveGlider.Opacity = 0;
            return;
        }
        if (active.Btn.Bounds.Height <= 0)
        {
            ScheduleGliderUpdate(gv, animate: false);
            return;
        }

        gv.ActiveGlider.Background=Res("HoverBrush");
        double y = active.Btn.Bounds.Y;
        double h = active.Btn.Bounds.Height;
        var target = TransformOperations.Parse($"translateY({y.ToString("0.##", CultureInfo.InvariantCulture)}px)");
        if (!animate)
        {
            var saved = gv.ActiveGlider.Transitions;
            gv.ActiveGlider.Transitions = null;
            gv.ActiveGlider.Height = h;
            gv.ActiveGlider.RenderTransform = target;
            gv.ActiveGlider.Opacity = 1;
            Dispatcher.UIThread.Post(() => gv.ActiveGlider.Transitions = saved, DispatcherPriority.Render);
        }
        else
        {
            gv.ActiveGlider.Height = h;
            gv.ActiveGlider.RenderTransform = target;
            gv.ActiveGlider.Opacity = 1;
        }
        gv.GliderPlaced = true;
    }

    void TriggerFlagPop(ServerRowView rv)
    {
        if (!CanAnimate || !_app.Settings.OrbitMotion) return;
        if (rv.Btn.Content is Grid grid && _lastSelectedLink!=null &&
            _groupViews.TryGetValue(rv.LatestGroup.Id,out var group) &&
            group.Rows.TryGetValue(_lastSelectedLink,out var last) && last.Btn.IsVisible &&
            last.Btn.TranslatePoint(default,rv.Btn) is Point delta && Math.Abs(delta.Y) is >1 and <250)
        {
            var slide=new Border{CornerRadius=new CornerRadius(10),Margin=new Thickness(-6,-4),
                Background=Res("HoverBrush"),IsHitTestVisible=false,Opacity=.9};
            Grid.SetColumnSpan(slide,5);
            grid.Children.Insert(0,slide);
            slide.RenderTransform=TransformOperations.Parse($"translateY({delta.Y.ToString(CultureInfo.InvariantCulture)}px)");
            slide.Transitions=new Transitions {
                new TransformOperationsTransition{Property=RenderTransformProperty,Duration=TimeSpan.FromMilliseconds(180),Easing=new CubicEaseOut()},
                new DoubleTransition{Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(220)}
            };
            slide.RenderTransform=TransformOperations.Parse("translateY(0px)");
            slide.Opacity=0;
            DispatcherTimer.RunOnce(()=>grid.Children.Remove(slide),TimeSpan.FromMilliseconds(240));
        }
        Reveal(rv.Btn);
        int gen = ++rv.FlagPopGen;
        rv.Flag.RenderTransform = TransformOperations.Parse("scale(1.07)");
        DispatcherTimer.RunOnce(() =>
        {
            if (gen != rv.FlagPopGen) return;
            rv.Flag.RenderTransform = TransformOperations.Parse("scale(1)");
        }, TimeSpan.FromMilliseconds(130));
    }

    void RenderGroups(UiState s)
    {
        _pulseRows.Clear();
        _rowsFlat.Clear();

        var q = (SearchBox.Text ?? "").Trim().ToLowerInvariant();
        Tabs(s,q.Length>0); FitAtlas(s);
        var activeGroupIds = new HashSet<string>(StringComparer.Ordinal);
        string? newSelectedLink = null;
        int renderedGroups = 0;

        for (int gi = 0; gi < s.Groups.Count; gi++)
        {
            var g = s.Groups[gi];
            if (q.Length==0 && g.Id!=_viewGroup) continue;
            var list = q.Length > 0
                ? g.All.Where(x => (x.Name + " " + x.Desc + " " + g.Title + " " + DisplayServerName(g.Id, x.Name)).ToLowerInvariant().Contains(q)).ToList()
                : g.All;
            if (q.Length > 0 && list.Count == 0) continue;
            activeGroupIds.Add(g.Id);

            bool isNew = !_groupViews.TryGetValue(g.Id, out var gv);
            if (isNew)
            {
                gv = CreateGroupView(g);
                _groupViews[g.Id] = gv;
            }
            gv!.LatestGroup = g;

            // Синхронизируем порядок карточек без пересоздания
            if (_emptyStateControl is not null)
            {
                ListPanel.Children.Remove(_emptyStateControl);
                _emptyStateControl = null;
                _emptyStateIsSearch = null;
            }
            int curPos = ListPanel.Children.IndexOf(gv.Card);
            if (curPos != renderedGroups)
            {
                if (curPos >= 0) ListPanel.Children.RemoveAt(curPos);
                ListPanel.Children.Insert(renderedGroups, gv.Card);
            }
            renderedGroups++;

            gv.TitleTb.Text = g.Title;
            gv.CountTb.Text = g.All.Count.ToString();

            var metaText = g.Pinging ? "Проверяю задержку…" : FormatGroupMeta(g);
            gv.MetaTb.Text = metaText;
            gv.MetaTb.FontWeight = g.Pinging ? FontWeight.Medium : FontWeight.Normal;
            BindRes(gv.MetaTb, TextBlock.ForegroundProperty, g.Pinging ? "AccTextBrush" : "MutedBrush");
            ToolTip.SetTip(gv.MetaTb, !g.Pinging && !string.IsNullOrEmpty(g.PingMore) ? g.PingMore : null);


            bool open = true;
            if (isNew)
                ApplyGroupOpenState(gv, open, animate: false);
            else if (gv.IsOpen != open)
                ApplyGroupOpenState(gv, open, animate: true);

            // Обновляем строки инкрементально
            var visibleLinks = new HashSet<string>(list.Select(x => x.Link), StringComparer.Ordinal);
            var existingKeys = gv.Rows.Keys.ToList();
            foreach (var oldKey in existingKeys)
            {
                if (!g.All.Any(x => x.Link == oldKey))
                {
                    gv.RowsPanel.Children.Remove(gv.Rows[oldKey].Btn);
                    gv.Rows.Remove(oldKey);
                }
            }

            int rowOrderIdx = 0;
            for (int si = 0; si < g.All.Count; si++)
            {
                var srv = g.All[si];
                if (!gv.Rows.TryGetValue(srv.Link, out var rv))
                {
                    rv = CreateServerRowView(g, srv);
                    gv.Rows[srv.Link] = rv;
                    gv.RowsPanel.Children.Add(rv.Btn);
                }
                rv.LatestServer = srv;
                rv.LatestGroup = g;

                bool show = visibleLinks.Contains(srv.Link);
                rv.Btn.IsVisible = show;
                int childIdx = gv.RowsPanel.Children.IndexOf(rv.Btn);
                if (childIdx != si && si < gv.RowsPanel.Children.Count)
                {
                    gv.RowsPanel.Children.RemoveAt(childIdx);
                    gv.RowsPanel.Children.Insert(si, rv.Btn);
                }

                rv.Flag.Emoji = srv.Flag;
                bool isActive = srv.Sel || srv.Connected;
                rv.NameTb.Text = DisplayServerName(g.Id, srv.Name);
                rv.NameTb.FontWeight = isActive ? FontWeight.Bold : FontWeight.Medium;
                rv.DescTb.Text = srv.Desc;

                rv.ConnPanel.IsVisible = srv.Connected && s.Health.State=="Ok";
                rv.ConnPanel.Opacity = srv.Connected ? 1 : 0;
                double targetOpacity = srv.Age is > 30 ? 0.75 : 1.0;
                rv.PingTb.Text = srv.Ms switch { null => "—", < 0 => "Нет", _ => $"{srv.Ms} мс" };
                int score=srv.Ms switch { null or <=0 => 0, <=35 => 5, <=80 => 4, <=140 => 3, <=220 => 2, _ => 1 };
                for(int k=0;k<5;k++)rv.Bars[k].Background=k>=score?Res("Line2Brush"):score>=4?Res("AccBrush"):score==3?Brushes.DeepSkyBlue:Brushes.Orange;
                ToolTip.SetTip(rv.PingTb, srv.Ms is null
                    ? "Задержку этого сервера ещё не проверяли"
                    : $"Последняя проверка сервера: {(srv.Age is < 1 ? "только что" : $"{srv.Age} мин назад")}");

                rv.PingTb.Opacity=targetOpacity;
                if (g.Pinging && show && open && rowOrderIdx<12 && _app.Settings.OrbitMotion)
                {
                    foreach (var segment in rv.Bars) segment.Background=Res("AccBrush");
                    _pulseRows.Add(rv);
                }
                else foreach (var segment in rv.Bars) segment.Opacity=1;
                if (isActive)
                {
                    rv.Btn.Classes.Add("sel");
                    newSelectedLink ??= srv.Link;
                    if (_lastSelectedLink is not null && _lastSelectedLink != srv.Link && show && open)
                        TriggerFlagPop(rv);
                }
                else
                {
                    rv.Btn.Classes.Remove("sel");
                }

                if (show && open)
                {
                    rv.FlatIdx = _rowsFlat.Count;
                    if (rv.FlatIdx == _focusIdx) rv.Btn.Classes.Add("focus");
                    else rv.Btn.Classes.Remove("focus");
                    _rowsFlat.Add((srv.Link, g.Id, rv.Btn));
                    rowOrderIdx++;
                }
                else
                {
                    rv.FlatIdx = -1;
                    rv.Btn.Classes.Remove("focus");
                }
            }

            ScheduleGliderUpdate(gv, animate: !isNew);
        }

        _lastSelectedLink = newSelectedLink;

        // Удаляем пропавшие группы
        var staleGroups = _groupViews.Keys.Where(id => !activeGroupIds.Contains(id)).ToList();
        foreach (var id in staleGroups)
        {
            ListPanel.Children.Remove(_groupViews[id].Card);
            _groupViews.Remove(id);
        }

        if (renderedGroups == 0)
        {
            bool isSearch = q.Length > 0;
            if (_emptyStateControl is null || _emptyStateIsSearch != isSearch)
            {
                if (_emptyStateControl is not null) ListPanel.Children.Remove(_emptyStateControl);
                _emptyStateIsSearch = isSearch;
                _emptyStateControl = isSearch
                    ? new TextBlock
                    {
                        Text = "Ничего не найдено.\nПроверьте написание или очистите поиск (Esc).",
                        Foreground = Res("MutedBrush"),
                        FontSize = 13.5,
                        LineHeight = 22,
                        TextAlignment = TextAlignment.Center,
                        Margin = new Thickness(20, 36),
                    }
                    : BuildOnboarding();
                ListPanel.Children.Add(_emptyStateControl);
            }
        }
    }

    public void OpenGroupMenuForTest(string groupId)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OpenGroupMenuForTest(groupId));
            return;
        }
        if (_groupViews.TryGetValue(groupId, out var gv))
            ShowGroupMenu(gv.DotsBtn, gv.LatestGroup);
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
            ("Измерить задержку", false, false, false, () => _app.Command("pingGroup", new JsonObject { ["id"] = g.Id })),
        };
        if (g.IsSub)
        {
            items.Add(("Обновить подписку", false, false, false, () => _app.Command("subRefresh", new JsonObject { ["id"] = g.Id })));
            items.Add(("Переименовать…", false, false, false, () => Ask("Название подписки", g.Title, "", v => _app.Command("subRename", new JsonObject { ["id"] = g.Id, ["name"] = v }))));
        }
        if (idx > 0)
            items.Add(("Поднять группу выше", false, false, false, () => _app.Command("groupMove", new JsonObject { ["id"] = g.Id, ["dir"] = -1 })));
        if (idx < _state.Groups.Count - 1)
            items.Add(("Переместить вниз", false, false, false, () => _app.Command("groupMove", new JsonObject { ["id"] = g.Id, ["dir"] = 1 })));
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

    Border[] AllDialogs => [DlgAdd, DlgAsk, DlgIssue, DlgConfirm, DlgSettings, DlgStats, DlgLog, DlgAbout, DlgRoute];

    void OpenDlg(string id)
    {
        _overlayGen++;
        _openDlg = id;
        MenuPopup.IsVisible = false;
        Border? dlg = id switch
        {
            "add" => DlgAdd,
            "ask" => DlgAsk,
            "issue" => DlgIssue,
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

    void Reveal(Control target)
    {
        target.Transitions=null;
        if (CanAnimate && _app.Settings.OrbitMotion)
        {
            target.Opacity=.72;
            target.Transitions=new Transitions { new DoubleTransition {
                Property=OpacityProperty, Duration=TimeSpan.FromMilliseconds(160), Easing=new CubicEaseOut()
            }};
        }
        target.Opacity=1;
    }

    static string DescribeIssue(string? message)
    {
        var s=(message??"").ToLowerInvariant();
        if (s.Contains("timeout") || s.Contains("timed out") || s.Contains("тайм") || s.Contains("истек"))
            return "Время ожидания истекло";
        if (s.Contains("no such host") || s.Contains("unknownhost") || s.Contains("unable to resolve"))
            return "Адрес не найден";
        if (s.Contains("refused") || s.Contains("отклонено")) return "Соединение отклонено";
        return "Не удалось подключиться";
    }

    bool _issueCheck;
    Button IssueButton(bool check, string detail)
    {
        string title=check ? "Проверка связи не прошла" : DescribeIssue(detail);
        var button=new Button { Content=(title=="Не удалось подключиться"?"Подробнее и повторить":title)+"  ›", Foreground=Res("ErrBrush"), FontSize=12.5,
            Background=Res("HoverBrush"), CornerRadius=new CornerRadius(10), Padding=new Thickness(12,6) };
        ToolTip.SetTip(button,"Подробности и повторная попытка");
        button.Click+=(_,_)=>{
            _issueCheck=check;
            IssueTitle.Text=title;
            IssueDetail.Text=detail;
            IssueDetail.IsVisible=!string.IsNullOrWhiteSpace(detail) && detail!=title;
            IssueRetry.Content=check?"Проверить связь":"Повторить подключение";
            OpenDlg("issue");
        };
        return button;
    }

    void OnIssueRetry(object? sender, RoutedEventArgs e)
    {
        CloseAll();
        if (_issueCheck && _state?.State=="On") _app.Command("check");
        else if (!_issueCheck && _state?.State=="Error") _app.Command("toggle");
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
    void OnCheckClick(object? s, RoutedEventArgs e)
    {
        _pendingProbe?.Cancel();
        _lastProbe=Environment.TickCount64;
        _receive=false;
        SetGraph(true);
        _app.Command("check");
    }
    void OnSpeedClick(object? s, RoutedEventArgs e) => _app.Command("speed");
    void OnPingAllClick(object? s, RoutedEventArgs e) => CheckVisible();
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
    bool _loadingBackup;
    string[] _backupKeys=[];
    string[] _backupNames=[];
    void RenderBackup()
    {
        var settings=_app.Settings;
        bool own=!settings.IsAuto && settings.Servers.Any(x=>x.Link==settings.Selected);
        var choices=settings.Servers.Where(x=>own && x.Link!=settings.Selected).ToArray();
        string[] names=["Выключен",..choices.Select(x=>x.Name)];
        string[] keys=["",..choices.Select(x=>AppSettings.ProfileKey(x.Link))];
        int selected=Array.IndexOf(keys,settings.BackupKey);
        if(selected<0 && !string.IsNullOrEmpty(settings.BackupKey)){
            selected=keys.Length;
            names=[..names,"Недоступен для этого профиля"];
            keys=[..keys,settings.BackupKey];
        }
        _loadingBackup=true;
        try {
            if(!_backupKeys.SequenceEqual(keys) || !_backupNames.SequenceEqual(names)){
                _backupKeys=keys;_backupNames=names;
                BackupPicker.ItemsSource=names;
            }
            BackupPicker.SelectedIndex=Math.Max(0,selected);
            BackupPicker.IsEnabled=keys.Length>1;
            BackupHint.Text=choices.Length==0
                ?"Нужны два личных профиля. Выберите один из них основным. Подписки исключены."
                :"Если переподключение не поможет, проверим резерв. Вернёмся после трёх успешных проверок основного сервера.";
        } finally { _loadingBackup=false; }
    }

    void OnBackupPicked(object? sender, SelectionChangedEventArgs e)
    {
        if(_loadingBackup || sender is not ComboBox picker || picker.SelectedIndex<0 || picker.SelectedIndex>=_backupKeys.Length)return;
        var key=_backupKeys[picker.SelectedIndex];
        if(_app.Settings.BackupKey==key)return;
        _app.Settings.BackupKey=key;
        _app.Settings.Save();
        _app.Vpn.BackupChanged();
    }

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
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _tickTimer.Stop();
                _stars.Stop();
        _animTimer.Stop();
        _toastTimer.Stop();
        Close();
    }
}
