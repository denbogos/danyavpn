using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DanyaVPN;

/// <summary>
/// Ссылка на сервер: vless://, vmess://, trojan://, ss://, hy2:// (hysteria2://) и xrayjson: (готовый выход из
/// JSON-подписки, как у LiteVPN). Тот же разбор, что в Android-приложении (XrayConfig.Link).
/// </summary>
public sealed class Link
{
    static readonly string[] Schemes = ["vless://", "vmess://", "trojan://", "ss://", "hy2://", "hysteria2://", "xrayjson:"];

    public string Proto = "", Uuid = "", Host = "", Name = "", Raw = "";
    public int Port;
    public JsonObject? Json;
    public readonly Dictionary<string, string> P = new(StringComparer.Ordinal);

    public string Q(string k, string def = "") => P.TryGetValue(k, out var v) && !string.IsNullOrEmpty(v) ? v : def;

    /// <summary>Ключ сервера (ключ пользователя + адрес) — чтобы не плодить дубли.</summary>
    public string Key => $"{Uuid}@{Host}:{Port}";

    public static Link Parse(string text) =>
        ParseAll(text).FirstOrDefault() ?? throw new FormatException("Нет ссылки vless/vmess/trojan/ss/hy2");

    public static List<Link> ParseAll(string? text)
    {
        var r = new List<Link>();
        if (string.IsNullOrEmpty(text)) return r;
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var l = raw.Trim();
            if (!Schemes.Any(s => l.StartsWith(s, StringComparison.OrdinalIgnoreCase))) continue;
            try { r.Add(ParseOne(l)); } catch { }
        }
        return r;
    }

    /// <summary>Готовый выход из JSON-подписки.</summary>
    public static Link FromOutbound(JsonObject ob, string name)
    {
        var o = (JsonObject)ob.DeepClone();
        o.Remove("tag");
        var k = ParseOne("xrayjson:" + o.ToJsonString());
        k.Name = name;
        return k;
    }

    static Link ParseOne(string line)
    {
        var k = new Link { Raw = line };
        var low = line.ToLowerInvariant();
        if (low.StartsWith("xrayjson:"))
        {
            var o = JsonNode.Parse(line[9..])!.AsObject();
            k.Proto = "json"; k.Json = o;
            var st = o["settings"] as JsonObject ?? new JsonObject();
            var srv = (st["vnext"] as JsonArray)?[0] as JsonObject ?? (st["servers"] as JsonArray)?[0] as JsonObject ?? st;
            k.Host = S(srv["address"]);
            k.Port = I(srv["port"]);
            var ss = o["streamSettings"] as JsonObject;
            var users = srv["users"] as JsonArray;
            k.Uuid = users?[0] is JsonObject u ? S(u["id"])
                : S(srv["id"]) is { Length: > 0 } id ? id
                : S(srv["password"]) is { Length: > 0 } pw ? pw
                : S((ss?["hysteriaSettings"] as JsonObject)?["auth"]);
            if (ss is not null) { k.P["type"] = S(ss["network"], "tcp"); k.P["security"] = S(ss["security"], "none"); }
            k.P["jproto"] = S(o["protocol"]);
        }
        else if (low.StartsWith("vmess://"))
        {
            var j = JsonNode.Parse(B64(line[8..]))!.AsObject();
            k.Proto = "vmess";
            k.Host = S(j["add"]); k.Port = I(j["port"]); k.Uuid = S(j["id"]); k.Name = S(j["ps"]);
            foreach (var kv in j) k.P[kv.Key] = S(kv.Value);
        }
        else if (low.StartsWith("ss://"))
        {
            k.Proto = "ss";
            var body = line[5..];
            var hash = body.IndexOf('#');
            if (hash >= 0) { k.Name = Uri.UnescapeDataString(body[(hash + 1)..]); body = body[..hash]; }
            var q = body.IndexOf('?');
            if (q >= 0) body = body[..q];
            string userinfo, hostport;
            var at = body.LastIndexOf('@');
            if (at < 0) { var d = B64(body); at = d.LastIndexOf('@'); userinfo = d[..at]; hostport = d[(at + 1)..]; }
            else
            {
                userinfo = Uri.UnescapeDataString(body[..at]);
                if (!userinfo.Contains(':')) userinfo = B64(userinfo);
                hostport = body[(at + 1)..];
            }
            var c = userinfo.IndexOf(':');
            k.P["method"] = userinfo[..c];
            k.Uuid = userinfo[(c + 1)..];
            var pc = hostport.LastIndexOf(':');
            k.Host = hostport[..pc].Trim('[', ']');
            k.Port = int.Parse(Regex.Replace(hostport[(pc + 1)..], "[^0-9]", ""));
        }
        else
        {
            var u = new Uri(line);
            k.Proto = low.StartsWith("vless://") ? "vless" : low.StartsWith("trojan://") ? "trojan" : "hy2";
            k.Uuid = Uri.UnescapeDataString(u.UserInfo);
            k.Host = u.Host.Trim('[', ']');
            k.Port = u.Port > 0 ? u.Port : 443;
            k.Name = Uri.UnescapeDataString(u.Fragment.TrimStart('#'));
            foreach (var kv in u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = kv.Split('=', 2);
                k.P[Uri.UnescapeDataString(p[0])] = p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "";
            }
        }
        if (string.IsNullOrEmpty(k.Uuid) || string.IsNullOrEmpty(k.Host) || k.Port <= 0) throw new FormatException("Ссылка неполная");
        ValidateTransportEncryption(k);
        return k;
    }

    static bool IsNoneOrEmpty(string? s) =>
        string.IsNullOrWhiteSpace(s) || s.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);

    static void ValidateTransportEncryption(Link k)
    {
        if (k.Proto == "vless")
        {
            var enc = k.Q("encryption", "none");
            var sec = k.Q("security", "none");
            if (IsNoneOrEmpty(enc) && IsNoneOrEmpty(sec))
                throw new FormatException("Небезопасная ссылка VLESS без шифрования (encryption=none и security=none).");
        }
        else if (k.Proto == "trojan")
        {
            var sec = k.Q("security", "tls");
            if (IsNoneOrEmpty(sec))
                throw new FormatException("Небезопасная ссылка Trojan без TLS/Reality.");
        }
        else if (k.Proto == "vmess")
        {
            var scy = k.Q("scy", "auto").Trim();
            var sec = k.Q("tls", "");
            if ((scy.Equals("none", StringComparison.OrdinalIgnoreCase) || scy.Equals("zero", StringComparison.OrdinalIgnoreCase)) && IsNoneOrEmpty(sec))
                throw new FormatException("Небезопасная ссылка VMess без шифрования.");
        }
        else if (k.Proto == "ss")
        {
            var method = k.Q("method", "").Trim();
            if (IsNoneOrEmpty(method) || method.Equals("plain", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Небезопасная ссылка Shadowsocks без шифрования.");
        }
        else if (k.Proto == "json" && k.Json is not null)
        {
            ValidateOutboundEncryption(k.Json);
        }
    }

    static void ValidateOutboundEncryption(JsonObject j)
    {
        var proto = S(j["protocol"]).Trim().ToLowerInvariant();
        var ss = j["streamSettings"] as JsonObject;
        var sec = S(ss?["security"], "none");
        var st = j["settings"] as JsonObject;
        if (proto == "vless")
        {
            string enc = S(st?["encryption"]);
            if (string.IsNullOrEmpty(enc) && st?["vnext"] is JsonArray vnext && vnext.Count > 0 && vnext[0] is JsonObject srv &&
                srv["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u)
                enc = S(u["encryption"]);
            if (IsNoneOrEmpty(enc) && IsNoneOrEmpty(sec))
                throw new FormatException("Небезопасный JSON-конфиг VLESS без шифрования (encryption=none и security=none).");
        }
        else if (proto == "trojan")
        {
            if (IsNoneOrEmpty(sec))
                throw new FormatException("Небезопасный JSON-конфиг Trojan без TLS/Reality.");
        }
        else if (proto == "vmess")
        {
            string scy = S(st?["security"]);
            if (string.IsNullOrEmpty(scy) && st?["vnext"] is JsonArray vnext && vnext.Count > 0 && vnext[0] is JsonObject srv &&
                srv["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u)
                scy = S(u["security"]);
            if ((scy.Equals("none", StringComparison.OrdinalIgnoreCase) || scy.Equals("zero", StringComparison.OrdinalIgnoreCase)) && IsNoneOrEmpty(sec))
                throw new FormatException("Небезопасный JSON-конфиг VMess без шифрования.");
        }
        else if (proto == "shadowsocks")
        {
            string method = S(st?["method"]);
            if (string.IsNullOrEmpty(method) && st?["servers"] is JsonArray servers && servers.Count > 0 && servers[0] is JsonObject srv)
                method = S(srv["method"]);
            if ((IsNoneOrEmpty(method) || method.Equals("plain", StringComparison.OrdinalIgnoreCase)) && IsNoneOrEmpty(sec))
                throw new FormatException("Небезопасный JSON-конфиг Shadowsocks без шифрования.");
        }
    }

    public static string B64(string s)
    {
        s = Regex.Replace(s.Trim().Replace('-', '+').Replace('_', '/'), @"\s", "");
        while (s.Length % 4 != 0) s += "=";
        return Encoding.UTF8.GetString(Convert.FromBase64String(s));
    }

    static string S(JsonNode? n, string def = "")
    {
        if (n is null) return def;
        try { var v = n.GetValueKind() == System.Text.Json.JsonValueKind.String ? n.GetValue<string>() : n.ToJsonString(); return string.IsNullOrEmpty(v) ? def : v; }
        catch { return def; }
    }

    static int I(JsonNode? n) { int.TryParse(S(n).Trim('"'), out var v); return v; }

    /// <summary>Подпись: «VLESS · XHTTP · Reality».</summary>
    public string Describe()
    {
        var pr = Proto == "json" ? Q("jproto") : Proto;
        if (pr is "hysteria" or "hy2") return "Hysteria2";
        if (pr is "shadowsocks" or "ss") return "Shadowsocks";
        var net = Q(Proto == "vmess" ? "net" : "type", "tcp");
        var sec = Proto == "vmess" ? Q("tls") : Q("security", Proto == "trojan" ? "tls" : "");
        var s = new StringBuilder(pr switch { "vless" => "VLESS", "vmess" => "VMess", "trojan" => "Trojan", _ => pr.ToUpperInvariant() });
        if (net is not ("tcp" or "raw")) s.Append(" · ").Append(net.ToUpperInvariant());
        if (sec == "reality") s.Append(" · Reality"); else if (sec == "tls") s.Append(" · TLS");
        return s.ToString();
    }

    // ---------- Выход Xray ----------

    static void FlattenOutbound(JsonObject j)
    {
        if (j["settings"] is not JsonObject st) return;
        var proto = j["protocol"]?.GetValue<string>() ?? "";
        switch (proto)
        {
            case "vless":
            {
                if (st["vnext"] is not JsonArray vnext || vnext.Count == 0 || vnext[0] is not JsonObject srv) return;
                var flat = new JsonObject();
                if (srv["address"] is not null) flat["address"] = srv["address"]!.DeepClone();
                if (srv["port"] is not null) flat["port"] = srv["port"]!.DeepClone();
                if (srv["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u)
                {
                    if (u["id"] is not null) flat["id"] = u["id"]!.DeepClone();
                    flat["encryption"] = u["encryption"]?.DeepClone() ?? JsonValue.Create("none");
                    if (u["flow"] is not null && !string.IsNullOrEmpty(u["flow"]?.GetValue<string>()))
                        flat["flow"] = u["flow"]!.DeepClone();
                    if (u["level"] is not null) flat["level"] = u["level"]!.DeepClone();
                }
                if (st["reverse"] is not null) flat["reverse"] = st["reverse"]!.DeepClone();
                j["settings"] = flat;
                break;
            }
            case "vmess":
            {
                if (st["vnext"] is not JsonArray vnext || vnext.Count == 0 || vnext[0] is not JsonObject srv) return;
                var flat = new JsonObject();
                if (srv["address"] is not null) flat["address"] = srv["address"]!.DeepClone();
                if (srv["port"] is not null) flat["port"] = srv["port"]!.DeepClone();
                if (srv["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u)
                {
                    if (u["id"] is not null) flat["id"] = u["id"]!.DeepClone();
                    if (u["alterId"] is not null) flat["alterId"] = u["alterId"]!.DeepClone();
                    if (u["security"] is not null) flat["security"] = u["security"]!.DeepClone();
                    if (u["level"] is not null) flat["level"] = u["level"]!.DeepClone();
                }
                j["settings"] = flat;
                break;
            }
            case "trojan":
            {
                if (st["servers"] is not JsonArray servers || servers.Count == 0 || servers[0] is not JsonObject srv) return;
                var flat = new JsonObject();
                if (srv["address"] is not null) flat["address"] = srv["address"]!.DeepClone();
                if (srv["port"] is not null) flat["port"] = srv["port"]!.DeepClone();
                if (srv["password"] is not null) flat["password"] = srv["password"]!.DeepClone();
                if (srv["level"] is not null) flat["level"] = srv["level"]!.DeepClone();
                j["settings"] = flat;
                break;
            }
            case "shadowsocks":
            {
                if (st["servers"] is not JsonArray servers || servers.Count == 0 || servers[0] is not JsonObject srv) return;
                var flat = new JsonObject();
                if (srv["address"] is not null) flat["address"] = srv["address"]!.DeepClone();
                if (srv["port"] is not null) flat["port"] = srv["port"]!.DeepClone();
                if (srv["method"] is not null) flat["method"] = srv["method"]!.DeepClone();
                if (srv["password"] is not null) flat["password"] = srv["password"]!.DeepClone();
                if (srv["uot"] is not null) flat["uot"] = srv["uot"]!.DeepClone();
                if (srv["level"] is not null) flat["level"] = srv["level"]!.DeepClone();
                j["settings"] = flat;
                break;
            }
        }
    }

    public JsonObject Outbound(string tag)
    {
        ValidateTransportEncryption(this);
        if (Proto == "json") { var j = (JsonObject)Json!.DeepClone(); FlattenOutbound(j); ValidateOutboundEncryption(j); j["tag"] = tag; return j; }
        var o = new JsonObject { ["tag"] = tag };
        switch (Proto)
        {
            case "vmess":
                o["protocol"] = "vmess";
                o["settings"] = new JsonObject
                {
                    ["address"] = Host,
                    ["port"] = Port,
                    ["id"] = Uuid,
                    ["alterId"] = int.TryParse(Q("aid", "0"), out var a) ? a : 0,
                    ["security"] = Q("scy", "auto"),
                };
                var tls = Q("tls");
                o["streamSettings"] = Stream(Q("net", "tcp"), tls == "tls" ? "tls" : tls == "reality" ? "reality" : "none",
                    Q("sni", Q("host")), Q("fp", "chrome"), Q("alpn"), Q("path"), Q("host"), Q("type"), true);
                return o;
            case "trojan":
                o["protocol"] = "trojan";
                o["settings"] = new JsonObject
                {
                    ["address"] = Host,
                    ["port"] = Port,
                    ["password"] = Uuid,
                };
                break;
            case "ss":
                o["protocol"] = "shadowsocks";
                o["settings"] = new JsonObject
                {
                    ["address"] = Host,
                    ["port"] = Port,
                    ["method"] = Q("method", "aes-128-gcm"),
                    ["password"] = Uuid,
                };
                return o;
            case "hy2":
            {
                // Xray 26: протокол «hysteria» версии 2; allowInsecure убран — только закрепление сертификата
                var t = new JsonObject { ["serverName"] = Q("sni", Host) };
                var pin = Q("pinSHA256");
                if (pin.Length > 0) t["pinnedPeerCertSha256"] = pin.Replace(":", "").ToLowerInvariant();
                o["protocol"] = "hysteria";
                o["settings"] = new JsonObject { ["version"] = 2, ["address"] = Host, ["port"] = Port };
                o["streamSettings"] = new JsonObject
                {
                    ["network"] = "hysteria", ["security"] = "tls", ["tlsSettings"] = t,
                    ["hysteriaSettings"] = new JsonObject { ["version"] = 2, ["auth"] = Uuid },
                };
                return o;
            }
            default:
            {
                var user = new JsonObject { ["id"] = Uuid, ["encryption"] = Q("encryption", "none") };
                if (Q("flow").Length > 0) user["flow"] = Q("flow");
                o["protocol"] = "vless";
                user["address"] = Host;
                user["port"] = Port;
                o["settings"] = user;
                break;
            }
        }
        o["streamSettings"] = Stream(Q("type", "tcp"), Q("security", Proto == "trojan" ? "tls" : "none"), Q("sni"), Q("fp", "chrome"),
            Q("alpn"), Q("path"), Q("host"), Q("headerType"), false);
        return o;
    }

    JsonObject Stream(string net, string sec, string sni, string fp, string alpn, string path, string host, string headerType, bool vmess)
    {
        if (net == "raw") net = "tcp";
        if (net == "h2") net = "http";
        var s = new JsonObject { ["network"] = net, ["security"] = sec };
        if (sec == "reality")
            s["realitySettings"] = new JsonObject
            {
                ["serverName"] = sni, ["fingerprint"] = fp, ["publicKey"] = Q("pbk"), ["shortId"] = Q("sid"), ["spiderX"] = Q("spx"),
            };
        else if (sec == "tls")
        {
            var t = new JsonObject { ["fingerprint"] = fp };
            if (sni.Length > 0) t["serverName"] = sni;
            if (alpn.Length > 0) t["alpn"] = new JsonArray(alpn.Split(',').Select(x => (JsonNode)x).ToArray());
            var pin = Q("pcs", Q("pinSHA256"));
            if (pin.Length > 0) t["pinnedPeerCertSha256"] = pin.Replace(":", "").ToLowerInvariant();
            s["tlsSettings"] = t;
        }
        switch (net)
        {
            case "ws": s["wsSettings"] = new JsonObject { ["path"] = path.Length > 0 ? path : "/", ["host"] = host }; break;
            case "grpc": s["grpcSettings"] = new JsonObject { ["serviceName"] = vmess ? path : Q("serviceName", path), ["multiMode"] = Q("mode") == "multi" }; break;
            case "httpupgrade": s["httpupgradeSettings"] = new JsonObject { ["path"] = path.Length > 0 ? path : "/", ["host"] = host }; break;
            case "xhttp" or "splithttp":
            {
                s["network"] = "xhttp";
                s["sockopt"] = new JsonObject { ["tcpNoDelay"] = true };
                // xmux не трогаем (умолчания ядра) — см. историю 1.4.3/1.4.4 на телефоне
                var x = new JsonObject { ["path"] = path.Length > 0 ? path : "/", ["mode"] = Q("mode", "auto") };
                if (host.Length > 0) x["host"] = host;
                var extra = Q("extra");
                if (extra.Length > 0) try { x["extra"] = JsonNode.Parse(extra); } catch { }
                s["xhttpSettings"] = x;
                break;
            }
            case "tcp":
                s["sockopt"] = new JsonObject { ["tcpNoDelay"] = true };
                if (headerType == "http")
                    s["tcpSettings"] = new JsonObject
                    {
                        ["header"] = new JsonObject
                        {
                            ["type"] = "http",
                            ["request"] = new JsonObject { ["path"] = new JsonArray(path.Length > 0 ? path : "/"), ["headers"] = new JsonObject { ["Host"] = new JsonArray(host) } },
                        },
                    };
                break;
        }
        return s;
    }
}
