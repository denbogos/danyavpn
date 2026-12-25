using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DanyaVPN;

/// <summary>
/// Минимальный парсер Clash / Mihomo YAML (секция proxies:) без внешних зависимостей.
/// Поддерживает inline ({...}) и block-стиль для vless, vmess, trojan, ss, hysteria2.
/// </summary>
public static class ClashParser
{
    public static bool LooksLikeClashYaml(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = text.TrimStart('\uFEFF');
        foreach (var raw in clean.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (char.IsWhiteSpace(line[0])) continue;
            var t = StripInlineComment(line).Trim();
            if (t.StartsWith("proxies:", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static List<Link> Parse(string? text)
    {
        var result = new List<Link>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var yaml = text;
        if (!LooksLikeClashYaml(yaml))
        {
            try
            {
                var decoded = Link.B64(yaml);
                if (!LooksLikeClashYaml(decoded)) return result;
                yaml = decoded;
            }
            catch { return result; }
        }

        var items = ParseProxiesSection(yaml);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var map in items)
        {
            try
            {
                var link = ToLink(map);
                if (link is not null && seen.Add(link.Raw))
                    result.Add(link);
            }
            catch { /* неподдерживаемый или битый узел пропускаем */ }
        }
        return result;
    }

    static List<Dictionary<string, object?>> ParseProxiesSection(string yaml)
    {
        var lines = yaml.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int start = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            if (raw.Length == 0 || char.IsWhiteSpace(raw[0])) continue;
            var trimmed = StripInlineComment(raw).Trim();
            if (trimmed.StartsWith("proxies:", StringComparison.Ordinal))
            {
                start = i + 1;
                break;
            }
        }
        var items = new List<Dictionary<string, object?>>();
        if (start < 0) return items;

        int iLine = start;
        while (iLine < lines.Length)
        {
            var raw = lines[iLine];
            var stripped = StripInlineComment(raw);
            if (string.IsNullOrWhiteSpace(stripped)) { iLine++; continue; }

            int indent = CountIndent(raw);
            if (indent == 0 && !stripped.TrimStart().StartsWith('-'))
                break; // начался следующий top-level раздел

            var content = stripped.TrimStart();
            if (!content.StartsWith('-')) { iLine++; continue; }

            var afterDash = content.Length > 1 ? content[1..].TrimStart() : "";
            if (afterDash.StartsWith('{'))
            {
                // Может быть многострочный inline-объект — добираем до баланса скобок
                var sb = new StringBuilder(afterDash);
                while (!IsFlowBalanced(sb.ToString()) && iLine + 1 < lines.Length)
                {
                    iLine++;
                    sb.Append(' ').Append(StripInlineComment(lines[iLine]).Trim());
                }
                if (ParseFlowValue(sb.ToString()) is Dictionary<string, object?> flowMap)
                    items.Add(flowMap);
                iLine++;
                continue;
            }

            // Block-style элемент списка
            var item = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            int dashIndent = indent;
            int fieldIndent = -1;
            if (afterDash.Length > 0 && TrySplitKeyValue(afterDash, out var firstKey, out var firstVal))
            {
                fieldIndent = dashIndent + 2;
                item[firstKey] = ParseScalarOrFlow(firstVal);
            }
            iLine++;

            // Стек вложенных словарей по отступу
            var stack = new Stack<(int indent, Dictionary<string, object?> map)>();
            stack.Push((fieldIndent > 0 ? fieldIndent : dashIndent + 1, item));
            string? pendingListKey = null;
            int pendingListIndent = -1;
            Dictionary<string, object?>? pendingListOwner = null;

            while (iLine < lines.Length)
            {
                var subRaw = lines[iLine];
                var subStripped = StripInlineComment(subRaw);
                if (string.IsNullOrWhiteSpace(subStripped)) { iLine++; continue; }
                int subIndent = CountIndent(subRaw);
                var subContent = subStripped.TrimStart();

                // Конец текущего элемента списка
                if (subIndent <= dashIndent && (subIndent == 0 || subContent.StartsWith('-')))
                    break;

                // Элемент многострочного списка (например, alpn:\n  - h2)
                if (subContent.StartsWith('-') && pendingListKey is not null && pendingListOwner is not null && subIndent >= pendingListIndent)
                {
                    var valText = subContent.Length > 1 ? subContent[1..].Trim() : "";
                    if (!pendingListOwner.TryGetValue(pendingListKey, out var existing) || existing is not List<object?> list)
                    {
                        list = [];
                        pendingListOwner[pendingListKey] = list;
                    }
                    list.Add(ParseScalarOrFlow(valText));
                    iLine++;
                    continue;
                }

                pendingListKey = null;
                pendingListOwner = null;

                while (stack.Count > 1 && subIndent < stack.Peek().indent)
                    stack.Pop();

                if (!TrySplitKeyValue(subContent, out var k, out var v))
                {
                    iLine++;
                    continue;
                }

                var current = stack.Peek().map;
                if (v.Length == 0)
                {
                    // Следующие более глубокие строки — либо вложенный словарь, либо список
                    int nextLine = PeekNextContentLine(lines, iLine + 1);
                    if (nextLine >= 0 && CountIndent(lines[nextLine]) > subIndent && lines[nextLine].TrimStart().StartsWith('-'))
                    {
                        current[k] = new List<object?>();
                        pendingListKey = k;
                        pendingListIndent = subIndent;
                        pendingListOwner = current;
                    }
                    else
                    {
                        var child = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                        current[k] = child;
                        stack.Push((subIndent + 1, child));
                    }
                }
                else
                {
                    current[k] = ParseScalarOrFlow(v);
                }
                iLine++;
            }

            if (item.Count > 0) items.Add(item);
        }

        return items;
    }

    static int PeekNextContentLine(string[] lines, int from)
    {
        for (int i = from; i < lines.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(StripInlineComment(lines[i]))) return i;
        }
        return -1;
    }

    static int CountIndent(string s)
    {
        int n = 0;
        while (n < s.Length && s[n] == ' ') n++;
        return n;
    }

    static string StripInlineComment(string line)
    {
        bool inSingle = false, inDouble = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && inDouble && i + 1 < line.Length) { i++; continue; }
            if (c == '\'' && !inDouble) { inSingle = !inSingle; continue; }
            if (c == '"' && !inSingle) { inDouble = !inDouble; continue; }
            if (c == '#' && !inSingle && !inDouble)
            {
                if (i == 0 || char.IsWhiteSpace(line[i - 1]))
                    return line[..i];
            }
        }
        return line;
    }

    static bool TrySplitKeyValue(string s, out string key, out string val)
    {
        key = ""; val = "";
        bool inSingle = false, inDouble = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && inDouble && i + 1 < s.Length) { i++; continue; }
            if (c == '\'' && !inDouble) { inSingle = !inSingle; continue; }
            if (c == '"' && !inSingle) { inDouble = !inDouble; continue; }
            if (c == ':' && !inSingle && !inDouble)
            {
                if (i + 1 == s.Length || char.IsWhiteSpace(s[i + 1]))
                {
                    key = Unquote(s[..i].Trim());
                    val = i + 1 < s.Length ? s[(i + 1)..].Trim() : "";
                    return key.Length > 0;
                }
            }
        }
        return false;
    }

    static bool IsFlowBalanced(string s)
    {
        int braces = 0, brackets = 0;
        bool inSingle = false, inDouble = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && inDouble && i + 1 < s.Length) { i++; continue; }
            if (c == '\'' && !inDouble) { inSingle = !inSingle; continue; }
            if (c == '"' && !inSingle) { inDouble = !inDouble; continue; }
            if (inSingle || inDouble) continue;
            if (c == '{') braces++;
            else if (c == '}') braces--;
            else if (c == '[') brackets++;
            else if (c == ']') brackets--;
        }
        return braces <= 0 && brackets <= 0 && !inSingle && !inDouble;
    }

    static object? ParseScalarOrFlow(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return "";
        if (s.StartsWith('{') || s.StartsWith('['))
            return ParseFlowValue(s);
        return Unquote(s);
    }

    static object? ParseFlowValue(string s)
    {
        int pos = 0;
        return ReadFlow(s, ref pos);
    }

    static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }

    static object? ReadFlow(string s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos >= s.Length) return "";
        char c = s[pos];
        if (c == '{')
        {
            pos++;
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            while (pos < s.Length)
            {
                SkipWs(s, ref pos);
                if (pos >= s.Length) break;
                if (s[pos] == '}') { pos++; break; }
                if (s[pos] == ',') { pos++; continue; }
                var key = ReadFlowKey(s, ref pos);
                SkipWs(s, ref pos);
                if (pos < s.Length && s[pos] == ':') pos++;
                var val = ReadFlow(s, ref pos);
                if (key.Length > 0) dict[key] = val;
            }
            return dict;
        }
        if (c == '[')
        {
            pos++;
            var list = new List<object?>();
            while (pos < s.Length)
            {
                SkipWs(s, ref pos);
                if (pos >= s.Length) break;
                if (s[pos] == ']') { pos++; break; }
                if (s[pos] == ',') { pos++; continue; }
                list.Add(ReadFlow(s, ref pos));
            }
            return list;
        }
        if (c == '\'' || c == '"')
            return ReadQuoted(s, ref pos);

        int start = pos;
        while (pos < s.Length && s[pos] != ',' && s[pos] != '}' && s[pos] != ']')
            pos++;
        return Unquote(s[start..pos].Trim());
    }

    static string ReadFlowKey(string s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos >= s.Length) return "";
        if (s[pos] == '\'' || s[pos] == '"') return ReadQuoted(s, ref pos);
        int start = pos;
        while (pos < s.Length && s[pos] != ':' && s[pos] != ',' && s[pos] != '}')
            pos++;
        return s[start..pos].Trim();
    }

    static string ReadQuoted(string s, ref int pos)
    {
        char quote = s[pos++];
        var sb = new StringBuilder();
        while (pos < s.Length)
        {
            char c = s[pos++];
            if (quote == '"' && c == '\\' && pos < s.Length)
            {
                char n = s[pos++];
                sb.Append(n switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '"' => '"', '\\' => '\\', _ => n });
                continue;
            }
            if (quote == '\'' && c == '\'' && pos < s.Length && s[pos] == '\'')
            {
                sb.Append('\'');
                pos++;
                continue;
            }
            if (c == quote) break;
            sb.Append(c);
        }
        return sb.ToString();
    }

    static string Unquote(string s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            int p = 0;
            return ReadQuoted(s, ref p);
        }
        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'')
        {
            int p = 0;
            return ReadQuoted(s, ref p);
        }
        return s;
    }

    // ---------- Конвертация в Xray outbound ----------

    static string Str(Dictionary<string, object?> d, string key, string def = "") =>
        d.TryGetValue(key, out var v) && v is string s && s.Length > 0 ? s : def;

    static int Int(Dictionary<string, object?> d, string key, int def = 0) =>
        int.TryParse(Str(d, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : def;

    static bool Bool(Dictionary<string, object?> d, string key)
    {
        var s = Str(d, key).ToLowerInvariant();
        return s is "true" or "yes" or "1";
    }

    static Dictionary<string, object?>? Dict(Dictionary<string, object?> d, string key) =>
        d.TryGetValue(key, out var v) ? v as Dictionary<string, object?> : null;

    static List<string> StrList(Dictionary<string, object?> d, string key)
    {
        var r = new List<string>();
        if (!d.TryGetValue(key, out var v) || v is null) return r;
        if (v is List<object?> l)
        {
            foreach (var item in l)
                if (item is string s && s.Length > 0) r.Add(s);
        }
        else if (v is string single && single.Length > 0)
        {
            r.Add(single);
        }
        return r;
    }

    static Link? ToLink(Dictionary<string, object?> m)
    {
        var type = Str(m, "type").ToLowerInvariant();
        var server = Str(m, "server");
        var port = Int(m, "port");
        var name = Str(m, "name", server);
        if (string.IsNullOrEmpty(server) || port is <= 0 or > 65535) return null;

        JsonObject ob;
        switch (type)
        {
            case "vless":
            {
                var uuid = Str(m, "uuid");
                if (uuid.Length == 0) return null;
                var settings = new JsonObject
                {
                    ["address"] = server,
                    ["port"] = port,
                    ["id"] = uuid,
                    ["encryption"] = Str(m, "encryption", "none"),
                };
                var flow = Str(m, "flow");
                if (flow.Length > 0) settings["flow"] = flow;
                ob = new JsonObject
                {
                    ["protocol"] = "vless",
                    ["settings"] = settings,
                    ["streamSettings"] = BuildStream(m, server, isVmess: false, defaultTls: false),
                };
                break;
            }
            case "vmess":
            {
                var uuid = Str(m, "uuid");
                if (uuid.Length == 0) return null;
                ob = new JsonObject
                {
                    ["protocol"] = "vmess",
                    ["settings"] = new JsonObject
                    {
                        ["address"] = server,
                        ["port"] = port,
                        ["id"] = uuid,
                        ["alterId"] = Int(m, "alterId"),
                        ["security"] = Str(m, "cipher", "auto"),
                    },
                    ["streamSettings"] = BuildStream(m, server, isVmess: true, defaultTls: false),
                };
                break;
            }
            case "trojan":
            {
                var pw = Str(m, "password");
                if (pw.Length == 0) return null;
                ob = new JsonObject
                {
                    ["protocol"] = "trojan",
                    ["settings"] = new JsonObject
                    {
                        ["address"] = server,
                        ["port"] = port,
                        ["password"] = pw,
                    },
                    ["streamSettings"] = BuildStream(m, server, isVmess: false, defaultTls: true),
                };
                break;
            }
            case "ss":
            {
                var cipher = Str(m, "cipher");
                var pw = Str(m, "password");
                if (cipher.Length == 0 || pw.Length == 0) return null;
                if (Str(m, "plugin").Length > 0) return null;
                ob = new JsonObject
                {
                    ["protocol"] = "shadowsocks",
                    ["settings"] = new JsonObject
                    {
                        ["address"] = server,
                        ["port"] = port,
                        ["method"] = cipher,
                        ["password"] = pw,
                    },
                };
                break;
            }
            case "hysteria2":
            {
                if (Str(m, "obfs").Length > 0) return null;
                var auth = Str(m, "password", Str(m, "auth"));
                if (auth.Length == 0) return null;
                var tls = new JsonObject
                {
                    ["serverName"] = Str(m, "sni", Str(m, "servername", server)),
                };
                var alpn = StrList(m, "alpn");
                if (alpn.Count > 0) tls["alpn"] = new JsonArray(alpn.Select(x => (JsonNode)x).ToArray());
                var pin = Str(m, "fingerprint");
                if (pin.Length > 0 && Regex.IsMatch(pin.Replace(":", ""), @"\A[0-9a-fA-F]{64}\z"))
                    tls["pinnedPeerCertSha256"] = pin.Replace(":", "").ToLowerInvariant();
                ob = new JsonObject
                {
                    ["protocol"] = "hysteria",
                    ["settings"] = new JsonObject { ["version"] = 2, ["address"] = server, ["port"] = port },
                    ["streamSettings"] = new JsonObject
                    {
                        ["network"] = "hysteria",
                        ["security"] = "tls",
                        ["tlsSettings"] = tls,
                        ["hysteriaSettings"] = new JsonObject { ["version"] = 2, ["auth"] = auth },
                    },
                };
                break;
            }
            default:
                return null;
        }

        return Link.FromOutbound(ob, name);
    }

    static JsonObject BuildStream(Dictionary<string, object?> m, string server, bool isVmess, bool defaultTls)
    {
        var net = Str(m, "network", "tcp").ToLowerInvariant();
        if (net == "raw") net = "tcp";
        if (net == "h2") net = "http";
        if (net == "splithttp") net = "xhttp";

        var reality = Dict(m, "reality-opts");
        bool hasReality = reality is not null && Str(reality, "public-key").Length > 0;
        bool useTls = defaultTls || Bool(m, "tls");
        var sec = hasReality ? "reality" : useTls ? "tls" : "none";
        var sni = Str(m, "servername", Str(m, "sni", server));
        var fp = Str(m, "client-fingerprint", "chrome");

        var ss = new JsonObject { ["network"] = net, ["security"] = sec };
        if (sec == "reality")
        {
            ss["realitySettings"] = new JsonObject
            {
                ["serverName"] = sni,
                ["fingerprint"] = fp,
                ["publicKey"] = Str(reality!, "public-key"),
                ["shortId"] = Str(reality!, "short-id"),
                ["spiderX"] = Str(reality!, "spider-x"),
            };
        }
        else if (sec == "tls")
        {
            var tls = new JsonObject { ["serverName"] = sni, ["fingerprint"] = fp };
            var alpn = StrList(m, "alpn");
            if (alpn.Count > 0) tls["alpn"] = new JsonArray(alpn.Select(x => (JsonNode)x).ToArray());
            var pin = Str(m, "fingerprint");
            if (pin.Length > 0 && Regex.IsMatch(pin.Replace(":", ""), @"\A[0-9a-fA-F]{64}\z"))
                tls["pinnedPeerCertSha256"] = pin.Replace(":", "").ToLowerInvariant();
            ss["tlsSettings"] = tls;
        }

        switch (net)
        {
            case "ws":
            {
                var ws = Dict(m, "ws-opts");
                var path = ws is not null ? Str(ws, "path", "/") : "/";
                var headers = ws is not null ? Dict(ws, "headers") : null;
                var host = headers is not null ? Str(headers, "Host") : "";
                var wsObj = new JsonObject { ["path"] = path };
                if (host.Length > 0) wsObj["host"] = host;
                ss["wsSettings"] = wsObj;
                break;
            }
            case "grpc":
            {
                var grpc = Dict(m, "grpc-opts");
                var svc = grpc is not null ? Str(grpc, "grpc-service-name", Str(grpc, "serviceName")) : "";
                ss["grpcSettings"] = new JsonObject { ["serviceName"] = svc, ["multiMode"] = false };
                break;
            }
            case "httpupgrade":
            {
                var opts = Dict(m, "ws-opts") ?? Dict(m, "httpupgrade-opts");
                var path = opts is not null ? Str(opts, "path", "/") : "/";
                var headers = opts is not null ? Dict(opts, "headers") : null;
                var host = headers is not null ? Str(headers, "Host") : Str(opts ?? [], "host");
                var hu = new JsonObject { ["path"] = path };
                if (host.Length > 0) hu["host"] = host;
                ss["httpupgradeSettings"] = hu;
                break;
            }
            case "xhttp":
            {
                var xopts = Dict(m, "xhttp-opts") ?? Dict(m, "splithttp-opts");
                var x = new JsonObject
                {
                    ["path"] = xopts is not null ? Str(xopts, "path", "/") : "/",
                    ["mode"] = xopts is not null ? Str(xopts, "mode", "auto") : "auto",
                };
                var host = xopts is not null ? Str(xopts, "host") : "";
                if (host.Length > 0) x["host"] = host;
                ss["xhttpSettings"] = x;
                break;
            }
            case "http":
            {
                var h2 = Dict(m, "h2-opts");
                var httpObj = new JsonObject();
                if (h2 is not null)
                {
                    var path = Str(h2, "path");
                    if (path.Length > 0) httpObj["path"] = path;
                    var hosts = StrList(h2, "host");
                    if (hosts.Count > 0) httpObj["host"] = new JsonArray(hosts.Select(x => (JsonNode)x).ToArray());
                }
                ss["httpSettings"] = httpObj;
                break;
            }
        }
        return ss;
    }
}
