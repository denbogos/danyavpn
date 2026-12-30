using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DanyaVPN;

public sealed class Server
{
    public string Name { get; set; } = "";
    public string Link { get; set; } = "";
}

public sealed class Sub
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Info { get; set; } = "";
    public long Updated { get; set; }
    public List<Server> Servers { get; set; } = [];
}

/// <summary>
/// Настройки в %LOCALAPPDATA%\DanyaVPN\settings.json (ссылки серверов хранятся только здесь, не в проекте).
/// Модель та же, что на телефоне: свои серверы + подписки, выбран один сервер.
/// </summary>
public sealed class AppSettings
{
    /// <summary>
    /// Папка данных — рядом с программой (портативно): настройки, ядро Xray (core\), журнал.
    /// Не %LOCALAPPDATA%: из «упакованных» приложений Windows перенаправляет его в свою папку.
    /// </summary>
    public static readonly string Dir = AppContext.BaseDirectory.TrimEnd('\\');
    static string FilePath => Path.Combine(Dir, "settings.json");

    /// <summary>Старая одиночная ссылка (до списка серверов) — переносится в Servers при загрузке.</summary>
    public string Link { get; set; } = "";
    public List<Server> Servers { get; set; } = [];
    public List<Sub> Subs { get; set; } = [];
    /// <summary>Выбранный сервер: ссылка (свой или из подписки) либо AutoSelectKey.</summary>
    public const string AutoSelectKey = "auto";
    public string Selected { get; set; } = "";
    public string BackupKey { get; set; } = "";
    public static string ProfileKey(string link) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(link)));
    public Server? BackupProfile()
    {
        if (IsAuto || string.IsNullOrEmpty(BackupKey) || !Servers.Any(x=>x.Link==Selected)) return null;
        return Servers.FirstOrDefault(x=>x.Link!=Selected && ProfileKey(x.Link)==BackupKey);
    }
    public bool IsAuto => string.Equals(Selected, AutoSelectKey, StringComparison.OrdinalIgnoreCase);
    public List<string> GroupOrder { get; set; } = [];
    public bool OwnCollapsed { get; set; }
    public List<string> Expanded { get; set; } = [];
    public Dictionary<string, long> Pings { get; set; } = [];
    /// <summary>Когда меряли задержку (unix мс) — чтобы не выдавать старые замеры за текущие.</summary>
    public Dictionary<string, long> PingAt { get; set; } = [];

    /// <summary>ai | noru | full</summary>
    public string Mode { get; set; } = "noru";
    /// <summary>auto | light | dark</summary>
    public string Theme { get; set; } = "auto";
    public bool GlowEnabled { get; set; } = true;
    public bool OrbitMotion { get; set; } = true;
    /// <summary>Был ли VPN включён при выходе — для автозапуска.</summary>
    public bool WasConnected { get; set; }
    public bool AutoUpdates { get; set; } = true;
    /// <summary>Необязательный HTTPS URL подписанного endpoint.json для автообновления адреса сервера DanyaVPN.</summary>
    public string EndpointManifestUrl { get; set; } = BuildConfig.EndpointManifestUrl;
    /// <summary>База-64 SPKI публичного ключа ECDSA P-256 для проверки endpoint.json.</summary>
    public string EndpointPublicKey { get; set; } = BuildConfig.EndpointPublicKey;
    /// <summary>Последний применённый номер последовательности (anti-rollback).</summary>
    public long EndpointSeq { get; set; }
    /// <summary>Блокировать глобальный IPv6 через WFP и Xray (по умолчанию включено).</summary>
    public bool BlockIpv6 { get; set; } = true;
    /// <summary>Kill Switch: блокировать трафик вне VPN/LAN при обрыве или переподключении (по умолчанию включён).</summary>
    public bool KillSwitch { get; set; } = true;
    public string GeoVersion { get; set; } = "";
    public long GeoUpdatedAt { get; set; }
    /// <summary>Токен удалённого агента ПК для /v1/pc/heartbeat (в JSON хранится под DPAPI CurrentUser).</summary>
    [JsonIgnore]
    public string RemoteToken { get; set; } = "";
    [JsonPropertyName("RemoteToken")]
    public string RemoteTokenStored
    {
        get => ProtectToken(RemoteToken);
        set => RemoteToken = UnprotectToken(value);
    }
    /// <summary>Хост основного сервера DanyaVPN для служебного канала управления ПК.</summary>
    public string RemoteServerHost { get; set; } = BuildConfig.RemoteServerHost;

    readonly object _lock = new();

    static readonly byte[] TokenEntropy = Encoding.UTF8.GetBytes("DanyaVPN.RemoteToken.v1");
    const string DpapiPrefix = "dpapi:";
    const uint CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr LocalFree(IntPtr hMem);

    static DataBlob MakeBlob(byte[] bytes)
    {
        if (bytes.Length == 0) return default;
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = bytes.Length, pbData = ptr };
    }

    static string ProtectToken(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        if (!OperatingSystem.IsWindows()) return plain;
        var inBlob = default(DataBlob);
        var entBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        try
        {
            inBlob = MakeBlob(Encoding.UTF8.GetBytes(plain));
            entBlob = MakeBlob(TokenEntropy);
            if (!CryptProtectData(ref inBlob, "DanyaVPN.RemoteToken", ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var cipher = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, cipher, 0, cipher.Length);
            return DpapiPrefix + Convert.ToBase64String(cipher);
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    static string UnprotectToken(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(DpapiPrefix, StringComparison.Ordinal)) return stored;
        if (!OperatingSystem.IsWindows()) return "";
        var inBlob = default(DataBlob);
        var entBlob = default(DataBlob);
        var outBlob = default(DataBlob);
        try
        {
            var cipher = Convert.FromBase64String(stored[DpapiPrefix.Length..]);
            inBlob = MakeBlob(cipher);
            entBlob = MakeBlob(TokenEntropy);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                return "";
            var plain = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plain, 0, plain.Length);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return "";
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    public static string PingKey(string link)
    {
        if (string.IsNullOrEmpty(link)) return "";
        if (link.Length == 34 && link.StartsWith("h:", StringComparison.Ordinal)) return link;
        return "h:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(link)).AsSpan(0, 16)).ToLowerInvariant();
    }

    public bool TryGetPing(string link, out long ms)
    {
        var k = PingKey(link);
        if (k.Length > 0 && Pings.TryGetValue(k, out ms)) return true;
        return Pings.TryGetValue(link, out ms);
    }

    public bool TryGetPingAt(string link, out long at)
    {
        var k = PingKey(link);
        if (k.Length > 0 && PingAt.TryGetValue(k, out at)) return true;
        return PingAt.TryGetValue(link, out at);
    }

    public void SetPing(string link, long ms, long? atMs = null)
    {
        var k = PingKey(link);
        if (k.Length == 0) return;
        Pings[k] = ms;
        if (k != link) Pings.Remove(link);
        if (atMs.HasValue)
        {
            PingAt[k] = atMs.Value;
            if (k != link) PingAt.Remove(link);
        }
    }

    public void RemovePing(string link)
    {
        var k = PingKey(link);
        if (k.Length > 0) { Pings.Remove(k); PingAt.Remove(k); }
        Pings.Remove(link);
        PingAt.Remove(link);
    }

    public void PrunePings()
    {
        var rawToHash = new Dictionary<string, string>(StringComparer.Ordinal);
        var validHashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var srv in AllServers())
        {
            if (string.IsNullOrEmpty(srv.Link)) continue;
            var h = PingKey(srv.Link);
            validHashes.Add(h);
            rawToHash[srv.Link] = h;
        }
        var newPings = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var kv in Pings)
        {
            if (validHashes.Contains(kv.Key)) newPings[kv.Key] = kv.Value;
            else if (rawToHash.TryGetValue(kv.Key, out var h)) newPings.TryAdd(h, kv.Value);
        }
        var newPingAt = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var kv in PingAt)
        {
            if (validHashes.Contains(kv.Key)) newPingAt[kv.Key] = kv.Value;
            else if (rawToHash.TryGetValue(kv.Key, out var h)) newPingAt.TryAdd(h, kv.Value);
        }
        Pings = newPings;
        PingAt = newPingAt;
    }

    public static AppSettings Load()
    {
        AppSettings s;
        try { s = File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { s = new(); /* испорченный файл — начинаем с чистого */ }
        if (s.Servers.Count == 0 && !string.IsNullOrWhiteSpace(s.Link))
        {
            try { var l = DanyaVPN.Link.Parse(s.Link); s.Servers.Add(new Server { Name = DefaultName(l), Link = l.Raw }); s.Selected = l.Raw; } catch { }
            s.Link = "";
        }
        if (s.Theme == "system") s.Theme = "auto";
        s.PrunePings();
        return s;
    }

    public void Save()
    {
        lock (_lock)
        {
            PrunePings();
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
    }

    public static string DefaultName(Link l) => string.IsNullOrWhiteSpace(l.Name) ? l.Host : l.Name.Trim();

    // ---------- Выбранный сервер ----------

    public IEnumerable<Server> AllServers() => Servers.Concat(Subs.SelectMany(x => x.Servers));

    public Server? Current()
    {
        if (IsAuto)
            return TopAutoCandidates(1).FirstOrDefault() ?? AllServers().FirstOrDefault();
        var all = AllServers().ToList();
        return all.FirstOrDefault(x => x.Link == Selected) ?? all.FirstOrDefault();
    }

    public List<Server> TopAutoCandidates(int max = 3)
    {
        if (max <= 0) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var valid = new List<(Server srv, int order, int tier, long ms)>();
        int idx = 0;
        foreach (var s in AllServers())
        {
            Link parsed;
            try { parsed = DanyaVPN.Link.Parse(s.Link); }
            catch { continue; }
            if (!seen.Add(parsed.Key)) continue;
            int tier = 1;
            long ms = long.MaxValue;
            if (TryGetPing(s.Link, out var ping))
            {
                if (ping > 0) { tier = 0; ms = ping; }
                else { tier = 2; ms = long.MaxValue; }
            }
            valid.Add((s, idx++, tier, ms));
        }
        return valid
            .OrderBy(x => x.tier)
            .ThenBy(x => x.ms)
            .ThenBy(x => x.order)
            .Take(max)
            .Select(x => x.srv)
            .ToList();
    }

    public bool IsOwn(Server s) => Servers.Contains(s);

    /// <summary>Собственный сервер DanyaVPN для канала управления (подписки игнорируются).</summary>
    public Server? FindRemoteServer()
    {
        Server? firstValid = null;
        foreach (var s in Servers)
        {
            Link parsed;
            try { parsed = DanyaVPN.Link.Parse(s.Link); }
            catch { continue; }
            firstValid ??= s;
            if (string.Equals(parsed.Host, RemoteServerHost, StringComparison.OrdinalIgnoreCase))
                return s;
        }
        return firstValid;
    }

    /// <summary>Добавить свой сервер (тот же ключ на том же адресе — обновить). Возвращает сервер.</summary>
    public (Server s, bool added) AddServer(Link l, string? name = null)
    {
        foreach (var x in Servers)
        {
            try
            {
                if (DanyaVPN.Link.Parse(x.Link).Key == l.Key)
                {
                    if (Selected == x.Link) Selected = l.Raw;
                    x.Link = l.Raw;
                    if (!string.IsNullOrEmpty(name)) x.Name = name;
                    return (x, false);
                }
            }
            catch { }
        }
        var s = new Server { Name = string.IsNullOrEmpty(name) ? DefaultName(l) : name, Link = l.Raw };
        Servers.Add(s);
        return (s, true);
    }

    // ---------- Группы ----------

    public List<string> Order()
    {
        var all = new List<string>();
        if (Servers.Count > 0) all.Add("own");
        all.AddRange(Subs.Select(x => x.Id));
        var r = GroupOrder.Where(all.Contains).Distinct().ToList();
        r.AddRange(all.Where(g => !r.Contains(g)));
        return r;
    }

    public void Move(string g, int dir)
    {
        var o = Order();
        int i = o.IndexOf(g), j = i + dir;
        if (i < 0 || j < 0 || j >= o.Count) return;
        (o[i], o[j]) = (o[j], o[i]);
        GroupOrder = o;
    }

    public bool Collapsed(string g) => g == "own" ? OwnCollapsed : !Expanded.Contains(g);

    public void SetCollapsed(string g, bool v)
    {
        if (g == "own") { OwnCollapsed = v; return; }
        Expanded.Remove(g);
        if (!v) Expanded.Add(g);
    }

    public static readonly (string Key, string Title, string File)[] Modes =
    [
        ("ai", "Только ИИ", "happ-mode-B-ai"),
        ("noru", "Всё кроме РФ", "happ-mode-C-noru"),
        ("full", "Всё через VPN", "happ-mode-A-full"),
    ];

    public static string ModeTitle(string key) => Modes.FirstOrDefault(m => m.Key == key).Title ?? key;

    public string ProfilePath()
    {
        var m = Modes.FirstOrDefault(x => x.Key == Mode);
        if (m.File is null) m = Modes[1];
        var dir = Path.Combine(AppContext.BaseDirectory, "profiles");
        return Path.Combine(dir, m.File + ".json");
    }
}
