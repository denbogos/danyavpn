using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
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

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void EnablePerMonitorDpi()
        {
            try
            {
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
        public string Link = "";
        public string Screenshot = "";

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
                    case "--dir":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                            o.Dir = Path.GetFullPath(args[++i]);
                        break;
                    case "--link":
                        if (i + 1 < args.Length && args[i + 1] != null)
                            o.Link = args[++i].Trim();
                        break;
                    case "--screenshot":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                            o.Screenshot = args[++i].Trim();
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
            string[] prefixes = new string[] { "vless://", "vmess://", "trojan://", "ss://" };
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (s.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase) && s.Length > prefixes[i].Length + 3)
                    return true;
            }
            return false;
        }

        public static string DescribeVpnLink(string raw)
        {
            string s = (raw ?? "").Trim();
            string proto = "VPN";
            if (s.StartsWith("vless://", StringComparison.OrdinalIgnoreCase)) proto = "VLESS";
            else if (s.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase)) proto = "VMess";
            else if (s.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase)) proto = "Trojan";
            else if (s.StartsWith("ss://", StringComparison.OrdinalIgnoreCase)) proto = "Shadowsocks";

            List<string> parts = new List<string>();
            parts.Add(proto);

            string lower = s.ToLowerInvariant();
            if (lower.Contains("security=reality")) parts.Add("Reality");
            else if (lower.Contains("security=tls")) parts.Add("TLS");

            if (lower.Contains("type=xhttp")) parts.Add("XHTTP");
            else if (lower.Contains("type=ws")) parts.Add("WS");
            else if (lower.Contains("type=grpc")) parts.Add("gRPC");

            string name = ExtractServerName(s);
            if (!string.IsNullOrEmpty(name))
            {
                if (name.Length > 30) name = name.Substring(0, 29) + "…";
                parts.Add(name);
            }
            return string.Join(" · ", parts.ToArray());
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
            return "";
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
            if (string.IsNullOrEmpty(name)) name = "DanyaVPN";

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

        public static bool IsExistingInstall(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                string full = Path.GetFullPath(dir);
                return File.Exists(Path.Combine(full, "DanyaVPN.exe"))
                    || File.Exists(Path.Combine(full, "settings.json"));
            }
            catch
            {
                return false;
            }
        }

        private static void Report(Action<int, string> progress, int pct, string msg)
        {
            if (progress != null) progress(pct, msg);
        }

        private static void TryDeleteEmptyDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                    Directory.Delete(dir, false);
            }
            catch
            {
            }
        }

        private static void CleanupLegacyWebView(string targetDir)
        {
            TryDeleteDir(Path.Combine(targetDir, "wwwroot"));
            TryDeleteDir(Path.Combine(targetDir, "webview"));
            TryDeleteFile(Path.Combine(targetDir, "WebView2Loader.dll"));
            try
            {
                string[] legacyDlls = Directory.GetFiles(targetDir, "Microsoft.Web.WebView2.*.dll");
                for (int i = 0; i < legacyDlls.Length; i++)
                    TryDeleteFile(legacyDlls[i]);
            }
            catch
            {
            }

            string runtimesDir = Path.Combine(targetDir, "runtimes");
            if (Directory.Exists(runtimesDir))
            {
                try
                {
                    string[] winDirs = Directory.GetDirectories(runtimesDir, "win-*");
                    for (int i = 0; i < winDirs.Length; i++)
                    {
                        string nativeDir = Path.Combine(winDirs[i], "native");
                        TryDeleteFile(Path.Combine(nativeDir, "WebView2Loader.dll"));
                        TryDeleteEmptyDir(nativeDir);
                        TryDeleteEmptyDir(winDirs[i]);
                    }
                    TryDeleteEmptyDir(runtimesDir);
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

            Report(progress, 10, "Остановка запущенных процессов из целевой папки…");
            StopProcessesInDir(targetDir);
            Directory.CreateDirectory(targetDir);

            Report(progress, 15, "Очистка устаревших файлов WebView2…");
            CleanupLegacyWebView(targetDir);

            Report(progress, 20, "Распаковка файлов DanyaVPN…");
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

                    if (string.Equals(entry.FullName, "settings.json", StringComparison.OrdinalIgnoreCase) && File.Exists(destPath))
                        continue;

                    string parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    entry.ExtractToFile(destPath, true);

                    if (done % 10 == 0 || done == total)
                        Report(progress, 20 + (int)(60.0 * done / total), string.Format("Распаковка ({0}/{1})…", done, total));
                }
            }

            string settingsPath = Path.Combine(targetDir, "settings.json");
            bool wroteLink = false;
            if (!File.Exists(settingsPath) && (hardenDefaults || IsSupportedVpnLink(opts.Link)))
            {
                wroteLink = IsSupportedVpnLink(opts.Link);
                Report(progress, 82, wroteLink ? "Сохранение настроек и вашей ссылки…" : "Применение защищённых настроек по умолчанию…");
                File.WriteAllText(settingsPath, BuildSettingsJson(hardenDefaults, opts.Link), new UTF8Encoding(false));
            }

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
                int code = CreateAutostartTask(Program.TaskName, exePath, targetDir);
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

        private static string BuildAutostartTaskXml(string taskName, string exePath, string workDir, string sid)
        {
            string task = SecurityElement.Escape(taskName);
            string exe = SecurityElement.Escape(exePath);
            string dir = SecurityElement.Escape(workDir);
            string user = SecurityElement.Escape(sid);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <RegistrationInfo>");
            sb.AppendLine("    <Description>DanyaVPN autostart</Description>");
            sb.AppendFormat("    <URI>\\{0}</URI>", task);
            sb.AppendLine();
            sb.AppendLine("  </RegistrationInfo>");
            sb.AppendLine("  <Triggers>");
            sb.AppendLine("    <LogonTrigger>");
            sb.AppendLine("      <Enabled>true</Enabled>");
            sb.AppendFormat("      <UserId>{0}</UserId>", user);
            sb.AppendLine();
            sb.AppendLine("      <Delay>PT5S</Delay>");
            sb.AppendLine("    </LogonTrigger>");
            sb.AppendLine("  </Triggers>");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            sb.AppendFormat("      <UserId>{0}</UserId>", user);
            sb.AppendLine();
            sb.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            sb.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
            sb.AppendLine("    <StartWhenAvailable>true</StartWhenAvailable>");
            sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.AppendLine("    <IdleSettings>");
            sb.AppendLine("      <StopOnIdleEnd>false</StopOnIdleEnd>");
            sb.AppendLine("      <RestartOnIdle>false</RestartOnIdle>");
            sb.AppendLine("    </IdleSettings>");
            sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.AppendLine("    <Enabled>true</Enabled>");
            sb.AppendLine("    <Hidden>false</Hidden>");
            sb.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
            sb.AppendLine("    <WakeToRun>false</WakeToRun>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <Priority>7</Priority>");
            sb.AppendLine("    <RestartOnFailure>");
            sb.AppendLine("      <Interval>PT1M</Interval>");
            sb.AppendLine("      <Count>3</Count>");
            sb.AppendLine("    </RestartOnFailure>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendFormat("      <Command>{0}</Command>", exe);
            sb.AppendLine();
            sb.AppendLine("      <Arguments>--autostart</Arguments>");
            sb.AppendFormat("      <WorkingDirectory>{0}</WorkingDirectory>", dir);
            sb.AppendLine();
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        private static int CreateAutostartTask(string taskName, string exePath, string workDir)
        {
            WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string sid = (identity != null && identity.User != null) ? identity.User.Value : null;
            if (string.IsNullOrEmpty(sid))
                throw new InvalidOperationException("Не удалось определить SID текущего пользователя.");

            string xmlPath = Path.Combine(Path.GetTempPath(), "danyavpn-setup-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(xmlPath, BuildAutostartTaskXml(taskName, exePath, workDir, sid), Encoding.Unicode);
                return RunSchtasks(string.Format("/Create /TN \"{0}\" /XML \"{1}\" /F", taskName, xmlPath));
            }
            finally
            {
                try
                {
                    if (File.Exists(xmlPath))
                        File.Delete(xmlPath);
                }
                catch
                {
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

    internal static class GdiHelper
    {
        public static GraphicsPath RoundedRect(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            if (d <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            Rectangle arc = new Rectangle(rect.Location, new Size(d, d));
            path.AddArc(arc, 180, 90);
            arc.X = rect.Right - d;
            path.AddArc(arc, 270, 90);
            arc.Y = rect.Bottom - d;
            path.AddArc(arc, 0, 90);
            arc.X = rect.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class RoundedPanel : Panel
    {
        public int CornerRadius = 14;
        public Color FillColor = Color.FromArgb(0x10, 0x19, 0x1F);
        public Color BorderColor = Color.FromArgb(0x20, 0x32, 0x38);

        public RoundedPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            using (GraphicsPath path = GdiHelper.RoundedRect(rect, CornerRadius))
            using (SolidBrush fill = new SolidBrush(FillColor))
            using (Pen pen = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    internal sealed class EmeraldProgressBar : Control
    {
        private int _value;
        public int Value
        {
            get { return _value; }
            set
            {
                int clamped = Math.Max(0, Math.Min(100, value));
                if (_value != clamped)
                {
                    _value = clamped;
                    Invalidate();
                }
            }
        }

        public EmeraldProgressBar()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int r = Math.Max(2, Height / 2);
            Rectangle trackRect = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            using (GraphicsPath trackPath = GdiHelper.RoundedRect(trackRect, r))
            using (SolidBrush trackBrush = new SolidBrush(Color.FromArgb(0x1A, 0x25, 0x2E)))
            {
                e.Graphics.FillPath(trackBrush, trackPath);
            }

            if (_value > 0)
            {
                int fillW = Math.Max(Height, (int)Math.Round(trackRect.Width * (_value / 100.0)));
                if (fillW > trackRect.Width) fillW = trackRect.Width;
                Rectangle fillRect = new Rectangle(0, 0, fillW, trackRect.Height);
                using (GraphicsPath fillPath = GdiHelper.RoundedRect(fillRect, r))
                using (LinearGradientBrush fillBrush = new LinearGradientBrush(fillRect, Color.FromArgb(0x1F, 0xAE, 0x7C), Color.FromArgb(0x3D, 0xE4, 0xAF), LinearGradientMode.Horizontal))
                {
                    e.Graphics.FillPath(fillBrush, fillPath);
                }
            }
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
                int border = 0x0032351F;
                DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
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

        private static readonly Color BgTop = Color.FromArgb(0x0F, 0x38, 0x2F);
        private static readonly Color BgMid = Color.FromArgb(0x08, 0x0F, 0x13);
        private static readonly Color BgBot = Color.FromArgb(0x07, 0x10, 0x0E);
        private static readonly Color TopBarBg = Color.FromArgb(0x09, 0x14, 0x16);
        private static readonly Color Card = Color.FromArgb(0x10, 0x19, 0x1F);
        private static readonly Color InputBg = Color.FromArgb(0x07, 0x0C, 0x10);
        private static readonly Color TextMain = Color.FromArgb(0xED, 0xF2, 0xF7);
        private static readonly Color TextMuted = Color.FromArgb(0x9B, 0xA8, 0xB8);
        private static readonly Color Accent = Color.FromArgb(0x3D, 0xE4, 0xAF);
        private static readonly Color AccentBg = Color.FromArgb(0x18, 0x45, 0x3B);
        private static readonly Color BorderLine = Color.FromArgb(0x20, 0x32, 0x38);
        private static readonly Color Warn = Color.FromArgb(0xF2, 0xB3, 0x3D);

        private readonly Options _opts;
        private readonly TextBox _dirBox;
        private readonly Button _browseBtn;
        private readonly Label _modeBadge;
        private readonly TextBox _linkBox;
        private readonly Button _pasteBtn;
        private readonly Button _clearBtn;
        private readonly Label _linkHint;
        private readonly CheckBox _chkAuto;
        private readonly CheckBox _chkHarden;
        private readonly CheckBox _chkShortcuts;
        private readonly EmeraldProgressBar _bar;
        private readonly Label _status;
        private readonly Label _pctLabel;
        private readonly Button _installBtn;
        private readonly Button _closeBtn;
        private bool _isUpdateMode;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Rectangle r = ClientRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;
            using (LinearGradientBrush bg = new LinearGradientBrush(r, BgTop, BgBot, 42f))
            {
                ColorBlend blend = new ColorBlend(3);
                blend.Colors = new Color[] { BgTop, BgMid, BgBot };
                blend.Positions = new float[] { 0f, 0.48f, 1f };
                bg.InterpolationColors = blend;
                e.Graphics.FillRectangle(bg, r);
            }
            using (Pen border = new Pen(Color.FromArgb(0x1F, 0x35, 0x32), 1f))
            {
                e.Graphics.DrawRectangle(border, 0, 0, r.Width - 1, r.Height - 1);
            }
        }

        private Button MakeTopBtn(string glyph, Color hover, Action onClick)
        {
            Button b = new Button();
            b.Text = glyph;
            b.Dock = DockStyle.Right;
            b.Width = 44;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = TopBarBg;
            b.ForeColor = TextMain;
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
            cb.Size = new Size(480, 28);
            cb.ForeColor = TextMain;
            cb.BackColor = Card;
            return cb;
        }

        private static void PaintBrandGlyph(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(Accent, 3.0f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                e.Graphics.DrawLine(p, 3f, 11f, 10f, 4f);
                e.Graphics.DrawLine(p, 5f, 16f, 16f, 5f);
                e.Graphics.DrawLine(p, 10f, 19f, 20f, 9f);
            }
        }

        public SetupForm(Options opts)
        {
            _opts = opts;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            Text = string.Format("Установка {0} {1}", Program.AppName, Program.AppVersion);
            ClientSize = new Size(560, 560);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgMid;
            ForeColor = TextMain;
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Panel topBar = new Panel();
            topBar.Dock = DockStyle.Top;
            topBar.Height = 40;
            topBar.BackColor = TopBarBg;

            Panel topLine = new Panel();
            topLine.Dock = DockStyle.Bottom;
            topLine.Height = 1;
            topLine.BackColor = BorderLine;

            PictureBox logo = new PictureBox();
            logo.Location = new Point(14, 9);
            logo.Size = new Size(22, 22);
            logo.BackColor = TopBarBg;
            logo.Paint += PaintBrandGlyph;

            Label topTitle = new Label();
            topTitle.Text = Text;
            topTitle.AutoSize = true;
            topTitle.Location = new Point(42, 11);
            topTitle.ForeColor = TextMain;
            topTitle.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);

            Label pill = new Label();
            pill.Text = "Автономно · без UAC";
            pill.AutoSize = true;
            pill.Location = new Point(236, 11);
            pill.Padding = new Padding(6, 1, 6, 1);
            pill.BackColor = AccentBg;
            pill.ForeColor = Accent;
            pill.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);

            topBar.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) DragWindow(); };
            topTitle.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) DragWindow(); };

            Button winClose = MakeTopBtn("✕", Color.FromArgb(0xC4, 0x2B, 0x38), delegate { if (_closeBtn.Enabled) Close(); });
            Button winMin = MakeTopBtn("—", Color.FromArgb(0x1E, 0x2D, 0x33), delegate { WindowState = FormWindowState.Minimized; });
            topBar.Controls.Add(logo);
            topBar.Controls.Add(topTitle);
            topBar.Controls.Add(pill);
            topBar.Controls.Add(winMin);
            topBar.Controls.Add(winClose);
            topBar.Controls.Add(topLine);

            Label title = new Label();
            title.Text = string.Format("{0} {1}", Program.AppName, Program.AppVersion);
            title.Font = new Font("Segoe UI", 17f, FontStyle.Bold);
            title.ForeColor = TextMain;
            title.BackColor = Color.Transparent;
            title.Location = new Point(24, 54);
            title.AutoSize = true;

            Label subtitle = new Label();
            subtitle.Text = "Emerald Atlas · защищённые настройки, Split-DNS и автозапуск";
            subtitle.ForeColor = TextMuted;
            subtitle.BackColor = Color.Transparent;
            subtitle.Location = new Point(26, 88);
            subtitle.Size = new Size(510, 20);

            RoundedPanel panel = new RoundedPanel();
            panel.CornerRadius = 14;
            panel.FillColor = Card;
            panel.BorderColor = BorderLine;
            panel.BackColor = Color.Transparent;
            panel.Location = new Point(24, 118);
            panel.Size = new Size(512, 326);

            Label dirLabel = new Label();
            dirLabel.Text = "Папка установки:";
            dirLabel.ForeColor = TextMuted;
            dirLabel.BackColor = Card;
            dirLabel.Location = new Point(16, 14);
            dirLabel.AutoSize = true;

            _dirBox = new TextBox();
            _dirBox.Text = opts.Dir;
            _dirBox.Location = new Point(16, 36);
            _dirBox.Size = new Size(388, 26);
            _dirBox.BackColor = InputBg;
            _dirBox.ForeColor = TextMain;
            _dirBox.BorderStyle = BorderStyle.FixedSingle;

            _browseBtn = new Button();
            _browseBtn.Text = "Обзор…";
            _browseBtn.Location = new Point(412, 34);
            _browseBtn.Size = new Size(84, 30);
            _browseBtn.FlatStyle = FlatStyle.Flat;
            _browseBtn.BackColor = InputBg;
            _browseBtn.ForeColor = TextMain;
            _browseBtn.FlatAppearance.BorderColor = BorderLine;
            _browseBtn.Click += delegate
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = _dirBox.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        _dirBox.Text = dlg.SelectedPath;
                }
            };

            _modeBadge = new Label();
            _modeBadge.Location = new Point(16, 68);
            _modeBadge.Size = new Size(480, 20);
            _modeBadge.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _modeBadge.BackColor = Card;
            _modeBadge.ForeColor = TextMuted;

            Label linkLabel = new Label();
            linkLabel.Text = "Ссылка сервера (необязательно — vless, vmess, trojan, ss):";
            linkLabel.ForeColor = TextMuted;
            linkLabel.BackColor = Card;
            linkLabel.Location = new Point(16, 98);
            linkLabel.AutoSize = true;

            _linkBox = new TextBox();
            _linkBox.Location = new Point(16, 120);
            _linkBox.Size = new Size(350, 26);
            _linkBox.BackColor = InputBg;
            _linkBox.ForeColor = TextMain;
            _linkBox.BorderStyle = BorderStyle.FixedSingle;

            _clearBtn = new Button();
            _clearBtn.Text = "✕";
            _clearBtn.Location = new Point(372, 118);
            _clearBtn.Size = new Size(32, 30);
            _clearBtn.FlatStyle = FlatStyle.Flat;
            _clearBtn.BackColor = InputBg;
            _clearBtn.ForeColor = TextMuted;
            _clearBtn.FlatAppearance.BorderColor = BorderLine;
            _clearBtn.Click += delegate
            {
                _linkBox.Text = "";
                UpdateLinkHint(false);
            };

            _pasteBtn = new Button();
            _pasteBtn.Text = "Вставить";
            _pasteBtn.Location = new Point(412, 118);
            _pasteBtn.Size = new Size(84, 30);
            _pasteBtn.FlatStyle = FlatStyle.Flat;
            _pasteBtn.BackColor = AccentBg;
            _pasteBtn.ForeColor = Accent;
            _pasteBtn.FlatAppearance.BorderColor = Color.FromArgb(0x2B, 0x7A, 0x62);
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
            _linkHint.BackColor = Card;
            _linkHint.Font = new Font("Segoe UI", 8.5f);
            _linkHint.Location = new Point(16, 152);
            _linkHint.Size = new Size(480, 20);

            Panel divider = new Panel();
            divider.Location = new Point(16, 180);
            divider.Size = new Size(480, 1);
            divider.BackColor = BorderLine;

            _chkAuto = MakeCheck("Запускать вместе с Windows (без окна UAC)", 194, true);
            _chkHarden = MakeCheck("Включить защиту сразу (Kill Switch, блок IPv6, «Кроме РФ»)", 230, true);
            _chkShortcuts = MakeCheck("Создать ярлыки на Рабочем столе и в меню «Пуск»", 266, true);

            panel.Controls.Add(dirLabel);
            panel.Controls.Add(_dirBox);
            panel.Controls.Add(_browseBtn);
            panel.Controls.Add(_modeBadge);
            panel.Controls.Add(linkLabel);
            panel.Controls.Add(_linkBox);
            panel.Controls.Add(_clearBtn);
            panel.Controls.Add(_pasteBtn);
            panel.Controls.Add(_linkHint);
            panel.Controls.Add(divider);
            panel.Controls.Add(_chkAuto);
            panel.Controls.Add(_chkHarden);
            panel.Controls.Add(_chkShortcuts);

            _bar = new EmeraldProgressBar();
            _bar.Location = new Point(24, 460);
            _bar.Size = new Size(512, 10);

            _status = new Label();
            _status.Text = "Готово к установке.";
            _status.ForeColor = TextMuted;
            _status.BackColor = Color.Transparent;
            _status.Location = new Point(24, 476);
            _status.Size = new Size(456, 20);

            _pctLabel = new Label();
            _pctLabel.Text = "0%";
            _pctLabel.TextAlign = ContentAlignment.MiddleRight;
            _pctLabel.ForeColor = Accent;
            _pctLabel.BackColor = Color.Transparent;
            _pctLabel.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
            _pctLabel.Location = new Point(484, 476);
            _pctLabel.Size = new Size(52, 20);

            _installBtn = new Button();
            _installBtn.Text = "Установить";
            _installBtn.Location = new Point(308, 508);
            _installBtn.Size = new Size(132, 36);
            _installBtn.FlatStyle = FlatStyle.Flat;
            _installBtn.BackColor = Accent;
            _installBtn.ForeColor = Color.FromArgb(0x04, 0x19, 0x12);
            _installBtn.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _installBtn.FlatAppearance.BorderSize = 0;
            _installBtn.Click += async delegate { await RunInstallAsync(); };

            _closeBtn = new Button();
            _closeBtn.Text = "Закрыть";
            _closeBtn.Location = new Point(448, 508);
            _closeBtn.Size = new Size(88, 36);
            _closeBtn.FlatStyle = FlatStyle.Flat;
            _closeBtn.BackColor = Card;
            _closeBtn.ForeColor = TextMain;
            _closeBtn.FlatAppearance.BorderColor = BorderLine;
            _closeBtn.Click += delegate { Close(); };

            Controls.Add(title);
            Controls.Add(subtitle);
            Controls.Add(panel);
            Controls.Add(_bar);
            Controls.Add(_status);
            Controls.Add(_pctLabel);
            Controls.Add(_installBtn);
            Controls.Add(_closeBtn);
            Controls.Add(topBar);

            if (!string.IsNullOrEmpty(opts.Link))
            {
                _linkBox.Text = opts.Link;
                UpdateLinkHint(false);
            }
            else if (!opts.TestGui && string.IsNullOrEmpty(opts.Screenshot))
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
            else
            {
                UpdateLinkHint(false);
            }

            _linkBox.TextChanged += delegate { UpdateLinkHint(false); };
            _dirBox.TextChanged += delegate { UpdateInstallMode(); };
            UpdateInstallMode();

            if (opts.TestGui || !string.IsNullOrEmpty(opts.Screenshot))
            {
                Shown += async delegate
                {
                    try
                    {
                        ValidateLayout(this);
                        ValidateLayout(panel);
                        if (!string.IsNullOrEmpty(opts.Screenshot))
                        {
                            await Task.Delay(250);
                            using (Bitmap bmp = new Bitmap(Width, Height))
                            {
                                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                                bmp.Save(opts.Screenshot, System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        try { Console.Error.WriteLine(ex.Message); } catch { }
                        ExitCode = 2;
                    }
                    await Task.Delay(150);
                    Close();
                };
            }
        }

        private void UpdateInstallMode()
        {
            _isUpdateMode = Installer.IsExistingInstall(_dirBox.Text);
            if (_isUpdateMode)
            {
                _modeBadge.ForeColor = Accent;
                _modeBadge.Text = "✓ Найдена существующая установка — серверы и настройки сохранятся";
                _installBtn.Text = "Обновить";
                if (_bar.Value == 0) _status.Text = "Готово к обновлению.";
            }
            else
            {
                _modeBadge.ForeColor = TextMuted;
                _modeBadge.Text = "Чистая установка в указанную папку";
                _installBtn.Text = "Установить";
                if (_bar.Value == 0) _status.Text = "Готово к установке.";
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
            _clearBtn.Enabled = val.Length > 0;
            if (val.Length == 0)
            {
                _linkHint.ForeColor = TextMuted;
                _linkHint.Text = "Если вставить ссылку сейчас — VPN подключится сразу после установки.";
            }
            else if (Installer.IsSupportedVpnLink(val))
            {
                string desc = Installer.DescribeVpnLink(val);
                _linkHint.ForeColor = Accent;
                _linkHint.Text = fromClipboard
                    ? "✓ Из буфера: " + desc
                    : "✓ Распознано: " + desc;
            }
            else
            {
                _linkHint.ForeColor = Warn;
                _linkHint.Text = "Не распознано. Поддерживаются vless://, vmess://, trojan://, ss://.";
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
            _clearBtn.Enabled = enabled && (_linkBox.Text ?? "").Trim().Length > 0;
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
                    "В поле ссылки указан неподдерживаемый формат.\nОчистите поле или вставьте ссылку vless://, vmess://, trojan:// или ss://.",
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
                                int clamped = Math.Max(0, Math.Min(100, pct));
                                _bar.Value = clamped;
                                _pctLabel.Text = clamped.ToString() + "%";
                                _status.Text = msg;
                            }));
                        }
                    });
                });
                _status.ForeColor = Accent;
                _pctLabel.Text = "100%";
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
