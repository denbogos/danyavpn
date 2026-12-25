using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DanyaVPN.UI;

namespace DanyaVPN;

public sealed class StartupConfig
{
    public required AppSettings Settings { get; init; }
    public bool Autostart { get; init; }
    public int TestSocksPort { get; init; }
    public bool AutoConnect { get; init; }
    public bool ForceConnect { get; init; }
    public bool Updated { get; init; }
    public string? OtaToken { get; init; }
    public string? ShotPath { get; init; }
    public EventWaitHandle? WakeEvent { get; init; }
}

public partial class App : Application
{
    public static StartupConfig? LaunchOptions { get; set; }

    TrayApp? _trayApp;
    DispatcherTimer? _wakeTimer;
    DispatcherTimer? _ackTimer;
    bool _ackDone;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var opts = LaunchOptions ?? new StartupConfig { Settings = AppSettings.Load() };
        ThemeResources.Apply(Resources, opts.Settings.Theme == "dark" || (opts.Settings.Theme == "auto" && Palette.SystemIsDark()));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            WindowsUpdate.CleanupStaleStages(AppSettings.Dir);
            _trayApp = new TrayApp(desktop, opts.Settings, opts.Autostart, opts.TestSocksPort,
                opts.AutoConnect, opts.ForceConnect, opts.ShotPath);

            if (opts.WakeEvent is { } wake)
            {
                _wakeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                _wakeTimer.Tick += (_, _) => { if (wake.WaitOne(0)) _trayApp.ShowWindow(); };
                _wakeTimer.Start();
            }

            if (opts.Updated && !string.IsNullOrEmpty(opts.OtaToken))
            {
                void TryAcknowledge()
                {
                    if (_ackDone || _trayApp is null) return;
                    if (opts.Settings.WasConnected && _trayApp.Vpn.State != VpnState.On) return;
                    _ackDone = true;
                    _ackTimer?.Stop();
                    if (EventWaitHandle.TryOpenExisting(@"Local\DanyaVPN-" + opts.OtaToken, out var signal))
                    {
                        using (signal) signal.Set();
                        _trayApp.NotifyUpdated(Program.AppVersion);
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(2500);
                            WindowsUpdate.CleanupStaleStages(AppSettings.Dir);
                        });
                    }
                }

                _trayApp.Vpn.Changed += () => Dispatcher.UIThread.Post(TryAcknowledge);
                _ackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _ackTimer.Tick += (_, _) => TryAcknowledge();
                _ackTimer.Start();
            }

            desktop.Exit += (_, _) =>
            {
                _wakeTimer?.Stop();
                _ackTimer?.Stop();
                _trayApp?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
