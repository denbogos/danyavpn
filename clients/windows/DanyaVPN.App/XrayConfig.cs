using System.Text.Json;
using System.Text.Json.Nodes;

namespace DanyaVPN;

/// <summary>Маршрут: профиль Happ (generated\happ-mode-*.json).</summary>
public sealed class RouteProfile
{
    public string Name = "";
    public bool GlobalProxy;
    public List<string> ProxySites = [], ProxyIp = [], DirectSites = [], DirectIp = [], BlockSites = [], BlockIp = [];

    public static RouteProfile Load(string path)
    {
        var j = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        static List<string> L(JsonNode? n) => n is JsonArray a ? a.Select(x => x!.GetValue<string>()).Where(s => s.Length > 0).ToList() : [];
        var g = j["GlobalProxy"];
        return new RouteProfile
        {
            Name = j["Name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path),
            GlobalProxy = g is not null && (g.GetValueKind() == JsonValueKind.True || (g.GetValueKind() == JsonValueKind.String && g.GetValue<string>() == "true")),
            ProxySites = L(j["ProxySites"]), ProxyIp = L(j["ProxyIp"]),
            DirectSites = L(j["DirectSites"]), DirectIp = L(j["DirectIp"]),
            BlockSites = L(j["BlockSites"]), BlockIp = L(j["BlockIp"]),
        };
    }

    public static RouteProfile Load(string path, string mode, bool allowRunetfreedomTags, string? userOverlayPath = null)
    {
        var profile = Load(path);
        var builtInOverlay = Path.Combine(Path.GetDirectoryName(path) ?? "", "routing-overlay.json");
        profile.ApplyOverlay(builtInOverlay, mode, allowRunetfreedomTags);
        if (!string.IsNullOrEmpty(userOverlayPath))
            profile.ApplyOverlay(userOverlayPath, mode, allowRunetfreedomTags);
        return profile;
    }

    public void ApplyOverlay(string? overlayPath, string mode, bool allowRunetfreedomTags)
    {
        if (string.IsNullOrEmpty(overlayPath) || !File.Exists(overlayPath)) return;
        JsonObject? obj;
        try { obj = JsonNode.Parse(File.ReadAllText(overlayPath)) as JsonObject; }
        catch { return; }
        if (obj is null) return;

        static void MergeUnique(List<string> target, JsonNode? node)
        {
            if (node is not JsonArray arr) return;
            var set = new HashSet<string>(target, StringComparer.OrdinalIgnoreCase);
            foreach (var item in arr)
            {
                if (item is null) continue;
                string s;
                try { s = item.GetValue<string>().Trim(); } catch { continue; }
                if (s.Length > 0 && set.Add(s)) target.Add(s);
            }
        }

        if (mode is "ai" or "noru")
        {
            MergeUnique(ProxySites, obj["proxySites"]);
            MergeUnique(ProxyIp, obj["proxyIp"]);
        }
        if (mode == "noru")
        {
            MergeUnique(DirectSites, obj["directSites"]);
            MergeUnique(DirectIp, obj["directIp"]);
            if (allowRunetfreedomTags)
                MergeUnique(DirectSites, obj["runetfreedomDirectSites"]);
        }
    }
}

public static class XrayConfig
{
    public const string TunName = "DanyaVPN";
    /// <summary>Локальный вход для проверок и скорости. Тестовая копия берёт другой порт, чтобы не мешать рабочей.</summary>
    public static int SpdPort { get; set; } = 10840;
    public static readonly string SpdUser = "u" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    public static readonly string SpdPass = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>
    /// Полный конфиг Xray. Порядок правил: свой сервер и локальная сеть напрямую → торренты напрямую →
    /// «через VPN» → «напрямую» → остальное (VPN или напрямую, смотря по профилю).
    /// В режимах «Кроме РФ» и «Только ИИ» включён Split-DNS: российские домены резолвятся через Yandex DoT (853/TLS, напрямую,
    /// мимо WFP-блокировки порта 53), а ИИ и зарубежные сайты — строго через 1.1.1.1 внутри VPN.
    /// socksPort &gt; 0 — тестовый режим без TUN (ничего в системе не меняет).
    /// </summary>
    public static JsonObject Build(Link l, RouteProfile p, int socksPort = 0, string? endpointIp = null, bool blockIpv6 = true)
    {
        IDictionary<string, string>? ips = endpointIp is not null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [l.Host] = endpointIp }
            : null;
        return Build([l], p, socksPort, ips, blockIpv6);
    }

    public static JsonObject Build(IList<Link> links, RouteProfile p, int socksPort = 0, IDictionary<string, string>? endpointIps = null, bool blockIpv6 = true)
    {
        if (links.Count == 0) throw new ArgumentException("Нет ссылки сервера", nameof(links));
        bool many = links.Count > 1;
        string proxyField = many ? "balancerTag" : "outboundTag";

        JsonObject inbound = socksPort > 0
            ? new JsonObject
            {
                ["tag"] = "socks-in", ["protocol"] = "socks", ["listen"] = "127.0.0.1", ["port"] = socksPort,
                ["settings"] = new JsonObject { ["udp"] = true, ["auth"] = "noauth" },
                ["sniffing"] = Sniff(),
            }
            : new JsonObject
            {
                ["tag"] = "tun-in", ["protocol"] = "tun",
                ["settings"] = new JsonObject
                {
                    ["name"] = TunName,
                    ["mtu"] = 1500,
                    ["gateway"] = new JsonArray("172.20.77.1/30"),
                    ["dns"] = new JsonArray("1.1.1.1"),
                    ["autoSystemRoutingTable"] = new JsonArray("0.0.0.0/0"),
                    ["autoOutboundsInterface"] = "auto",
                },
                ["sniffing"] = Sniff(),
            };
        var spd = new JsonObject
        {
            ["tag"] = "spd-in", ["protocol"] = "socks", ["listen"] = "127.0.0.1", ["port"] = SpdPort,
            ["settings"] = new JsonObject
            {
                ["udp"] = false,
                ["auth"] = "password",
                ["accounts"] = new JsonArray(new JsonObject { ["user"] = SpdUser, ["pass"] = SpdPass }),
            },
        };

        var splitDns = !p.GlobalProxy || p.DirectSites.Count > 0;
        var ruDnsDomains = p.DirectSites.Count > 0
            ? p.DirectSites
            : new List<string>
            {
                "geosite:category-ru", "domain:ru", "domain:su", "domain:xn--p1ai",
                "domain:oneme.app", "domain:vk.com", "domain:vk.me", "domain:userapi.com",
                "domain:ya.ru", "domain:yandex.net", "domain:yastatic.net",
                "domain:ozonusercontent.com", "domain:wbbasket.ru", "domain:wbstatic.net",
                "domain:avito.st", "domain:2gis.com", "domain:gu-st.ru",
                "domain:tbank.ru", "domain:sberbank.com", "domain:alfabank.com", "domain:vtb.com", "domain:nspk.ru",
            };

        var outbounds = new JsonArray();
        var serverIps = new List<string>();
        var serverDomains = new List<string>();
        var serverIpSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var serverDomainSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < links.Count; i++)
        {
            var l = links[i];
            var tag = many ? $"proxy-{i + 1}" : "proxy";
            var proxy = l.Outbound(tag);
            string? resolvedIp = null;
            if (endpointIps is not null && endpointIps.TryGetValue(l.Host, out var rip) && !string.IsNullOrEmpty(rip))
                resolvedIp = rip;
            if (resolvedIp is not null)
            {
                var settings = proxy["settings"] as JsonObject;
                var target = (settings?["vnext"] as JsonArray)?[0] as JsonObject
                    ?? (settings?["servers"] as JsonArray)?[0] as JsonObject ?? settings;
                if (target?["address"]?.GetValue<string>() != l.Host)
                    throw new InvalidOperationException("Не удалось подготовить адрес VPN-сервера для защиты DNS.");
                target["address"] = resolvedIp;
                var stream = proxy["streamSettings"] as JsonObject;
                if (stream?["tlsSettings"] is JsonObject tls && string.IsNullOrEmpty(tls["serverName"]?.GetValue<string>()))
                    tls["serverName"] = l.Host;
                foreach (string transport in new[] { "wsSettings", "httpupgradeSettings", "xhttpSettings" })
                    if (stream?[transport] is JsonObject options && string.IsNullOrEmpty(options["host"]?.GetValue<string>()))
                        options["host"] = l.Host;
            }
            outbounds.Add(proxy);

            var endpoint = resolvedIp ?? l.Host;
            if (System.Net.IPAddress.TryParse(endpoint, out var address))
            {
                var cidr = $"{endpoint}/{(address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32)}";
                if (serverIpSet.Add(cidr)) serverIps.Add(cidr);
            }
            else
            {
                var dom = $"full:{l.Host}";
                if (serverDomainSet.Add(dom)) serverDomains.Add(dom);
            }
        }
        outbounds.Add(new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom" });
        outbounds.Add(new JsonObject
        {
            ["tag"] = "block",
            ["protocol"] = "freedom",
            ["settings"] = new JsonObject
            {
                ["firewall"] = new JsonArray(new JsonObject { ["action"] = "block", ["delay"] = 0 }),
            },
        });
        outbounds.Add(new JsonObject { ["tag"] = "dns-out", ["protocol"] = "dns" });

        var rules = new JsonArray();
        void Rule(string field, IEnumerable<string> items, string tag, bool useBalancer = false)
        {
            var arr = items.ToList();
            if (arr.Count == 0) return;
            rules.Add(new JsonObject { ["type"] = "field", [field] = new JsonArray(arr.Select(x => (JsonNode)x!).ToArray()), [useBalancer ? "balancerTag" : "outboundTag"] = tag });
        }
        // Проверка связи/скорости из приложения — всегда через VPN
        rules.Add(new JsonObject { ["type"] = "field", ["inboundTag"] = new JsonArray("spd-in"), [proxyField] = "proxy" });
        if (socksPort == 0)
            rules.Add(new JsonObject
            {
                ["type"] = "field", ["inboundTag"] = new JsonArray("tun-in"),
                ["network"] = "tcp,udp", ["port"] = "53", ["outboundTag"] = "dns-out",
            });
        string dnsProxyTag = many ? "proxy-1" : "proxy";
        if (splitDns)
        {
            // Только внутренний Yandex DoH идёт напрямую. Остальные DNS-запросы идут через sticky proxy-1 (в Auto).
            rules.Add(new JsonObject
            {
                ["type"] = "field", ["inboundTag"] = new JsonArray("dns-internal"),
                ["ip"] = new JsonArray("77.88.8.8/32", "77.88.8.1/32"), ["port"] = "443", ["outboundTag"] = "direct",
            });
            rules.Add(new JsonObject
            {
                ["type"] = "field", ["inboundTag"] = new JsonArray("dns-internal"),
                ["domain"] = new JsonArray("full:common.dot.dns.yandex.net"), ["port"] = "443", ["outboundTag"] = "direct",
            });
            rules.Add(new JsonObject
            {
                ["type"] = "field", ["inboundTag"] = new JsonArray("dns-internal"), ["outboundTag"] = dnsProxyTag,
            });
        }
        else
        {
            rules.Add(new JsonObject
            {
                ["type"] = "field", ["inboundTag"] = new JsonArray("dns-internal"), ["outboundTag"] = dnsProxyTag,
            });
        }
        var directFirstIps = new List<string>(serverIps) { "geoip:private" };
        Rule("ip", directFirstIps, "direct");
        Rule("domain", serverDomains, "direct");
        // Торренты — всегда напрямую: сервер их блокирует (жалобы правообладателей хостеру), и так быстрее
        rules.Add(new JsonObject { ["type"] = "field", ["protocol"] = new JsonArray("bittorrent"), ["outboundTag"] = "direct" });
        if (blockIpv6) Rule("ip", ["::/0"], "block");
        Rule("domain", p.BlockSites, "block");
        Rule("ip", p.BlockIp, "block");
        if (p.ProxySites.Count > 0)
            rules.Add(new JsonObject
            {
                ["type"] = "field",
                ["domain"] = new JsonArray(p.ProxySites.Select(x => (JsonNode)x!).ToArray()),
                ["network"] = "udp",
                ["port"] = "443",
                ["outboundTag"] = "block",
            });
        // Sticky IP для ИИ и Google: при «Авто (Топ-3)» всегда идём через proxy-1, без скачков между серверами/странами
        Rule("domain", p.ProxySites, many ? "proxy-1" : "proxy", useBalancer: false);
        Rule("ip", p.ProxyIp, many ? "proxy-1" : "proxy", useBalancer: false);
        Rule("domain", p.DirectSites, "direct");
        Rule("ip", p.DirectIp.Where(x => !serverIpSet.Contains(x)), "direct");
        // В глобальных режимах (noru/all) блокируем QUIC (UDP 443) после RU/direct-правил
        if (p.GlobalProxy)
            rules.Add(new JsonObject { ["type"] = "field", ["network"] = "udp", ["port"] = "443", ["outboundTag"] = "block" });
        rules.Add(new JsonObject
        {
            ["type"] = "field",
            ["network"] = "tcp,udp",
            [p.GlobalProxy && many ? "balancerTag" : "outboundTag"] = p.GlobalProxy ? "proxy" : "direct",
        });

        JsonObject dnsCfg;
        if (splitDns)
        {
            var dnsServers = new JsonArray();
            if (p.ProxySites.Count > 0)
            {
                dnsServers.Add(new JsonObject
                {
                    ["address"] = "1.1.1.1",
                    ["domains"] = new JsonArray(p.ProxySites.Select(x => (JsonNode)x!).ToArray()),
                    ["skipFallback"] = true,
                });
            }
            if (!p.GlobalProxy)
            {
                // Режим B-ai: все домены вне ProxySites идут напрямую — резолвим их через Yandex DoH без NL geo-mismatch.
                dnsServers.Add(JsonValue.Create("https://common.dot.dns.yandex.net/dns-query"));
            }
            else
            {
                var ruDomainsArr = new JsonArray(ruDnsDomains.Select(x => (JsonNode)x!).ToArray());
                foreach (var sd in serverDomains) ruDomainsArr.Add(JsonValue.Create(sd));
                dnsServers.Add(new JsonObject
                {
                    ["address"] = "https://common.dot.dns.yandex.net/dns-query",
                    ["skipFallback"] = true,
                    ["domains"] = ruDomainsArr,
                });
                dnsServers.Add(JsonValue.Create("1.1.1.1"));
                dnsServers.Add(JsonValue.Create("8.8.8.8"));
            }
            dnsCfg = new JsonObject
            {
                ["tag"] = "dns-internal",
                ["queryStrategy"] = "UseIPv4",
                ["hosts"] = new JsonObject
                {
                    ["common.dot.dns.yandex.net"] = new JsonArray("77.88.8.8", "77.88.8.1"),
                },
                ["servers"] = dnsServers,
            };
        }
        else
        {
            dnsCfg = new JsonObject
            {
                ["tag"] = "dns-internal",
                ["servers"] = new JsonArray("1.1.1.1", "8.8.8.8"),
                ["queryStrategy"] = "UseIPv4",
            };
        }

        var routing = new JsonObject { ["domainStrategy"] = "AsIs", ["rules"] = rules };
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning", ["access"] = "none" },
            ["dns"] = dnsCfg,
            ["inbounds"] = new JsonArray(inbound, spd),
            ["outbounds"] = outbounds,
            ["routing"] = routing,
        };
        if (many)
        {
            routing["balancers"] = new JsonArray(new JsonObject
            {
                ["tag"] = "proxy",
                ["selector"] = new JsonArray("proxy-"),
                ["strategy"] = new JsonObject { ["type"] = "leastPing" },
                ["fallbackTag"] = "proxy-1",
            });
            config["burstObservatory"] = new JsonObject
            {
                ["subjectSelector"] = new JsonArray("proxy-"),
                ["pingConfig"] = new JsonObject
                {
                    ["destination"] = "https://www.gstatic.com/generate_204",
                    ["interval"] = "5m",
                    ["sampling"] = 2,
                    ["timeout"] = "5s",
                },
            };
        }
        return config;
    }

    /// <summary>
    /// Конфиг для замера многих серверов сразу: по SOCKS-входу на каждый (порты base, base+1, …), каждый — в свой сервер.
    /// </summary>
    public static JsonObject Probe(IList<Link> links, int basePort)
    {
        var inb = new JsonArray();
        var outb = new JsonArray();
        var rules = new JsonArray();
        for (int i = 0; i < links.Count; i++)
        {
            inb.Add(new JsonObject { ["tag"] = $"in{i}", ["protocol"] = "socks", ["listen"] = "127.0.0.1", ["port"] = basePort + i, ["settings"] = new JsonObject { ["auth"] = "noauth" } });
            outb.Add(links[i].Outbound($"out{i}"));
            rules.Add(new JsonObject { ["type"] = "field", ["inboundTag"] = new JsonArray($"in{i}"), ["outboundTag"] = $"out{i}" });
        }
        return new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "none" },
            ["inbounds"] = inb, ["outbounds"] = outb,
            ["routing"] = new JsonObject { ["rules"] = rules },
        };
    }

    /// <summary>
    /// Служебный микро-туннель без TUN: пробрасывает 127.0.0.1:localPort → 127.0.0.1:8089 на сервере DanyaVPN.
    /// </summary>
    public static JsonObject AdminTunnel(Link link, int localPort, string? physicalNic)
    {
        var ob = link.Outbound("admin");
        if (!string.IsNullOrWhiteSpace(physicalNic))
        {
            var ss = ob["streamSettings"] as JsonObject ?? new JsonObject();
            var so = ss["sockopt"] as JsonObject ?? new JsonObject();
            so["interface"] = physicalNic;
            ss["sockopt"] = so;
            ob["streamSettings"] = ss;
        }
        return new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["tag"] = "admin-in",
                ["protocol"] = "dokodemo-door",
                ["listen"] = "127.0.0.1",
                ["port"] = localPort,
                ["settings"] = new JsonObject { ["address"] = "127.0.0.1", ["port"] = 8089, ["network"] = "tcp" },
            }),
            ["outbounds"] = new JsonArray(ob),
        };
    }

    /// <summary>Санитизированный снимок активной конфигурации для диагностики (без секретов, UUID, паролей и IP сервера).</summary>
    public static JsonObject BuildSanitizedSnapshot(Link l, RouteProfile p, AppSettings s, JsonObject cfg) =>
        BuildSanitizedSnapshot([l], p, s, cfg, autoMode: false);

    public static JsonObject BuildSanitizedSnapshot(IList<Link> links, RouteProfile p, AppSettings s, JsonObject cfg, bool autoMode = false)
    {
        var primary = links.Count > 0 ? links[0] : null;
        var rules = cfg["routing"]?["rules"] as JsonArray ?? [];
        bool hasIpv6Block = rules.OfType<JsonObject>().Any(r =>
            r["outboundTag"]?.GetValue<string>() == "block" &&
            r["ip"] is JsonArray ipArr &&
            ipArr.Any(x => x?.GetValue<string>() == "::/0"));
        bool port53ToDnsOut = rules.OfType<JsonObject>().Any(r =>
            r["outboundTag"]?.GetValue<string>() == "dns-out" &&
            r["port"]?.GetValue<string>() == "53");
        return new JsonObject
        {
            ["timestamp"] = DateTimeOffset.Now.ToString("O"),
            ["mode"] = s.Mode,
            ["blockIpv6"] = s.BlockIpv6,
            ["killSwitch"] = s.KillSwitch,
            ["tunName"] = TunName,
            ["splitDns"] = !p.GlobalProxy || p.DirectSites.Count > 0,
            ["dnsQueryStrategy"] = cfg["dns"]?["queryStrategy"]?.GetValue<string>() ?? "",
            ["hasIpv6BlockRule"] = hasIpv6Block,
            ["port53ToDnsOut"] = port53ToDnsOut,
            ["routingRulesCount"] = rules.Count,
            ["autoMode"] = autoMode,
            ["topCount"] = links.Count,
            ["proxyProtocol"] = primary?.Proto ?? "",
            ["proxyNetwork"] = primary?.Q("type") ?? "",
            ["proxySecurity"] = primary?.Q("security") ?? "",
        };
    }

    static JsonObject Sniff() => new()
    {
        ["enabled"] = true, ["destOverride"] = new JsonArray("http", "tls", "quic"), ["routeOnly"] = true,
    };
}
