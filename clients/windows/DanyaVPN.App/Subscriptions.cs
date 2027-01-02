using System.Text.Json.Nodes;

namespace DanyaVPN;

/// <summary>Подписки (https://…), как в Happ/INCY. Обновляются при открытии окна, не чаще раза в 6 часов.</summary>
public static class Subscriptions
{
    public static readonly TimeSpan Refresh = TimeSpan.FromHours(6);
    const string UA = "v2rayNG/1.10.5"; // многие панели отдают список только «знакомым» клиентам

    public static bool LooksLikeSub(string s)
    {
        s = s.Trim();
        return (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) && !s.Contains('\n');
    }

    /// <summary>Добавить и загрузить. Возвращает текст для пользователя.</summary>
    public static async Task<string> Add(AppSettings st, string url)
    {
        url = url.Trim();
        var ex = st.Subs.FirstOrDefault(x => x.Url == url);
        if (ex is not null) return await RefreshOne(st, ex);
        var sub = new Sub { Id = Guid.NewGuid().ToString("N")[..12], Url = url, Name = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "Подписка" };
        var r = await RefreshOne(st, sub);
        if (sub.Servers.Count > 0) { st.Subs.Add(sub); st.Save(); }
        return r;
    }

    public static async Task RefreshStale(AppSettings st)
    {
        foreach (var s in st.Subs.ToList())
            if (DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(s.Updated) > Refresh)
                await RefreshOne(st, s);
    }

    public static async Task<string> RefreshOne(AppSettings st, Sub s)
    {
        try
        {
            if (!Uri.TryCreate(s.Url, UriKind.Absolute, out var endpoint) || endpoint.Host.Length == 0)
                return "Ошибка подписки: некорректный адрес";
            bool local = endpoint.Scheme == "http" && endpoint.Host == "127.0.0.1";
            if (!local && endpoint.Scheme != "https")
                return "Ошибка подписки: для внешних адресов требуется HTTPS";
            // Never forward a local exception to another HTTP origin.
            using var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = !local })
            {
                Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024
            };
            h.DefaultRequestHeaders.UserAgent.ParseAdd(UA);
            using var r = await h.GetAsync(endpoint);
            if (!r.IsSuccessStatusCode) throw new InvalidOperationException("сервер ответил " + (int)r.StatusCode);
            var text = (await r.Content.ReadAsStringAsync()).Trim();
            var found = new List<Server>();
            if (text.StartsWith('[') || text.StartsWith('{'))
            {
                // JSON-подписка: массив готовых конфигов Xray с «remarks». Берём первый выход каждого
                // (сам сервер; остальные — запасные балансировщика), «Автоматический выбор» пропускаем.
                var arr = text.StartsWith('[') ? JsonNode.Parse(text)!.AsArray() : new JsonArray(JsonNode.Parse(text));
                var seen = new HashSet<string>();
                int i = 0;
                foreach (var node in arr)
                {
                    i++;
                    if (node is not JsonObject cfg) continue;
                    var name = cfg["remarks"]?.GetValue<string>() ?? $"Сервер {i}";
                    if (name.Contains("автоматическ", StringComparison.OrdinalIgnoreCase)) continue;
                    var ob = (cfg["outbounds"] as JsonArray)?.OfType<JsonObject>()
                        .FirstOrDefault(o => o["protocol"]?.GetValue<string>() is "vless" or "vmess" or "trojan" or "shadowsocks" or "hysteria");
                    if (ob is null) continue;
                    try { var l = Link.FromOutbound(ob, name); if (seen.Add(l.Raw)) found.Add(new Server { Name = name, Link = l.Raw }); } catch { }
                }
            }
            else if (ClashParser.LooksLikeClashYaml(text))
            {
                foreach (var l in ClashParser.Parse(text)) found.Add(new Server { Name = AppSettings.DefaultName(l), Link = l.Raw });
            }
            else
            {
                if (!text.Contains("://")) text = Link.B64(text); // обычно весь список в base64
                if (ClashParser.LooksLikeClashYaml(text))
                    foreach (var l in ClashParser.Parse(text)) found.Add(new Server { Name = AppSettings.DefaultName(l), Link = l.Raw });
                else
                    foreach (var l in Link.ParseAll(text)) found.Add(new Server { Name = AppSettings.DefaultName(l), Link = l.Raw });
            }
            if (found.Count == 0) throw new InvalidOperationException("в подписке нет понятных серверов");
            if (r.Headers.TryGetValues("profile-title", out var t))
            {
                var title = t.First().Trim();
                s.Name = title.StartsWith("base64:") ? Link.B64(title[7..]) : title;
            }
            s.Info = r.Headers.TryGetValues("subscription-userinfo", out var ui) ? UserInfo(ui.First()) : "";
            s.Servers = found;
            s.Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            st.Save();
            return $"Подписка «{s.Name}»: серверов {found.Count}";
        }
        catch (Exception e)
        {
            // A network exception can include a private subscription URL.
            return "Ошибка подписки: " + (e switch
            {
                OperationCanceledException => "время ожидания истекло",
                InvalidOperationException when e.Message.StartsWith("сервер ответил ", StringComparison.Ordinal)
                    || e.Message == "в подписке нет понятных серверов" => e.Message,
                HttpRequestException => "проверьте соединение и размер ответа (до 4 МиБ)",
                _ => "проверьте адрес и формат данных"
            });
        }
    }

    /// <summary>«upload=..; download=..; total=..; expire=..» → «до 22.02.2027 · 2.9 ТБ».</summary>
    static string UserInfo(string v)
    {
        long up = 0, down = 0, total = 0, expire = 0;
        foreach (var part in v.Split(';'))
        {
            var kv = part.Trim().Split('=', 2);
            if (kv.Length < 2 || !long.TryParse(kv[1].Trim(), out var n)) continue;
            switch (kv[0].Trim()) { case "upload": up = n; break; case "download": down = n; break; case "total": total = n; break; case "expire": expire = n; break; }
        }
        var s = new List<string>();
        if (expire > 0) s.Add("до " + DateTimeOffset.FromUnixTimeSeconds(expire).LocalDateTime.ToString("dd.MM.yyyy"));
        if (total > 0) s.Add("осталось " + Fmt.Bytes(Math.Max(0, total - up - down)));
        return string.Join(" · ", s);
    }
}

public static class Fmt
{
    public static string Bytes(long b) => b switch
    {
        >= 1L << 40 => $"{b / (double)(1L << 40):0.0} ТБ",
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} ГБ",
        >= 1L << 20 => $"{b / (double)(1L << 20):0} МБ",
        >= 1L << 10 => $"{b / 1024.0:0} КБ",
        _ => $"{b} Б",
    };
}
