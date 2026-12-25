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

    readonly object _lock = new();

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
        return s;
    }

    public void Save()
    {
        lock (_lock)
        {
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
            if (Pings.TryGetValue(s.Link, out var ping))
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
