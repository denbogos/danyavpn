using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DanyaVPN.Setup
{
    internal static class Program
    {
        internal const string AppName = "DanyaVPN";
        internal const string AppVersion = BuildInfo.AppVersion;
        internal const string TaskName = "DanyaVPN";
        internal const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DanyaVPN";
        internal const string WebView2ClientGuid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void EnablePerMonitorDpi()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    return;
            }
            catch
            {
            }
            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Options opts = Options.Parse(args);

            if (!string.IsNullOrEmpty(opts.TestWebViewExtractPath))
            {
                try
                {
                    OverlayInfo ov = OverlayReader.ReadSelf();
                    if (ov == null || ov.WebViewLength <= 0)
                    {
                        Console.Error.WriteLine("Встроенный WebView2 не найден в установщике.");
                        return 1;
                    }
                    string parent = Path.GetDirectoryName(Path.GetFullPath(opts.TestWebViewExtractPath));
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    OverlayReader.ExtractWebView(ov, opts.TestWebViewExtractPath);
                    return 0;
                }
                catch (Exception ex)
                {
                    try { Console.Error.WriteLine(ex.Message); } catch { }
                    return 1;
                }
            }

            if (opts.Uninstall && opts.Silent)
            {
                return Installer.Uninstall(opts, null);
            }

            if (opts.Silent)
            {
                try
                {
                    Installer.Install(opts, !opts.NoTask, true, !opts.NoShortcuts, null);
                    return 0;
                }
                catch (Exception ex)
                {
                    try { Console.Error.WriteLine(ex.Message); } catch { }
                    return 1;
                }
            }

            EnablePerMonitorDpi();

            try
            {
                Application.SetCompatibleTextRenderingDefault(false);
                try { Application.EnableVisualStyles(); } catch { }

                if (opts.Uninstall)
                {
                    DialogResult confirm = MessageBox.Show(
                        string.Format("Удалить {0} из папки:\n{1}\n\nАвтозапуск и ярлыки также будут удалены.", AppName, opts.Dir),
                        "Удаление " + AppName,
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2);
                    if (confirm != DialogResult.Yes)
                        return 0;
                    int code = Installer.Uninstall(opts, null);
                    if (code == 0)
                    {
                        MessageBox.Show(
                            AppName + " успешно удалён.",
                            "Удаление " + AppName,
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                    return code;
                }

                SetupForm form = new SetupForm(opts);
                Application.Run(form);
                return form.ExitCode;
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine(ex.ToString()); } catch { }
                if (!opts.TestGui)
                {
                    try { MessageBox.Show("Ошибка запуска установщика:\n" + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
                }
                return 1;
            }
        }
    }

    internal sealed class Options
    {
        public string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Program.AppName);
        public bool Silent;
        public bool Uninstall;
        public bool NoLaunch;
        public bool NoTask;
        public bool NoShortcuts;
        public bool TestGui;
        public bool SkipWebView;
        public string Link = "";
        public string TestWebViewExtractPath = "";

        public static Options Parse(string[] args)
        {
            Options o = new Options();
            if (args == null) return o;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = (args[i] ?? "").ToLowerInvariant();
                switch (arg)
                {
                    case "--silent": o.Silent = true; break;
                    case "--uninstall": o.Uninstall = true; break;
                    case "--no-launch": o.NoLaunch = true; break;
                    case "--no-task": o.NoTask = true; break;
                    case "--no-shortcuts": o.NoShortcuts = true; break;
                    case "--test-gui": o.TestGui = true; break;
                    case "--skip-webview": o.SkipWebView = true; break;
                    case "--dir":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                            o.Dir = Path.GetFullPath(args[++i]);
                        break;
                    case "--link":
                        if (i + 1 < args.Length && args[i + 1] != null)
                            o.Link = args[++i].Trim();
                        break;
                    case "--test-webview-extract":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                            o.TestWebViewExtractPath = args[++i];
                        break;
                }
            }
            return o;
        }
    }

    internal sealed class OverlayInfo
    {
        public string ExePath;
        public long StubSize;
        public long PayloadOffset;
        public long PayloadLength;
        public long WebViewOffset;
        public long WebViewLength;
    }

    internal static class OverlayReader
    {
        private const int FooterSize = 48;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("DVPNOVL1");

        public static string GetSelfExePath()
        {
            try
            {
                string loc = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(loc) && File.Exists(loc))
                    return loc;
            }
            catch
            {
            }
            return Application.ExecutablePath;
        }

        public static OverlayInfo ReadSelf()
        {
            string path = GetSelfExePath();
            return ReadFile(path);
        }

        public static OverlayInfo ReadFile(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                return null;

            using (FileStream fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Length < FooterSize)
                    return null;

                fs.Seek(fs.Length - FooterSize, SeekOrigin.Begin);
                byte[] footer = new byte[FooterSize];
                int totalRead = 0;
                while (totalRead < FooterSize)
                {
                    int n = fs.Read(footer, totalRead, FooterSize - totalRead);
                    if (n <= 0) return null;
                    totalRead += n;
                }

                for (int i = 0; i < 8; i++)
                {
                    if (footer[40 + i] != Magic[i])
                        return null;
                }

                long stubSize = BitConverter.ToInt64(footer, 0);
                long payloadOffset = BitConverter.ToInt64(footer, 8);
                long payloadLength = BitConverter.ToInt64(footer, 16);
                long webviewOffset = BitConverter.ToInt64(footer, 24);
                long webviewLength = BitConverter.ToInt64(footer, 32);

                long bodyLimit = fs.Length - FooterSize;
                if (stubSize <= 0 || stubSize > bodyLimit)
                    return null;
                if (payloadOffset < stubSize || payloadLength <= 0 || payloadOffset + payloadLength > bodyLimit)
                    return null;
                if (webviewLength < 0 || (webviewLength > 0 && (webviewOffset < stubSize || webviewOffset + webviewLength > bodyLimit)))
                    return null;

                OverlayInfo info = new OverlayInfo();
                info.ExePath = exePath;
                info.StubSize = stubSize;
                info.PayloadOffset = payloadOffset;
                info.PayloadLength = payloadLength;
                info.WebViewOffset = webviewOffset;
                info.WebViewLength = webviewLength;
                return info;
            }
        }

        public static void CopyRange(FileStream src, long offset, long length, Stream dst)
        {
            src.Seek(offset, SeekOrigin.Begin);
            byte[] buf = new byte[1024 * 256];
            long remaining = length;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buf.Length, remaining);
                int read = src.Read(buf, 0, toRead);
                if (read <= 0)
                    throw new EndOfStreamException("Неожиданный конец файла при чтении встроенного архива.");
                dst.Write(buf, 0, read);
                remaining -= read;
            }
        }

        public static void ExtractWebView(OverlayInfo info, string destPath)
        {
            using (FileStream src = new FileStream(info.ExePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (FileStream dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                CopyRange(src, info.WebViewOffset, info.WebViewLength, dst);
            }
        }

        public static void CopyStub(OverlayInfo info, string destPath)
        {
            using (FileStream src = new FileStream(info.ExePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (FileStream dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                CopyRange(src, 0, info.StubSize, dst);
            }
        }
    }

    internal sealed class SubStream : Stream
    {
        private readonly Stream _base;
        private readonly long _offset;
        private readonly long _length;
        private long _position;

        public SubStream(Stream baseStream, long offset, long length)
        {
            _base = baseStream;
            _offset = offset;
            _length = length;
            _position = 0;
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return _length; } }

        public override long Position
        {
            get { return _position; }
            set
            {
                if (value < 0 || value > _length)
                    throw new ArgumentOutOfRangeException("value");
                _position = value;
            }
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _length - _position;
            if (remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            _base.Seek(_offset + _position, SeekOrigin.Begin);
            int read = _base.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target;
            switch (origin)
            {
                case SeekOrigin.Begin: target = offset; break;
                case SeekOrigin.Current: target = _position + offset; break;
                case SeekOrigin.End: target = _length + offset; break;
                default: throw new ArgumentOutOfRangeException("origin");
            }
            if (target < 0 || target > _length)
                throw new IOException("Выход за границы встроенного потока.");
            _position = target;
            return _position;
        }

        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }

    internal static class Installer
    {
        public static bool IsSupportedVpnLink(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            string[] prefixes = new string[] { "vless://", "vmess://", "trojan://", "ss://", "hy2://", "hysteria2://" };
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (s.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase) && s.Length > prefixes[i].Length + 3)
                    return true;
            }
            return false;
        }

        private static string ExtractServerName(string link)
        {
            int hashIdx = link.IndexOf('#');
            if (hashIdx >= 0 && hashIdx + 1 < link.Length)
            {
                try
                {
                    string frag = Uri.UnescapeDataString(link.Substring(hashIdx + 1)).Trim();
                    if (frag.Length > 0) return frag;
                }
                catch
                {
                }
            }
            try
            {
                Uri uri = new Uri(link);
                if (!string.IsNullOrWhiteSpace(uri.Host))
                    return uri.Host;
            }
            catch
            {
            }
            return "DanyaVPN";
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string BuildSettingsJson(bool hardenDefaults, string link)
        {
            bool hasLink = IsSupportedVpnLink(link);
            string trimmed = hasLink ? link.Trim() : "";
            string name = hasLink ? ExtractServerName(trimmed) : "";

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            if (hasLink)
            {
                sb.AppendLine("  \"Servers\": [");
                sb.AppendLine("    {");
                sb.AppendFormat("      \"Name\": \"{0}\",\r\n", JsonEscape(name));
                sb.AppendFormat("      \"Link\": \"{0}\"\r\n", JsonEscape(trimmed));
                sb.AppendLine("    }");
                sb.AppendLine("  ],");
                sb.AppendFormat("  \"Selected\": \"{0}\",\r\n", JsonEscape(trimmed));
            }
            sb.AppendFormat("  \"Mode\": \"{0}\",\r\n", "noru");
            sb.AppendFormat("  \"BlockIpv6\": {0},\r\n", hardenDefaults ? "true" : "false");
            sb.AppendFormat("  \"KillSwitch\": {0},\r\n", hardenDefaults ? "true" : "false");
            sb.AppendLine("  \"Theme\": \"auto\",");
            sb.AppendLine("  \"AutoUpdates\": true,");
            sb.AppendFormat("  \"WasConnected\": {0}\r\n", hasLink ? "true" : "false");
            sb.Append("}");
            return sb.ToString();
        }

        public static bool HasEvergreenWebView2Registry()
        {
            string[] paths = new string[]
            {
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + Program.WebView2ClientGuid,
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + Program.WebView2ClientGuid
            };
            RegistryKey[] roots = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
            for (int r = 0; r < roots.Length; r++)
            {
                for (int p = 0; p < paths.Length; p++)
                {
                    try
                    {
                        using (RegistryKey key = roots[r].OpenSubKey(paths[p]))
                        {
                            if (key != null)
                            {
                                string pv = key.GetValue("pv") as string;
                                if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0")
                                    return true;
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
            return false;
        }

        public static string FindSystemWebViewFolder()
        {
            string[] roots = new string[]
            {
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("ProgramFiles")
            };
            string bestPath = null;
            Version bestVer = new Version(0, 0);
            for (int i = 0; i < roots.Length; i++)
            {
                string root = roots[i];
                if (string.IsNullOrWhiteSpace(root)) continue;
                string appDir = Path.Combine(root, "Microsoft", "EdgeWebView", "Application");
                if (!Directory.Exists(appDir)) continue;
                try
                {
                    string[] dirs = Directory.GetDirectories(appDir);
                    for (int d = 0; d < dirs.Length; d++)
                    {
                        string dir = dirs[d];
                        if (!File.Exists(Path.Combine(dir, "msedgewebview2.exe"))) continue;
                        string name = Path.GetFileName(dir);
                        Version v;
                        if (!Version.TryParse(name, out v)) v = new Version(0, 0);
                        if (bestPath == null || v > bestVer)
                        {
                            bestVer = v;
                            bestPath = dir;
                        }
                    }
                }
                catch
                {
                }
            }
            return bestPath;
        }

        public static bool IsWebView2Ready()
        {
            return FindSystemWebViewFolder() != null && HasEvergreenWebView2Registry();
        }

        private static void Report(Action<int, string> progress, int pct, string msg)
        {
            if (progress != null) progress(pct, msg);
        }

        private static void InstallWebView2Offline(OverlayInfo overlay, Action<int, string> progress)
        {
            string tempExe = Path.Combine(Path.GetTempPath(), "DanyaVPN-WebView2-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                Report(progress, 8, "Подготовка Microsoft Edge WebView2 Runtime (офлайн)…");
                OverlayReader.ExtractWebView(overlay, tempExe);

                Report(progress, 15, "Установка Microsoft Edge WebView2 Runtime (офлайн, 1–2 мин)…");
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = tempExe;
                psi.Arguments = "/silent /install";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                        throw new IOException("Не удалось запустить установщик WebView2 Runtime.");

                    bool exited = proc.WaitForExit(5 * 60 * 1000);
                    if (!exited)
                    {
                        try { proc.Kill(); } catch { }
                        throw new TimeoutException("Превышено время ожидания установки WebView2 Runtime (5 мин).");
                    }

                    if (proc.ExitCode != 0 && !IsWebView2Ready())
                    {
                        throw new InvalidOperationException(
                            string.Format("Установщик WebView2 завершился с кодом {0}.", proc.ExitCode));
                    }
                }

                Report(progress, 35, "WebView2 Runtime готов.");
            }
            finally
            {
                try
                {
                    if (File.Exists(tempExe))
                        File.Delete(tempExe);
                }
                catch
                {
                }
            }
        }

        public static void Install(Options opts, bool autostart, bool hardenDefaults, bool createShortcuts, Action<int, string> progress)
        {
            string targetDir = Path.GetFullPath(opts.Dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(targetDir) || targetDir.Length < 4)
                throw new InvalidOperationException("Указана недопустимая папка установки.");

            OverlayInfo overlay = OverlayReader.ReadSelf();
            if (overlay == null)
                throw new InvalidOperationException("Встроенный архив программы не найден (повреждён файл установщика).");

            if (!opts.SkipWebView && !IsWebView2Ready())
            {
                if (overlay.WebViewLength > 0)
                    InstallWebView2Offline(overlay, progress);
                else
                    Report(progress, 10, "WebView2 не найден (он не встроен в эту сборку).");
            }

            Report(progress, 38, "Остановка запущенных процессов из целевой папки…");
            StopProcessesInDir(targetDir);
            Directory.CreateDirectory(targetDir);

            Report(progress, 42, "Распаковка файлов DanyaVPN…");
            string prefix = targetDir + Path.DirectorySeparatorChar;
            using (FileStream exeStream = new FileStream(overlay.ExePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (SubStream sub = new SubStream(exeStream, overlay.PayloadOffset, overlay.PayloadLength))
            using (ZipArchive archive = new ZipArchive(sub, ZipArchiveMode.Read))
            {
                int total = Math.Max(1, archive.Entries.Count);
                int done = 0;

                for (int i = 0; i < archive.Entries.Count; i++)
                {
                    ZipArchiveEntry entry = archive.Entries[i];
                    done++;
                    if (string.IsNullOrEmpty(entry.Name))
                        continue;

                    string destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Небезопасный путь в архиве: " + entry.FullName);

                    // Никогда не затираем существующий settings.json при обновлении/повторной установке
                    if (string.Equals(entry.FullName, "settings.json", StringComparison.OrdinalIgnoreCase) && File.Exists(destPath))
                        continue;

                    string parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    entry.ExtractToFile(destPath, true);

                    if (done % 10 == 0 || done == total)
                        Report(progress, 42 + (int)(38.0 * done / total), string.Format("Распаковка ({0}/{1})…", done, total));
                }
            }

            // Стартовые защищённые настройки (+ личная ссылка, если указана) — только если settings.json ещё не существует
            string settingsPath = Path.Combine(targetDir, "settings.json");
            bool wroteLink = false;
            if (!File.Exists(settingsPath) && (hardenDefaults || IsSupportedVpnLink(opts.Link)))
            {
                wroteLink = IsSupportedVpnLink(opts.Link);
                Report(progress, 82, wroteLink ? "Сохранение настроек и вашей ссылки…" : "Применение защищённых настроек по умолчанию…");
                File.WriteAllText(settingsPath, BuildSettingsJson(hardenDefaults, opts.Link), new UTF8Encoding(false));
            }

            // Копируем ТОЛЬКО лёгкий стаб как деинсталлятор (без 370 МБ хвоста)
            string uninstallerPath = Path.Combine(targetDir, "Uninstall-DanyaVPN.exe");
            string selfFull = Path.GetFullPath(overlay.ExePath);
            if (!string.Equals(selfFull, Path.GetFullPath(uninstallerPath), StringComparison.OrdinalIgnoreCase))
            {
                OverlayReader.CopyStub(overlay, uninstallerPath);
            }

            string exePath = Path.Combine(targetDir, "DanyaVPN.exe");

            if (!opts.NoShortcuts || !opts.NoTask)
            {
                Report(progress, 87, "Регистрация деинсталлятора…");
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.UninstallKeyPath))
                {
                    key.SetValue("DisplayName", Program.AppName);
                    key.SetValue("DisplayVersion", Program.AppVersion);
                    key.SetValue("Publisher", Program.AppName);
                    key.SetValue("InstallLocation", targetDir);
                    key.SetValue("DisplayIcon", exePath);
                    key.SetValue("UninstallString", string.Format("\"{0}\" --uninstall --dir \"{1}\"", uninstallerPath, targetDir));
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }

            if (autostart && !opts.NoTask)
            {
                Report(progress, 92, "Настройка автозапуска при входе в Windows…");
                int code = RunSchtasks(string.Format("/Create /TN \"{0}\" /TR \"\\\"{1}\\\" --autostart\" /SC ONLOGON /RL HIGHEST /F", Program.TaskName, exePath));
                if (code != 0)
                    throw new InvalidOperationException(string.Format("Не удалось создать задачу автозапуска (код {0}).", code));
            }

            if (createShortcuts && !opts.NoShortcuts)
            {
                Report(progress, 96, "Создание ярлыков…");
                CreateShortcuts(targetDir, exePath, uninstallerPath);
            }

            if (!opts.NoLaunch && File.Exists(exePath))
            {
                Report(progress, 99, "Запуск DanyaVPN…");
                ProcessStartInfo launch = new ProcessStartInfo(exePath);
                launch.WorkingDirectory = targetDir;
                launch.UseShellExecute = true;
                if (wroteLink)
                    launch.Arguments = "--autostart";
                Process.Start(launch);
            }

            Report(progress, 100, "Готово! DanyaVPN установлен.");
        }

        public static int Uninstall(Options opts, Action<int, string> progress)
        {
            string targetDir = Path.GetFullPath(opts.Dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Report(progress, 15, "Остановка процессов DanyaVPN…");
            StopProcessesInDir(targetDir);

            if (!opts.NoTask)
            {
                Report(progress, 40, "Удаление задачи автозапуска…");
                RunSchtasks(string.Format("/Delete /TN \"{0}\" /F", Program.TaskName));
            }

            if (!opts.NoShortcuts)
            {
                Report(progress, 60, "Удаление ярлыков и записи реестра…");
                TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DanyaVPN.lnk"));
                string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", Program.AppName);
                TryDeleteDir(startMenuDir);
            }

            if (!opts.NoShortcuts || !opts.NoTask)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(Program.UninstallKeyPath, false); } catch { }
            }

            Report(progress, 85, "Удаление файлов…");
            string selfPath = OverlayReader.GetSelfExePath();
            bool runningFromTarget = !string.IsNullOrEmpty(selfPath) &&
                Path.GetFullPath(selfPath).StartsWith(targetDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            if (Directory.Exists(targetDir))
            {
                if (runningFromTarget)
                {
                    string cmd = string.Format("ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{0}\"", targetDir);
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + cmd + "\"");
                    psi.CreateNoWindow = true;
                    psi.UseShellExecute = false;
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                    Process.Start(psi);
                }
                else
                {
                    TryDeleteDir(targetDir);
                }
            }

            Report(progress, 100, "Удаление завершено.");
            return 0;
        }

        private static void StopProcessesInDir(string targetDir)
        {
            string prefix = targetDir + Path.DirectorySeparatorChar;
            string[] names = new string[] { "DanyaVPN", "xray" };
            for (int n = 0; n < names.Length; n++)
            {
                Process[] procs = Process.GetProcessesByName(names[n]);
                for (int i = 0; i < procs.Length; i++)
                {
                    Process p = procs[i];
                    try
                    {
                        string file = p.MainModule != null ? p.MainModule.FileName : null;
                        if (!string.IsNullOrEmpty(file) && Path.GetFullPath(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(4000);
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
        }

        private static int RunSchtasks(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit(10000);
                return p.ExitCode;
            }
        }

        private static void SaveLink(dynamic shell, string lnkPath, string target, string args, string workDir, string icon)
        {
            string dir = Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = target;
            sc.Arguments = args;
            sc.WorkingDirectory = workDir;
            sc.IconLocation = icon;
            sc.Save();
            Marshal.ReleaseComObject(sc);
        }

        private static void CreateShortcuts(string targetDir, string exePath, string uninstallerPath)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType);
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                SaveLink(shell, Path.Combine(desktop, "DanyaVPN.lnk"), exePath, "", targetDir, exePath);

                string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", Program.AppName);
                SaveLink(shell, Path.Combine(smDir, "DanyaVPN.lnk"), exePath, "", targetDir, exePath);
                SaveLink(shell, Path.Combine(smDir, "Удалить DanyaVPN.lnk"), uninstallerPath, string.Format("--uninstall --dir \"{0}\"", targetDir), targetDir, uninstallerPath);
            }
            finally
            {
                Marshal.ReleaseComObject(shell);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }
    }

    internal sealed class SetupForm : Form
    {
        public int ExitCode = 0;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style &= ~0x00C00000; // remove WS_CAPTION
                cp.Style |= 0x00800000;  // keep thin WS_BORDER
                return cp;
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
                int round = 2;
                DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            }
            catch
            {
            }
        }

        private void DragWindow()
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, 2, 0);
        }

        private static readonly Color Bg = Color.FromArgb(0x0A, 0x0D, 0x13);
        private static readonly Color Card = Color.FromArgb(0x17, 0x1E, 0x29);
        private static readonly Color TextMain = Color.FromArgb(0xED, 0xF2, 0xF7);
        private static readonly Color TextMuted = Color.FromArgb(0xA2, 0xAE, 0xBD);
        private static readonly Color Accent = Color.FromArgb(0x3D, 0xE4, 0xAF);

        private readonly Options _opts;
        private readonly TextBox _dirBox;
        private readonly Button _browseBtn;
        private readonly TextBox _linkBox;
        private readonly Button _pasteBtn;
        private readonly Label _linkHint;
        private readonly CheckBox _chkAuto;
        private readonly CheckBox _chkHarden;
        private readonly CheckBox _chkShortcuts;
        private readonly ProgressBar _bar;
        private readonly Label _status;
        private readonly Button _installBtn;
        private readonly Button _closeBtn;

        private Button MakeTopBtn(string glyph, Color hover, Action onClick)
        {
            Button b = new Button();
            b.Text = glyph;
            b.Dock = DockStyle.Right;
            b.Width = 44;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Bg;
            b.ForeColor = Color.FromArgb(0xDC, 0xE7, 0xF3);
            b.Font = new Font("Segoe UI", 9.5f);
            b.TabStop = false;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = hover;
            b.Click += delegate { onClick(); };
            return b;
        }

        private static CheckBox MakeCheck(string text, int top, bool isChecked)
        {
            CheckBox cb = new CheckBox();
            cb.Text = text;
            cb.Checked = isChecked;
            cb.Location = new Point(16, top);
            cb.Size = new Size(480, 32);
            cb.ForeColor = TextMain;
            cb.BackColor = Card;
            return cb;
        }

        public SetupForm(Options opts)
        {
            _opts = opts;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            Text = string.Format("Установка {0} {1}", Program.AppName, Program.AppVersion);
            ClientSize = new Size(560, 536);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Bg;
            ForeColor = TextMain;
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Panel topBar = new Panel();
            topBar.Dock = DockStyle.Top;
            topBar.Height = 36;
            topBar.BackColor = Bg;

            Panel topLine = new Panel();
            topLine.Dock = DockStyle.Bottom;
            topLine.Height = 1;
            topLine.BackColor = Color.FromArgb(0x22, 0x2A, 0x38);

            Label topTitle = new Label();
            topTitle.Text = Text;
            topTitle.AutoSize = false;
            topTitle.Dock = DockStyle.Fill;
            topTitle.ForeColor = TextMuted;
            topTitle.Font = new Font("Segoe UI", 9f);
            topTitle.TextAlign = ContentAlignment.MiddleLeft;
            topTitle.Padding = new Padding(14, 0, 0, 0);

            topBar.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) DragWindow(); };
            topTitle.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) DragWindow(); };

            Button winClose = MakeTopBtn("✕", Color.FromArgb(0xC4, 0x2B, 0x38), delegate { if (_closeBtn.Enabled) Close(); });
            Button winMin = MakeTopBtn("—", Color.FromArgb(0x22, 0x2A, 0x38), delegate { WindowState = FormWindowState.Minimized; });
            topBar.Controls.Add(topTitle);
            topBar.Controls.Add(winMin);
            topBar.Controls.Add(winClose);
            topBar.Controls.Add(topLine);

            Label title = new Label();
            title.Text = string.Format("{0} {1}", Program.AppName, Program.AppVersion);
            title.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            title.ForeColor = TextMain;
            title.Location = new Point(24, 52);
            title.AutoSize = true;

            OverlayInfo ov = OverlayReader.ReadSelf();
            bool hasOfflineWebView = ov != null && ov.WebViewLength > 0;
            Label subtitle = new Label();
            subtitle.Text = hasOfflineWebView
                ? "Полностью автономная установка (WebView2 встроен, работает без интернета)"
                : "Автоматическая установка с защищёнными настройками по умолчанию";
            subtitle.ForeColor = TextMuted;
            subtitle.Location = new Point(26, 84);
            subtitle.Size = new Size(510, 20);

            Panel panel = new Panel();
            panel.BackColor = Card;
            panel.Location = new Point(24, 114);
            panel.Size = new Size(512, 304);

            Label dirLabel = new Label();
            dirLabel.Text = "Папка установки:";
            dirLabel.ForeColor = TextMuted;
            dirLabel.Location = new Point(16, 14);
            dirLabel.AutoSize = true;

            _dirBox = new TextBox();
            _dirBox.Text = opts.Dir;
            _dirBox.Location = new Point(16, 36);
            _dirBox.Size = new Size(388, 26);
            _dirBox.BackColor = Bg;
            _dirBox.ForeColor = TextMain;
            _dirBox.BorderStyle = BorderStyle.FixedSingle;

            _browseBtn = new Button();
            _browseBtn.Text = "Обзор…";
            _browseBtn.Location = new Point(412, 34);
            _browseBtn.Size = new Size(84, 30);
            _browseBtn.FlatStyle = FlatStyle.Flat;
            _browseBtn.BackColor = Bg;
            _browseBtn.ForeColor = TextMain;
            _browseBtn.FlatAppearance.BorderColor = Color.FromArgb(0x33, 0x41, 0x55);
            _browseBtn.Click += delegate
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = _dirBox.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        _dirBox.Text = dlg.SelectedPath;
                }
            };

            Label linkLabel = new Label();
            linkLabel.Text = "Ссылка VPN (необязательно — vless, vmess, trojan, ss, hy2):";
            linkLabel.ForeColor = TextMuted;
            linkLabel.Location = new Point(16, 78);
            linkLabel.AutoSize = true;

            _linkBox = new TextBox();
            _linkBox.Location = new Point(16, 100);
            _linkBox.Size = new Size(388, 26);
            _linkBox.BackColor = Bg;
            _linkBox.ForeColor = TextMain;
            _linkBox.BorderStyle = BorderStyle.FixedSingle;

            _pasteBtn = new Button();
            _pasteBtn.Text = "Вставить";
            _pasteBtn.Location = new Point(412, 98);
            _pasteBtn.Size = new Size(84, 30);
            _pasteBtn.FlatStyle = FlatStyle.Flat;
            _pasteBtn.BackColor = Bg;
            _pasteBtn.ForeColor = TextMain;
            _pasteBtn.FlatAppearance.BorderColor = Color.FromArgb(0x33, 0x41, 0x55);
            _pasteBtn.Click += delegate
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        string clip = Clipboard.GetText().Trim();
                        _linkBox.Text = clip;
                        UpdateLinkHint(false);
                    }
                }
                catch
                {
                }
            };

            _linkHint = new Label();
            _linkHint.ForeColor = TextMuted;
            _linkHint.Font = new Font("Segoe UI", 8.5f);
            _linkHint.Location = new Point(16, 130);
            _linkHint.Size = new Size(480, 18);
            _linkHint.Text = "Если вставить ссылку сейчас — VPN подключится сразу после установки.";

            _chkAuto = MakeCheck("Запускать вместе с Windows (без окна UAC)", 162, true);
            _chkHarden = MakeCheck("Включить защиту сразу (Kill Switch, блок IPv6, «Кроме РФ»)", 202, true);
            _chkShortcuts = MakeCheck("Создать ярлыки на Рабочем столе и в меню «Пуск»", 248, true);

            panel.Controls.Add(dirLabel);
            panel.Controls.Add(_dirBox);
            panel.Controls.Add(_browseBtn);
            panel.Controls.Add(linkLabel);
            panel.Controls.Add(_linkBox);
            panel.Controls.Add(_pasteBtn);
            panel.Controls.Add(_linkHint);
            panel.Controls.Add(_chkAuto);
            panel.Controls.Add(_chkHarden);
            panel.Controls.Add(_chkShortcuts);

            _bar = new ProgressBar();
            _bar.Location = new Point(24, 432);
            _bar.Size = new Size(512, 14);
            _bar.Minimum = 0;
            _bar.Maximum = 100;

            _status = new Label();
            _status.Text = "Готово к установке.";
            _status.ForeColor = TextMuted;
            _status.Location = new Point(24, 452);
            _status.Size = new Size(512, 22);

            _installBtn = new Button();
            _installBtn.Text = "Установить";
            _installBtn.Location = new Point(316, 484);
            _installBtn.Size = new Size(124, 34);
            _installBtn.FlatStyle = FlatStyle.Flat;
            _installBtn.BackColor = Accent;
            _installBtn.ForeColor = Color.FromArgb(0x04, 0x19, 0x12);
            _installBtn.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _installBtn.FlatAppearance.BorderSize = 0;
            _installBtn.Click += async delegate { await RunInstallAsync(); };

            _closeBtn = new Button();
            _closeBtn.Text = "Закрыть";
            _closeBtn.Location = new Point(448, 484);
            _closeBtn.Size = new Size(88, 34);
            _closeBtn.FlatStyle = FlatStyle.Flat;
            _closeBtn.BackColor = Card;
            _closeBtn.ForeColor = TextMain;
            _closeBtn.FlatAppearance.BorderColor = Color.FromArgb(0x33, 0x41, 0x55);
            _closeBtn.Click += delegate { Close(); };

            Controls.Add(title);
            Controls.Add(subtitle);
            Controls.Add(panel);
            Controls.Add(_bar);
            Controls.Add(_status);
            Controls.Add(_installBtn);
            Controls.Add(_closeBtn);
            Controls.Add(topBar);

            if (!string.IsNullOrEmpty(opts.Link))
            {
                _linkBox.Text = opts.Link;
                UpdateLinkHint(false);
            }
            else if (!opts.TestGui)
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        string clip = Clipboard.GetText().Trim();
                        if (Installer.IsSupportedVpnLink(clip))
                        {
                            _linkBox.Text = clip;
                            UpdateLinkHint(true);
                        }
                    }
                }
                catch
                {
                }
            }

            _linkBox.TextChanged += delegate { UpdateLinkHint(false); };

            if (opts.TestGui)
            {
                Shown += async delegate
                {
                    try
                    {
                        ValidateLayout(this);
                        ValidateLayout(panel);
                    }
                    catch (Exception ex)
                    {
                        try { Console.Error.WriteLine(ex.Message); } catch { }
                        ExitCode = 2;
                    }
                    await Task.Delay(300);
                    Close();
                };
            }
        }

        private static void ValidateLayout(Control container)
        {
            for (int i = 0; i < container.Controls.Count; i++)
            {
                Control c = container.Controls[i];
                if (c.Dock != DockStyle.None) continue;
                if (c.Right > container.ClientSize.Width + 1 || c.Bottom > container.ClientSize.Height + 1)
                {
                    throw new InvalidOperationException(
                        string.Format("Элемент '{0}' выходит за границы '{1}': ({2},{3}) > ({4},{5})",
                            c.Text, container.GetType().Name, c.Right, c.Bottom,
                            container.ClientSize.Width, container.ClientSize.Height));
                }
            }
        }

        private void UpdateLinkHint(bool fromClipboard)
        {
            string val = (_linkBox.Text ?? "").Trim();
            if (val.Length == 0)
            {
                _linkHint.ForeColor = TextMuted;
                _linkHint.Text = "Если вставить ссылку сейчас — VPN подключится сразу после установки.";
            }
            else if (Installer.IsSupportedVpnLink(val))
            {
                _linkHint.ForeColor = Accent;
                _linkHint.Text = fromClipboard
                    ? "Ссылка автоматически подхвачена из буфера обмена"
                    : "Ссылка распознана — сервер будет добавлен автоматически.";
            }
            else
            {
                _linkHint.ForeColor = Color.FromArgb(0xF2, 0xB3, 0x3D);
                _linkHint.Text = "Не распознано. Поддерживаются vless://, vmess://, trojan://, ss://, hy2://.";
            }
        }

        private void SetControlsEnabled(bool enabled)
        {
            _installBtn.Enabled = enabled;
            _closeBtn.Enabled = enabled;
            _dirBox.Enabled = enabled;
            _browseBtn.Enabled = enabled;
            _linkBox.Enabled = enabled;
            _pasteBtn.Enabled = enabled;
            _chkAuto.Enabled = enabled;
            _chkHarden.Enabled = enabled;
            _chkShortcuts.Enabled = enabled;
        }

        private async Task RunInstallAsync()
        {
            string linkVal = (_linkBox.Text ?? "").Trim();
            if (linkVal.Length > 0 && !Installer.IsSupportedVpnLink(linkVal))
            {
                MessageBox.Show(
                    this,
                    "В поле ссылки указан неподдерживаемый формат.\nОчистите поле или вставьте ссылку vless://, vmess://, trojan://, ss:// или hy2://.",
                    Program.AppName,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            SetControlsEnabled(false);

            _opts.Dir = _dirBox.Text.Trim();
            _opts.Link = linkVal;
            bool autostart = _chkAuto.Checked;
            bool harden = _chkHarden.Checked;
            bool shortcuts = _chkShortcuts.Checked;

            try
            {
                await Task.Run(delegate
                {
                    Installer.Install(_opts, autostart, harden, shortcuts, delegate(int pct, string msg)
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action(delegate
                            {
                                _bar.Value = Math.Max(0, Math.Min(100, pct));
                                _status.Text = msg;
                            }));
                        }
                    });
                });
                _status.ForeColor = Accent;
                _closeBtn.Text = "Готово";
                _closeBtn.Enabled = true;
            }
            catch (Exception ex)
            {
                _status.ForeColor = Color.FromArgb(0xFF, 0x7A, 0x7A);
                _status.Text = "Ошибка установки: " + ex.Message;
                SetControlsEnabled(true);
                MessageBox.Show(this, ex.Message, "Ошибка установки", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
