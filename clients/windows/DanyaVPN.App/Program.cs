using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;

namespace DanyaVPN;

static class Program
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint dwProcessId);

    public static string AppVersion =>
        typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion?.Split('+')[0]
        ?? typeof(Program).Assembly.GetName().Version?.ToString(3)
        ?? "2.4.2";

    [STAThread]
    static int Main(string[] args)
    {
        // Служебные режимы для проверки (ничего не меняют в системе):
        //   --config <ai|noru|full> <out.json> [socksPort]   собрать конфиг Xray для выбранного сервера
        //   --add <ссылка> [имя]                              добавить свой сервер
        //   --addsub <url>                                    добавить подписку
        //   --ping                                            пинг всех серверов (результат в settings.json)
        //   --test [socksPort]                                окно в тестовом режиме: SOCKS вместо TUN
        //   --make-ico <путь.ico> [папка png]                 значок программы из логотипа (+ превью PNG)
        if (args.Length >= 2 && args[0] == "--make-ico")
        {
            Gfx.WriteIco(args[1]);
            if (args.Length > 2)
            {
                Directory.CreateDirectory(args[2]);
                foreach (var (z, st, tr) in new[] { (256, VpnState.On, false), (32, VpnState.On, true), (32, VpnState.Off, true), (16, VpnState.On, true), (16, VpnState.On, false) })
                    using (var b = Gfx.Logo(z, st, tr)) b.Save(Path.Combine(args[2], $"logo-{z}-{st}-{(tr ? "tray" : "app")}.png"));
                var states = new[] { VpnState.Off, VpnState.Connecting, VpnState.On, VpnState.Error };
                using var sheet = new Bitmap(6 * (16 + 20 + 24) * states.Length / 2 + 40, 6 * 2 * 26);
                using (var g = Graphics.FromImage(sheet))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    var bgs = new[] { Color.FromArgb(0x20, 0x20, 0x20), Color.FromArgb(0xEE, 0xEE, 0xEE) };
                    for (int row = 0; row < 2; row++)
                    {
                        g.FillRectangle(new SolidBrush(bgs[row]), 0, row * 156, sheet.Width, 156);
                        int x = 12;
                        foreach (var st in states)
                            foreach (var z in new[] { 16, 20 })
                            {
                                using var b = Gfx.Logo(z, st, true);
                                g.DrawImage(b, x, row * 156 + 30, z * 6, z * 6);
                                x += z * 6 + 16;
                            }
                    }
                }
                sheet.Save(Path.Combine(args[2], "tray-preview.png"));
            }
            return 0;
        }
        if (args.Length == 2 && args[0] == "--apply-ota" && int.TryParse(args[1], out var parent))
            return WindowsUpdate.Apply(parent);
        var s = AppSettings.Load();
        if (args.Length == 2 && args[0] == "--pair-remote")
        {
            try
            {
                var token = PcRemoteAgent.PairAsync(s, args[1]).GetAwaiter().GetResult();
                s.RemoteToken = token;
                s.Save();
                Console.WriteLine("ПК успешно привязан к серверу DanyaVPN.");
                return 0;
            }
            catch (Exception ex)
            {
                PcRemoteAgent.LogLine($"pair-remote error: {ex.Message}");
                Console.Error.WriteLine("Ошибка привязки: " + ex.Message);
                return 1;
            }
        }
        if (args.Length >= 3 && args[0] == "--config")
        {
            s.Mode = args[1];
            var port = args.Length > 3 ? int.Parse(args[3]) : 0;
            var cfg = XrayConfig.Build(Link.Parse(s.Current()!.Link),
                RouteProfile.Load(s.ProfilePath(), s.Mode,
                    GeoAssets.IsRunetfreedomActive(VpnService.CoreDir),
                    Path.Combine(AppSettings.Dir, "routing-overlay.user.json")), port);
            File.WriteAllText(args[2], cfg.ToJsonString(new() { WriteIndented = true }), new UTF8Encoding(false));
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--add")
        {
            var (srv, added) = s.AddServer(Link.Parse(args[1]), args.Length > 2 ? args[2] : null);
            if (s.Servers.Count == 1 || string.IsNullOrEmpty(s.Selected) || args.Contains("--select")) s.Selected = args.Contains("--select") ? srv.Link : s.Servers[0].Link;
            s.Save();
            Console.WriteLine((added ? "добавлен: " : "обновлён: ") + srv.Name);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--addsub")
        {
            Console.WriteLine(Subscriptions.Add(s, args[1]).GetAwaiter().GetResult());
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--ping")
        {
            var links = s.AllServers().Select(x => x.Link).ToList();
            var r = Probe.PingAll(links).GetAwaiter().GetResult();
            foreach (var kv in r) s.Pings[kv.Key] = kv.Value;
            s.Save();
            Console.WriteLine($"отвечают {r.Values.Count(v => v > 0)} из {links.Count}; лучший {r.Values.Where(v => v > 0).DefaultIfEmpty(-1).Min()} мс");
            return 0;
        }

        var test = args.Length >= 1 && args[0] == "--test" ? (args.Length > 1 && int.TryParse(args[1], out var tp) ? tp : 10899) : 0;
        if (test > 0) XrayConfig.SpdPort = 10841;
        var shotIdx = Array.IndexOf(args, "--shot");
        var shotPath = shotIdx >= 0 && shotIdx + 1 < args.Length ? args[shotIdx + 1] : null;

        var suffix = test > 0 ? ".test" : "";
        using var mutex = new Mutex(true, @"Local\DanyaVPN.SingleInstance" + suffix, out var first);
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DanyaVPN.Activate" + suffix);
        if (!first)
        {
            AllowSetForegroundWindow(0xFFFFFFFFu);
            wake.Set();
            return 0;
        }

        bool updated = args.Length >= 2 && args[0] == "--after-ota" && Guid.TryParseExact(args[1], "N", out _);
        var reopenFile = Path.Combine(AppSettings.Dir, ".ota-reopen");
        bool reopenAfterOta = updated && File.Exists(reopenFile);
        if (reopenAfterOta) { try { File.Delete(reopenFile); } catch { } }
        bool fromAutostart = args.Contains("--autostart");

        App.LaunchOptions = new StartupConfig
        {
            Settings = s,
            Autostart = fromAutostart || (updated && !reopenAfterOta),
            TestSocksPort = test,
            AutoConnect = updated || fromAutostart,
            ForceConnect = fromAutostart,
            Updated = updated,
            OtaToken = updated ? args[1] : null,
            ShotPath = shotPath,
            WakeEvent = wake,
        };

        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}
