using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DanyaVPN;

internal static class WindowsUpdate
{
    static string Key => BuildConfig.WindowsOtaKey;
    static string Channel => BuildConfig.WindowsOtaChannel;
    static readonly string[] AppFiles = ["DanyaVPN.exe","DanyaVPN.dll","DanyaVPN.deps.json","DanyaVPN.runtimeconfig.json",
        "profiles/happ-mode-A-full.json","profiles/happ-mode-B-ai.json","profiles/happ-mode-C-noru.json","profiles/routing-overlay.json"];
    static readonly HashSet<string> ExtraAppDlls = new(StringComparer.Ordinal) {
        "SkiaSharp.dll", "HarfBuzzSharp.dll", "MicroCom.Runtime.dll", "Tmds.DBus.Protocol.dll",
        "System.IO.Pipelines.dll", "av_libglesv2.dll", "libSkiaSharp.dll", "libHarfBuzzSharp.dll"
    };
    static readonly string[] CoreFiles = ["core/xray.exe","core/xray.version"];
    static readonly string[] GeoFiles = ["geoip.dat","geosite.dat"];
    static bool IsAllowedAppFile(string name) =>
        AppFiles.Contains(name)
        || ExtraAppDlls.Contains(name)
        || Regex.IsMatch(name, @"\AAvalonia(\.[A-Za-z0-9]+)*\.dll\z")
        || (!name.Contains("..", StringComparison.Ordinal) && Regex.IsMatch(name, @"\Aruntimes/win-x64/native/[A-Za-z0-9_.-]+\.dll\z"));
    internal record Envelope(string Data, string Signature);
    internal record Asset(string Hash, int Size);
    internal record Release(string Version, long Serial, string Core, string Geo, Dictionary<string,Asset> Normal,
        Dictionary<string,Asset> Portable, Dictionary<string,Asset> Shared);
    internal record Plan(byte[] Manifest, Release Release, Dictionary<string,Asset> Changes)
    {
        public string Description => string.Join(" · ", new[] {
            Changes.Keys.Any(IsAllowedAppFile) ? "DanyaVPN " + Release.Version : null,
            Changes.Keys.Any(CoreFiles.Contains) ? "Xray " + Release.Core : null,
            Changes.Keys.Any(GeoFiles.Contains) ? "Базы " + Release.Geo : null
        }.Where(x => x != null)) + $"  ({Changes.Values.Sum(a=>a.Size)/1048576d:0.##} МБ)";
    }

    // Не позволяем .NET обойти SOCKS для loopback: адрес относится к серверу.
    sealed class Tunnel(int port) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public bool IsBypassed(Uri uri) => false;
        public Uri GetProxy(Uri uri) => new($"socks5://127.0.0.1:{port}");
    }
    internal sealed record PublicRelease(string Version, string HtmlUrl, string Notes, string? AssetName, string? AssetUrl, string? Sha256SumsUrl);

    static HttpClient Client()
    {
        if (string.IsNullOrEmpty(Channel)) throw new InvalidOperationException("Личный канал обновлений отключён.");
        return new(new SocketsHttpHandler {
            Proxy = new Tunnel(XrayConfig.SpdPort) { Credentials = new NetworkCredential(XrayConfig.SpdUser, XrayConfig.SpdPass) }, UseProxy = true, AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8)
        }) { BaseAddress = new Uri(Channel), Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = 128*1024*1024 };
    }

    static string CurrentVersionText() =>
        FileVersionInfo.GetVersionInfo(Path.Combine(AppSettings.Dir, "DanyaVPN.exe")).ProductVersion!.Split('+')[0];

    static HttpClient PublicClient()
    {
        var http = new HttpClient(new SocketsHttpHandler {
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"DanyaVPN-Windows/{CurrentVersionText()}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    internal static async Task<PublicRelease?> CheckPublicAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(BuildConfig.GithubRepo)) return null;
        var current = Version.Parse(CurrentVersionText());
        bool isPortable = !File.Exists(Path.Combine(AppSettings.Dir, "Uninstall-DanyaVPN.exe"));
        using var http = PublicClient();
        using var resp = await http.GetAsync($"https://api.github.com/repos/{BuildConfig.GithubRepo}/releases/latest", ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var te) ? te.GetString() ?? "" : "";
        var verText = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(verText, out var latest) || latest <= current) return null;
        var htmlUrl = root.TryGetProperty("html_url", out var he) ? he.GetString() ?? "" : "";
        if (!Uri.TryCreate(htmlUrl, UriKind.Absolute, out var htmlUri) || htmlUri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(htmlUri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Недопустимый адрес релиза GitHub.");
        var notes = root.TryGetProperty("body", out var be) ? be.GetString() ?? "" : "";

        string? assetName = null, assetUrl = null, sumsUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            var pattern = isPortable
                ? @"\ADanyaVPN-Portable-.+-public-win-x64\.zip\z"
                : @"\ADanyaVPN-Setup-.+-public\.exe\z";
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var ne) ? ne.GetString() ?? "" : "";
                var url = a.TryGetProperty("browser_download_url", out var ue) ? ue.GetString() ?? "" : "";
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) continue;
                if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    sumsUrl = url;
                else if (assetName == null && Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase))
                {
                    assetName = name;
                    assetUrl = url;
                }
            }
        }
        return new(verText, htmlUrl, notes, assetName, assetUrl, sumsUrl);
    }

    internal static async Task<string?> DownloadPublicAssetAsync(PublicRelease rel, IProgress<string> progress, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(rel.AssetName) || string.IsNullOrEmpty(rel.AssetUrl) || string.IsNullOrEmpty(rel.Sha256SumsUrl))
            return null;
        if (!Uri.TryCreate(rel.AssetUrl, UriKind.Absolute, out var assetUri) || assetUri.Scheme != Uri.UriSchemeHttps
            || !Uri.TryCreate(rel.Sha256SumsUrl, UriKind.Absolute, out var sumsUri) || sumsUri.Scheme != Uri.UriSchemeHttps)
            return null;

        using var http = PublicClient();
        http.Timeout = TimeSpan.FromMinutes(5);
        progress.Report("Получаю контрольные суммы…");
        var sumsBytes = await DownloadBytesCappedAsync(http, sumsUri, 64 * 1024, ct).ConfigureAwait(false);
        string? expectedHash = null;
        foreach (var rawLine in System.Text.Encoding.UTF8.GetString(sumsBytes).Split('\n'))
        {
            var m = Regex.Match(rawLine.Trim(), @"\A([0-9a-fA-F]{64})\s+\*?(.+)\z");
            if (m.Success && string.Equals(m.Groups[2].Value.Trim(), rel.AssetName, StringComparison.OrdinalIgnoreCase))
            {
                expectedHash = m.Groups[1].Value.ToUpperInvariant();
                break;
            }
        }
        if (expectedHash == null) throw new CryptographicException("Хеш файла не найден в SHA256SUMS.txt.");

        var dir = Path.Combine(AppSettings.Dir, "updates");
        Directory.CreateDirectory(dir);
        var finalPath = Path.Combine(dir, rel.AssetName);
        var tmpPath = finalPath + ".tmp";
        progress.Report($"Загрузка {rel.AssetName}…");
        const long maxAsset = 200L * 1024 * 1024;
        try
        {
            using var resp = await http.GetAsync(assetUri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength is long cl && cl > maxAsset) throw new InvalidDataException("Файл превышает 200 МБ.");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buf = new byte[65536];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    total += n;
                    if (total > maxAsset) throw new InvalidDataException("Файл превышает 200 МБ.");
                    sha.AppendData(buf, 0, n);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            var actualHash = Convert.ToHexString(sha.GetHashAndReset());
            if (!string.Equals(actualHash, expectedHash, StringComparison.Ordinal))
                throw new CryptographicException("SHA-256 загруженного файла не совпал.");
            File.Move(tmpPath, finalPath, true);
            return finalPath;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    static async Task<byte[]> DownloadBytesCappedAsync(HttpClient http, Uri uri, int maxBytes, CancellationToken ct)
    {
        using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is long cl && cl > maxBytes) throw new InvalidDataException();
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > maxBytes) throw new InvalidDataException();
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    static string Hash(string path)
    {
        if (!File.Exists(path)) return "";
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }
    static string Target(string root, string name)
    {
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool isGeo = GeoFiles.Contains(name);
        string path = Path.GetFullPath(isGeo ? Path.Combine(GeoAssets.Resolve(Path.Combine(rootFull,"core")),name) : Path.Combine(rootFull,name));
        if (!isGeo && !path.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        for (string? p = path; p != null && !p.Equals(rootFull,StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
            if (Path.Exists(p) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
        return path;
    }
    internal static Plan Verify(string root, byte[] raw) =>
        CheckManifest(root, raw) ?? throw new InvalidDataException("Старая версия");

    // Only a signed, non-replayed manifest can report an older channel.
    internal static Plan? CheckManifest(string root, byte[] raw)
    {
        if (string.IsNullOrEmpty(Key)) throw new InvalidOperationException("Личный канал обновлений отключён.");
        var e = JsonSerializer.Deserialize<Envelope>(raw) ?? throw new InvalidDataException();
        var data = Convert.FromBase64String(e.Data);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Key),out _);
        if (!key.VerifyData(data,Convert.FromBase64String(e.Signature),HashAlgorithmName.SHA256)) throw new CryptographicException();
        var r = JsonSerializer.Deserialize<Release>(data) ?? throw new InvalidDataException();
        var version = Version.Parse(r.Version);
        var current = Version.Parse(FileVersionInfo.GetVersionInfo(Path.Combine(root,"DanyaVPN.exe")).ProductVersion!.Split('+')[0]);
        var receipt = Path.Combine(root,".ota-serial");
        if (r.Serial < 1 || (File.Exists(receipt) && r.Serial < long.Parse(File.ReadAllText(receipt))))
            throw new InvalidDataException("Устаревший номер выпуска");
        if (version < current) return null;
        var app = File.Exists(Path.Combine(root,"coreclr.dll")) ? r.Portable : r.Normal;
        foreach (var req in AppFiles)
            if (!app.ContainsKey(req)) throw new InvalidDataException();
        var changes = new Dictionary<string,Asset>();
        foreach (var (name, a) in app)
        {
            if (!IsAllowedAppFile(name)) throw new InvalidDataException();
            if (!Regex.IsMatch(a.Hash,@"\A[A-F0-9]{64}\z") || a.Size is <= 0 or > 134217728) throw new InvalidDataException();
            var path = Target(root,name);
            if (Hash(path) != a.Hash) changes.Add(name,a);
        }
        var core = Version.Parse(File.ReadAllText(Path.Combine(root,"core/xray.version")).Trim().TrimStart('v'));
        bool olderCore = Version.Parse(r.Core.TrimStart('v')) < core;
        foreach (var name in CoreFiles.Concat(GeoFiles))
        {
            var a = r.Shared[name];
            if (!Regex.IsMatch(a.Hash,@"\A[A-F0-9]{64}\z") || a.Size is <= 0 or > 134217728) throw new InvalidDataException();
            if (olderCore && CoreFiles.Contains(name)) continue;
            var path = Target(root,name);
            if (Hash(path) != a.Hash) changes.Add(name,a);
        }
        return new(raw,r,changes);
    }

    internal static async Task<Plan?> Check()
    {
        using var client = Client();
        client.MaxResponseContentBufferSize = 262144;
        byte[] raw = await client.GetByteArrayAsync("version.json").ConfigureAwait(false);
        return CheckManifest(AppSettings.Dir,raw);
    }

    internal static async Task<string> Stage(Plan plan, IProgress<string> progress)
    {
        string root = AppSettings.Dir;
        var stage = Path.Combine(root,"ota-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        using var client = Client();
        int n=0;
        foreach(var (name,a) in plan.Changes)
        {
            progress.Report($"Загрузка {++n} из {plan.Changes.Count} · {Path.GetFileName(name)}");
            var bytes = await client.GetByteArrayAsync(a.Hash+".bin").ConfigureAwait(false);
            if(bytes.Length != a.Size || Convert.ToHexString(SHA256.HashData(bytes)) != a.Hash) throw new CryptographicException();
            await File.WriteAllBytesAsync(Path.Combine(stage,a.Hash+".bin"),bytes).ConfigureAwait(false);
        }
        File.WriteAllBytes(Path.Combine(stage,"version.json"),plan.Manifest);
        // Локальная копия установленной программы заменяет файлы после выхода клиента.
        string worker = Directory.CreateDirectory(Path.Combine(stage,"worker")).FullName;
        foreach(var name in AppFiles.Take(4)) File.Copy(Path.Combine(root,name),Path.Combine(worker,name));
        foreach(var path in Directory.EnumerateFiles(root,"*.dll"))
            if(!Path.GetFileName(path).Equals("DanyaVPN.dll",StringComparison.OrdinalIgnoreCase))
                File.Copy(path,Path.Combine(worker,Path.GetFileName(path)));
        return worker;
    }

    static Process Run(string dir, string args) => Process.Start(new ProcessStartInfo(Path.Combine(dir,"DanyaVPN.exe"),args)
        { WorkingDirectory=dir, UseShellExecute=false }) ?? throw new IOException();
    internal static void Launch(string worker)
    {
        using var proc = Run(worker,"--apply-ota "+Environment.ProcessId);
        if(proc.WaitForExit(350)) throw new IOException();
    }

    internal static void ReplaceFiles(string root,string stage,Plan plan,Action restart)
    {
        var backups = new Stack<(string path,string? backup)>();
        foreach(var a in plan.Changes.Values)
            if(Hash(Path.Combine(stage,a.Hash+".bin")) != a.Hash) throw new CryptographicException();
        try
        {
            foreach(var (name,a) in plan.Changes)
            {
                var path=Target(root,name);
                var parent=Path.GetDirectoryName(path);
                if(!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                var tmp=Path.Combine(stage,"tmp-"+Guid.NewGuid().ToString("N"));
                File.Copy(Path.Combine(stage,a.Hash+".bin"),tmp,true);
                if(File.Exists(path))
                {
                    var backup=Path.Combine(stage,"backup",name);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Replace(tmp,path,backup);
                    backups.Push((path,backup));
                }
                else
                {
                    File.Move(tmp,path);
                    backups.Push((path,null));
                }
                if(Hash(path)!=a.Hash) throw new CryptographicException();
            }
            restart();
        }
        catch
        {
            foreach(var (path,backup) in backups)
            {
                try
                {
                    if(backup!=null) File.Replace(backup,path,null);
                    else if(File.Exists(path)) File.Delete(path);
                }
                catch {}
            }
            throw;
        }
    }

    internal static void CleanupStaleStages(string root)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, "ota-*"))
            {
                if (!Regex.IsMatch(Path.GetFileName(dir), @"\Aota-[a-f0-9]{32}\z")) continue;
                try { Directory.Delete(dir, true); } catch { }
            }
        }
        catch { }
    }

    internal static int Apply(int pid)
    {
        var worker = new DirectoryInfo(AppSettings.Dir);
        var stage = worker.Parent!;
        if(worker.Name!="worker" || !Regex.IsMatch(stage.Name,@"\Aota-[a-f0-9]{32}\z")) return 2;
        var root=stage.Parent!.FullName;
        try
        {
            using var parent=Process.GetProcessById(pid);
            if(!string.Equals(parent.MainModule?.FileName,Path.Combine(root,"DanyaVPN.exe"),StringComparison.OrdinalIgnoreCase)
                || !parent.WaitForExit(30000)) return 3;
        }
        catch(ArgumentException) { /* Клиент уже завершился. */ }
        try
        {
            var plan=Verify(root,File.ReadAllBytes(Path.Combine(stage.FullName,"version.json")));
            ReplaceFiles(root,stage.FullName,plan,()=>{
                var token=Guid.NewGuid().ToString("N");
                using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\DanyaVPN-"+token);
                using var app=Run(root,"--after-ota "+token);
                for(int i=0;i<120;i++)
                {
                    if(ready.WaitOne(250)) return;
                    if(app.HasExited) throw new IOException();
                }
                if(!app.HasExited){app.Kill(true);app.WaitForExit(5000);}
                throw new TimeoutException();
            });
            try { File.WriteAllText(Path.Combine(root,".ota-serial"),plan.Release.Serial.ToString()); } catch(IOException) {}
            return 0;
        }
        catch(Exception ex)
        {
            Run(root,"--autostart");
            System.Windows.Forms.MessageBox.Show($"Обновление не завершено ({ex.GetType().Name}). Проверьте версию в настройках.","DanyaVPN");
            return 1;
        }
    }
}
