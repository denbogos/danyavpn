package cc.danya.vpn;

import android.net.Uri;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.List;

/** Конфиг Xray для телефона: тот же порядок правил, что на ПК (DanyaVPN.App/XrayConfig.cs). */
final class XrayConfig {

    /**
     * Ссылка на сервер: vless://, vmess://, trojan://, ss://, hy2:// (hysteria2://).
     * uuid — ключ пользователя (для vless/vmess — id, для trojan/ss/hy2 — пароль): по нему отличаем серверы.
     */
    static final class Link {
        /** xrayjson: — готовый выход Xray из JSON-подписки (как у LiteVPN), хранится как есть. */
        static final String[] SCHEMES = {"vless://", "vmess://", "trojan://", "ss://", "hy2://", "hysteria2://", "xrayjson:"};
        JSONObject json;

        /** Выход из готового конфига Xray (JSON-подписка). */
        static Link fromOutbound(JSONObject ob, String name) throws Exception {
            JSONObject o = new JSONObject(ob.toString());
            o.remove("tag");
            Link k = parseOne("xrayjson:" + o.toString());
            k.name = name == null ? "" : name;
            return k;
        }
        String proto, uuid, host, name, raw;
        int port;
        /** Параметры ссылки (query) или поля vmess-JSON — всё как строки. */
        final java.util.Map<String, String> p = new java.util.HashMap<>();

        /** Первая понятная ссылка в тексте. */
        static Link parse(String text) {
            List<Link> all = parseAll(text);
            if (all.isEmpty()) throw new IllegalArgumentException("Нет ссылки vless/vmess/trojan/ss/hy2");
            return all.get(0);
        }

        /** Все понятные ссылки в тексте (по одной в строке); непонятные пропускаются. */
        static List<Link> parseAll(String text) {
            List<Link> r = new ArrayList<>();
            if (text == null) return r;
            for (String l : text.split("[\\r\\n]+")) {
                l = l.trim();
                String low = l.toLowerCase();
                for (String s : SCHEMES) {
                    if (low.startsWith(s)) {
                        try { r.add(parseOne(l)); } catch (Exception ignored) { }
                        break;
                    }
                }
            }
            return r;
        }

        private static Link parseOne(String line) throws Exception {
            Link k = new Link();
            k.raw = line;
            String low = line.toLowerCase();
            if (low.startsWith("xrayjson:")) {
                JSONObject o = new JSONObject(line.substring(9));
                k.proto = "json";
                k.json = o;
                JSONObject st = o.optJSONObject("settings");
                if (st == null) st = new JSONObject();
                JSONObject srv = st.optJSONArray("vnext") != null ? st.optJSONArray("vnext").optJSONObject(0)
                        : st.optJSONArray("servers") != null ? st.optJSONArray("servers").optJSONObject(0) : st;
                if (srv == null) srv = new JSONObject();
                k.host = srv.optString("address");
                k.port = srv.optInt("port");
                JSONArray users = srv.optJSONArray("users");
                JSONObject ss = o.optJSONObject("streamSettings");
                JSONObject hy = ss == null ? null : ss.optJSONObject("hysteriaSettings");
                k.uuid = users != null && users.optJSONObject(0) != null ? users.optJSONObject(0).optString("id")
                        : !srv.optString("id").isEmpty() ? srv.optString("id")
                        : !srv.optString("password").isEmpty() ? srv.optString("password")
                        : hy != null ? hy.optString("auth") : "";
                if (ss != null) {
                    k.p.put("type", ss.optString("network", "tcp"));
                    k.p.put("security", ss.optString("security", "none"));
                }
                k.p.put("jproto", o.optString("protocol"));
                k.name = "";
            } else if (low.startsWith("vmess://")) {
                JSONObject j = new JSONObject(b64(line.substring(8)));
                k.proto = "vmess";
                k.host = j.optString("add");
                k.port = Integer.parseInt(j.optString("port", "0").trim());
                k.uuid = j.optString("id");
                k.name = j.optString("ps");
                for (java.util.Iterator<String> it = j.keys(); it.hasNext(); ) {
                    String key = it.next();
                    k.p.put(key, j.optString(key));
                }
            } else if (low.startsWith("ss://")) {
                k.proto = "ss";
                String body = line.substring(5);
                int hash = body.indexOf('#');
                if (hash >= 0) { k.name = Uri.decode(body.substring(hash + 1)); body = body.substring(0, hash); }
                int q = body.indexOf('?');
                if (q >= 0) body = body.substring(0, q); // плагины (obfs и т. п.) не поддерживаем
                String userinfo, hostport;
                int at = body.lastIndexOf('@');
                if (at < 0) { // старый вид: ss://BASE64(method:pass@host:port)
                    String d = b64(body);
                    at = d.lastIndexOf('@');
                    userinfo = d.substring(0, at);
                    hostport = d.substring(at + 1);
                } else {
                    userinfo = Uri.decode(body.substring(0, at));
                    if (!userinfo.contains(":")) userinfo = b64(userinfo);
                    hostport = body.substring(at + 1);
                }
                int c = userinfo.indexOf(':');
                k.p.put("method", userinfo.substring(0, c));
                k.uuid = userinfo.substring(c + 1);
                int pc = hostport.lastIndexOf(':');
                k.host = hostport.substring(0, pc).replace("[", "").replace("]", "");
                k.port = Integer.parseInt(hostport.substring(pc + 1).replaceAll("[^0-9]", ""));
            } else {
                Uri u = Uri.parse(line);
                k.proto = low.startsWith("vless://") ? "vless" : low.startsWith("trojan://") ? "trojan" : "hy2";
                k.uuid = u.getUserInfo();
                k.host = u.getHost();
                k.port = u.getPort() > 0 ? u.getPort() : 443;
                k.name = u.getFragment();
                for (String key : u.getQueryParameterNames()) k.p.put(key, u.getQueryParameter(key));
            }
            if (k.uuid == null || k.uuid.isEmpty() || k.host == null || k.host.isEmpty() || k.port <= 0)
                throw new IllegalArgumentException("Ссылка неполная");
            if (k.name == null) k.name = "";
            return k;
        }

        /** base64 / base64url, с паддингом или без. */
        static String b64(String s) {
            s = s.trim().replace('-', '+').replace('_', '/').replaceAll("\\s", "");
            while (s.length() % 4 != 0) s += "=";
            return new String(android.util.Base64.decode(s, android.util.Base64.DEFAULT), java.nio.charset.StandardCharsets.UTF_8);
        }

        String q(String key, String def) {
            String v = p.get(key);
            return v == null || v.isEmpty() ? def : v;
        }

        /** Подпись под названием: «VLESS · XHTTP · Reality». */
        String describe() {
            String net = q(proto.equals("vmess") ? "net" : "type", "tcp");
            String sec = proto.equals("vmess") ? q("tls", "") : q("security", proto.equals("trojan") || proto.equals("hy2") ? "tls" : "");
            StringBuilder s = new StringBuilder();
            String pr = proto.equals("json") ? q("jproto", "") : proto;
            if (proto.equals("json")) {
                if (pr.equals("hysteria")) return "Hysteria2";
                if (pr.equals("shadowsocks")) return "Shadowsocks";
                pr = pr.equals("vless") ? "vless" : pr.equals("vmess") ? "vmess" : pr.equals("trojan") ? "trojan" : pr;
            }
            switch (pr) {
                case "vless": s.append("VLESS"); break;
                case "vmess": s.append("VMess"); break;
                case "trojan": s.append("Trojan"); break;
                case "ss": return "Shadowsocks";
                case "hy2": return "Hysteria2";
                default: return pr.toUpperCase();
            }
            if (!net.equals("tcp") && !net.equals("raw")) s.append(" · ").append(net.toUpperCase().replace("HTTPUPGRADE", "HTTPUpgrade"));
            if (sec.equals("reality")) s.append(" · Reality");
            else if (sec.equals("tls")) s.append(" · TLS");
            return s.toString();
        }
    }

    /** Профиль маршрута (assets/profiles/happ-mode-*.json). */
    static final class Profile {
        boolean globalProxy;
        List<String> proxySites, proxyIp, directSites, directIp, blockSites, blockIp;

        static Profile parse(String json) throws JSONException {
            JSONObject j = new JSONObject(json);
            Profile p = new Profile();
            Object g = j.opt("GlobalProxy");
            p.globalProxy = Boolean.TRUE.equals(g) || "true".equals(g);
            p.proxySites = list(j, "ProxySites");
            p.proxyIp = list(j, "ProxyIp");
            p.directSites = list(j, "DirectSites");
            p.directIp = list(j, "DirectIp");
            p.blockSites = list(j, "BlockSites");
            p.blockIp = list(j, "BlockIp");
            return p;
        }

        private static List<String> list(JSONObject j, String k) {
            List<String> r = new ArrayList<>();
            JSONArray a = j.optJSONArray(k);
            if (a != null) for (int i = 0; i < a.length(); i++) {
                String s = a.optString(i, "");
                if (!s.isEmpty()) r.add(s);
            }
            return r;
        }

        void applyOverlay(String overlayJson, String mode, boolean allowRunetfreedomTags) {
            if (overlayJson == null || overlayJson.trim().isEmpty()) return;
            JSONObject obj;
            try {
                obj = new JSONObject(overlayJson);
            } catch (Exception ignored) {
                return;
            }
            if ("ai".equals(mode) || "noru".equals(mode)) {
                mergeUnique(proxySites, obj.optJSONArray("proxySites"));
                mergeUnique(proxyIp, obj.optJSONArray("proxyIp"));
            }
            if ("noru".equals(mode)) {
                mergeUnique(directSites, obj.optJSONArray("directSites"));
                mergeUnique(directIp, obj.optJSONArray("directIp"));
                if (allowRunetfreedomTags) {
                    mergeUnique(directSites, obj.optJSONArray("runetfreedomDirectSites"));
                }
            }
        }

        private static void mergeUnique(List<String> target, JSONArray arr) {
            if (arr == null) return;
            java.util.Set<String> existing = new java.util.HashSet<>();
            for (String s : target) existing.add(s.toLowerCase(java.util.Locale.ROOT));
            for (int i = 0; i < arr.length(); i++) {
                String s = arr.optString(i, "").trim();
                if (!s.isEmpty() && existing.add(s.toLowerCase(java.util.Locale.ROOT))) {
                    target.add(s);
                }
            }
        }
    }


    /**
     * Один сервер — обычный выход «proxy». Несколько — балансировщик «proxy»: ядро раз в минуту проверяет
     * каждый сервер через уже открытый канал и ведёт трафик через живой и самый быстрый; если все молчат —
     * через первый (основной).
     */
    /** Локальный вход для обновлений: с паролем, который меняется при каждом запуске приложения. */
    static final int UPD_PORT = 10839, SPD_PORT = 10840;
    static final String UPD_USER = "u" + Long.toHexString(new java.security.SecureRandom().nextLong());
    static final String UPD_PASS = Long.toHexString(new java.security.SecureRandom().nextLong())
            + Long.toHexString(new java.security.SecureRandom().nextLong());

    static String build(List<Link> links, Profile p) throws JSONException {
        if (links.isEmpty()) throw new IllegalArgumentException("Нет ссылки сервера");
        JSONObject sniff = new JSONObject()
                .put("enabled", true)
                .put("destOverride", new JSONArray().put("http").put("tls").put("quic"))
                .put("routeOnly", true);
        JSONObject inbound = new JSONObject()
                .put("tag", "tun-in").put("protocol", "tun")
                .put("settings", new JSONObject().put("name", "xray0").put("mtu", DanyaVpnService.MTU))
                .put("sniffing", sniff);

        boolean many = links.size() > 1;
        JSONArray outbounds = new JSONArray();
        List<String> serverIps = new ArrayList<>(), serverDomains = new ArrayList<>();
        for (int i = 0; i < links.size(); i++) {
            Link l = links.get(i);
            outbounds.put(outbound(l, many ? "proxy-" + (i + 1) : "proxy"));
            // У чужих серверов часто домен вместо IP — для правила «ip» он не годится
            if (l.host.matches("\\d{1,3}(\\.\\d{1,3}){3}")) serverIps.add(l.host + "/32");
            else serverDomains.add("full:" + l.host);
        }
        outbounds.put(new JSONObject().put("tag", "direct").put("protocol", "freedom"));
        outbounds.put(new JSONObject().put("tag", "block").put("protocol", "freedom")
                .put("settings", new JSONObject().put("firewall", new JSONArray()
                        .put(new JSONObject().put("action", "block").put("delay", 0)))));
        outbounds.put(new JSONObject().put("tag", "dns-out").put("protocol", "dns"));
        boolean splitDns = !p.globalProxy || !p.directSites.isEmpty();

        JSONArray rules = new JSONArray();
        // Локальный вход Updater: два фиксированных сервиса на loopback сервера DanyaVPN.
        JSONObject upd = new JSONObject().put("type", "field")
                .put("inboundTag", new JSONArray().put("upd-in"))
                .put("ip", new JSONArray().put("127.0.0.1/32")).put("port", "8088,8089,8090")
                .put(many ? "balancerTag" : "outboundTag", "proxy");
        if (!many && Updater.isTrustedUpdateChannel(links.get(0))) {
            rules.put(upd);
        }
        rules.put(new JSONObject().put("type", "field").put("inboundTag", new JSONArray().put("upd-in")).put("outboundTag", "block"));
        // Проверка скорости из самого приложения (оно идёт мимо туннеля): локальный вход с паролем → всегда через VPN
        rules.put(new JSONObject().put("type", "field").put("inboundTag", new JSONArray().put("spd-in"))
                .put(many ? "balancerTag" : "outboundTag", "proxy"));
        // Перехват порта 53 в встроенный DNS Xray (UseIPv4) во всех режимах, включая full.
        rules.put(new JSONObject().put("type", "field")
                .put("inboundTag", new JSONArray().put("tun-in"))
                .put("network", "tcp,udp").put("port", "53")
                .put("outboundTag", "dns-out"));
        String dnsProxyTag = many ? "proxy-1" : "proxy";
        if (splitDns) {
            rules.put(new JSONObject().put("type", "field")
                    .put("inboundTag", new JSONArray().put("dns-internal"))
                    .put("ip", new JSONArray().put("77.88.8.8/32").put("77.88.8.1/32"))
                    .put("port", "443").put("outboundTag", "direct"));
            rules.put(new JSONObject().put("type", "field")
                    .put("inboundTag", new JSONArray().put("dns-internal"))
                    .put("domain", new JSONArray().put("full:common.dot.dns.yandex.net"))
                    .put("port", "443").put("outboundTag", "direct"));
            rules.put(new JSONObject().put("type", "field")
                    .put("inboundTag", new JSONArray().put("dns-internal"))
                    .put("outboundTag", dnsProxyTag));
        } else {
            rules.put(new JSONObject().put("type", "field")
                    .put("inboundTag", new JSONArray().put("dns-internal"))
                    .put("outboundTag", dnsProxyTag));
        }
        List<String> first = new ArrayList<>(serverIps);
        first.add("geoip:private");
        rule(rules, "ip", first, "direct", false);
        rule(rules, "domain", serverDomains, "direct", false);
        // Торренты — всегда напрямую: сервер их блокирует (жалобы правообладателей хостеру), и так быстрее
        rules.put(new JSONObject().put("type", "field").put("protocol", new JSONArray().put("bittorrent")).put("outboundTag", "direct"));
        // IPv6 в туннель не попадает (Android его блокирует сам), правило — на всякий случай.
        rule(rules, "ip", list("::/0"), "block", false);
        rule(rules, "domain", p.blockSites, "block", false);
        rule(rules, "ip", p.blockIp, "block", false);
        if (!p.proxySites.isEmpty()) {
            JSONArray psQuic = new JSONArray();
            for (String s : p.proxySites) psQuic.put(s);
            rules.put(new JSONObject().put("type", "field")
                    .put("domain", psQuic)
                    .put("network", "udp").put("port", "443")
                    .put("outboundTag", "block"));
        }
        // Sticky IP для ИИ и Google: при «Авто (Топ-3)» всегда идём через proxy-1, без скачков между серверами/странами
        rule(rules, "domain", p.proxySites, many ? "proxy-1" : "proxy", false);
        rule(rules, "ip", p.proxyIp, many ? "proxy-1" : "proxy", false);
        rule(rules, "domain", p.directSites, "direct", false);
        List<String> dip = new ArrayList<>(p.directIp);
        dip.removeAll(serverIps);
        rule(rules, "ip", dip, "direct", false);
        // В глобальных режимах (noru/all) блокируем QUIC (UDP 443) после RU/direct-правил
        if (p.globalProxy) {
            rules.put(new JSONObject().put("type", "field")
                    .put("network", "udp").put("port", "443")
                    .put("outboundTag", "block"));
        }
        JSONObject last = new JSONObject().put("type", "field").put("network", "tcp,udp");
        if (p.globalProxy && many) last.put("balancerTag", "proxy");
        else last.put("outboundTag", p.globalProxy ? "proxy" : "direct");
        rules.put(last);

        JSONObject dnsCfg;
        if (splitDns) {
            JSONArray dnsServers = new JSONArray();
            if (!p.proxySites.isEmpty()) {
                JSONArray ps = new JSONArray();
                for (String s : p.proxySites) ps.put(s);
                dnsServers.put(new JSONObject()
                        .put("address", "1.1.1.1")
                        .put("domains", ps)
                        .put("skipFallback", true));
            }
            if (!p.globalProxy) {
                // Режим B-ai: все домены вне ProxySites идут напрямую — резолвим их через Yandex DoH без NL geo-mismatch.
                dnsServers.put("https://common.dot.dns.yandex.net/dns-query");
            } else {
                JSONArray ruDom = new JSONArray();
                if (!p.directSites.isEmpty()) {
                    for (String s : p.directSites) ruDom.put(s);
                } else {
                    for (String s : new String[]{
                            "geosite:category-ru", "domain:ru", "domain:su", "domain:xn--p1ai",
                            "domain:oneme.app", "domain:vk.com", "domain:vk.me", "domain:userapi.com",
                            "domain:ya.ru", "domain:yandex.net", "domain:yastatic.net",
                            "domain:ozonusercontent.com", "domain:wbbasket.ru", "domain:wbstatic.net",
                            "domain:avito.st", "domain:2gis.com", "domain:gu-st.ru",
                            "domain:tbank.ru", "domain:sberbank.com", "domain:alfabank.com", "domain:vtb.com", "domain:nspk.ru"
                    }) ruDom.put(s);
                }
                for (String sd : serverDomains) ruDom.put(sd);
                dnsServers.put(new JSONObject()
                        .put("address", "https://common.dot.dns.yandex.net/dns-query")
                        .put("skipFallback", true)
                        .put("domains", ruDom));
                dnsServers.put("1.1.1.1").put("8.8.8.8");
            }
            dnsCfg = new JSONObject()
                    .put("tag", "dns-internal")
                    .put("queryStrategy", "UseIPv4")
                    .put("hosts", new JSONObject().put("common.dot.dns.yandex.net",
                            new JSONArray().put("77.88.8.8").put("77.88.8.1")))
                    .put("servers", dnsServers);
        } else {
            dnsCfg = new JSONObject()
                    .put("tag", "dns-internal")
                    .put("servers", new JSONArray().put("1.1.1.1").put("8.8.8.8"))
                    .put("queryStrategy", "UseIPv4");
        }

        JSONObject routing = new JSONObject().put("domainStrategy", "AsIs").put("rules", rules);
        JSONObject cfg = new JSONObject()
                .put("log", new JSONObject().put("loglevel", "warning").put("access", "none"))
                .put("dns", dnsCfg)
                .put("inbounds", new JSONArray().put(inbound).put(new JSONObject()
                        .put("tag", "upd-in").put("protocol", "http")
                        .put("listen", "127.0.0.1").put("port", UPD_PORT)
                        .put("settings", new JSONObject().put("accounts", new JSONArray().put(new JSONObject()
                                .put("user", UPD_USER).put("pass", UPD_PASS)))))
                        .put(new JSONObject()
                        .put("tag", "spd-in").put("protocol", "http")
                        .put("listen", "127.0.0.1").put("port", SPD_PORT)
                        .put("settings", new JSONObject().put("accounts", new JSONArray().put(new JSONObject()
                                .put("user", UPD_USER).put("pass", UPD_PASS))))))
                .put("outbounds", outbounds)
                .put("routing", routing);
        if (many) {
            routing.put("balancers", new JSONArray().put(new JSONObject()
                    .put("tag", "proxy")
                    .put("selector", new JSONArray().put("proxy-"))
                    .put("strategy", new JSONObject().put("type", "leastPing"))
                    .put("fallbackTag", "proxy-1")));
            cfg.put("burstObservatory", new JSONObject()
                    .put("subjectSelector", new JSONArray().put("proxy-"))
                    .put("pingConfig", new JSONObject()
                            .put("destination", "https://www.gstatic.com/generate_204")
                            .put("interval", "5m") // реже — бережём батарею
                            .put("sampling", 2)
                            .put("timeout", "5s")));
        }
        return cfg.toString();
    }

    private static JSONObject flattenOutbound(JSONObject o) throws JSONException {
        JSONObject st = o.optJSONObject("settings");
        if (st == null) return o;
        String proto = o.optString("protocol");
        if ("vless".equals(proto)) {
            JSONArray vnext = st.optJSONArray("vnext");
            if (vnext == null || vnext.length() == 0) return o;
            JSONObject srv = vnext.optJSONObject(0);
            if (srv == null) return o;
            JSONObject flat = new JSONObject();
            if (srv.has("address")) flat.put("address", srv.get("address"));
            if (srv.has("port")) flat.put("port", srv.get("port"));
            JSONArray users = srv.optJSONArray("users");
            if (users != null && users.length() > 0 && users.optJSONObject(0) != null) {
                JSONObject u = users.optJSONObject(0);
                if (u.has("id")) flat.put("id", u.get("id"));
                flat.put("encryption", u.has("encryption") ? u.get("encryption") : "none");
                String flow = u.optString("flow", "");
                if (!flow.isEmpty()) flat.put("flow", flow);
                if (u.has("level")) flat.put("level", u.get("level"));
            }
            if (st.has("reverse")) flat.put("reverse", st.get("reverse"));
            o.put("settings", flat);
        } else if ("vmess".equals(proto)) {
            JSONArray vnext = st.optJSONArray("vnext");
            if (vnext == null || vnext.length() == 0) return o;
            JSONObject srv = vnext.optJSONObject(0);
            if (srv == null) return o;
            JSONObject flat = new JSONObject();
            if (srv.has("address")) flat.put("address", srv.get("address"));
            if (srv.has("port")) flat.put("port", srv.get("port"));
            JSONArray users = srv.optJSONArray("users");
            if (users != null && users.length() > 0 && users.optJSONObject(0) != null) {
                JSONObject u = users.optJSONObject(0);
                if (u.has("id")) flat.put("id", u.get("id"));
                if (u.has("alterId")) flat.put("alterId", u.get("alterId"));
                if (u.has("security")) flat.put("security", u.get("security"));
                if (u.has("level")) flat.put("level", u.get("level"));
            }
            o.put("settings", flat);
        } else if ("trojan".equals(proto)) {
            JSONArray servers = st.optJSONArray("servers");
            if (servers == null || servers.length() == 0) return o;
            JSONObject srv = servers.optJSONObject(0);
            if (srv == null) return o;
            JSONObject flat = new JSONObject();
            if (srv.has("address")) flat.put("address", srv.get("address"));
            if (srv.has("port")) flat.put("port", srv.get("port"));
            if (srv.has("password")) flat.put("password", srv.get("password"));
            if (srv.has("level")) flat.put("level", srv.get("level"));
            o.put("settings", flat);
        } else if ("shadowsocks".equals(proto)) {
            JSONArray servers = st.optJSONArray("servers");
            if (servers == null || servers.length() == 0) return o;
            JSONObject srv = servers.optJSONObject(0);
            if (srv == null) return o;
            JSONObject flat = new JSONObject();
            if (srv.has("address")) flat.put("address", srv.get("address"));
            if (srv.has("port")) flat.put("port", srv.get("port"));
            if (srv.has("method")) flat.put("method", srv.get("method"));
            if (srv.has("password")) flat.put("password", srv.get("password"));
            if (srv.has("uot")) flat.put("uot", srv.get("uot"));
            if (srv.has("level")) flat.put("level", srv.get("level"));
            o.put("settings", flat);
        }
        return o;
    }

    /** Выход Xray для любой поддерживаемой ссылки. */
    static JSONObject outbound(Link l, String tag) throws JSONException {
        if ("json".equals(l.proto)) return flattenOutbound(new JSONObject(l.json.toString())).put("tag", tag);
        JSONObject o = new JSONObject().put("tag", tag);
        switch (l.proto) {
            case "vmess": {
                o.put("protocol", "vmess").put("settings", new JSONObject()
                        .put("address", l.host)
                        .put("port", l.port)
                        .put("id", l.uuid)
                        .put("alterId", parseInt(l.q("aid", "0")))
                        .put("security", l.q("scy", "auto")));
                // поля vmess-JSON → общий вид
                String net = l.q("net", "tcp");
                String sec = l.q("tls", "");
                o.put("streamSettings", stream(net, sec.equals("tls") ? "tls" : sec.equals("reality") ? "reality" : "none",
                        l.q("sni", l.q("host", "")), l.q("fp", "chrome"), l.q("alpn", ""), l.q("path", ""), l.q("host", ""),
                        l.q("type", ""), l, true));
                return o;
            }
            case "trojan":
                o.put("protocol", "trojan").put("settings", new JSONObject()
                        .put("address", l.host)
                        .put("port", l.port)
                        .put("password", l.uuid));
                break;
            case "ss":
                return o.put("protocol", "shadowsocks").put("settings", new JSONObject()
                        .put("address", l.host)
                        .put("port", l.port)
                        .put("method", l.q("method", "aes-128-gcm"))
                        .put("password", l.uuid));
            case "hy2": {
                // Xray 26: протокол «hysteria» версии 2 поверх своего транспорта и TLS
                // Xray 26: allowInsecure убран — самоподписанный сертификат только через закрепление (pinSHA256)
                JSONObject tls = new JSONObject().put("serverName", l.q("sni", l.host));
                if (!l.q("pinSHA256", "").isEmpty()) tls.put("pinnedPeerCertSha256", l.q("pinSHA256", "").replace(":", "").toLowerCase());
                return o.put("protocol", "hysteria").put("settings", new JSONObject().put("version", 2)
                                .put("address", l.host).put("port", l.port))
                        .put("streamSettings", new JSONObject().put("network", "hysteria").put("security", "tls")
                                .put("tlsSettings", tls)
                                .put("hysteriaSettings", new JSONObject().put("version", 2).put("auth", l.uuid)));
            }
            default: { // vless (плоский формат settings для Xray 26.12+)
                JSONObject flat = new JSONObject()
                        .put("address", l.host)
                        .put("port", l.port)
                        .put("id", l.uuid)
                        .put("encryption", l.q("encryption", "none"));
                if (!l.q("flow", "").isEmpty()) flat.put("flow", l.q("flow", ""));
                o.put("protocol", "vless").put("settings", flat);
            }
        }
        // vless / trojan: параметры из query
        String sec = l.q("security", l.proto.equals("trojan") ? "tls" : "none");
        o.put("streamSettings", stream(l.q("type", "tcp"), sec, l.q("sni", ""), l.q("fp", "chrome"), l.q("alpn", ""),
                l.q("path", ""), l.q("host", ""), l.q("headerType", ""), l, false));
        return o;
    }

    private static JSONObject stream(String net, String sec, String sni, String fp, String alpn, String path, String host,
                                     String headerType, Link l, boolean vmess) throws JSONException {
        if (net.equals("raw")) net = "tcp";
        if (net.equals("h2")) net = "http";
        JSONObject s = new JSONObject().put("network", net).put("security", sec);
        if (sec.equals("reality")) {
            s.put("realitySettings", new JSONObject().put("serverName", sni).put("fingerprint", fp)
                    .put("publicKey", l.q("pbk", "")).put("shortId", l.q("sid", "")).put("spiderX", l.q("spx", "")));
        } else if (sec.equals("tls")) {
            JSONObject t = new JSONObject().put("fingerprint", fp);
            if (!sni.isEmpty()) t.put("serverName", sni);
            if (!alpn.isEmpty()) t.put("alpn", new JSONArray(java.util.Arrays.asList(alpn.split(","))));
            // allowInsecure в Xray 26 убран; если в ссылке есть отпечаток сертификата — закрепляем его
            String pin = l.q("pcs", l.q("pinSHA256", ""));
            if (!pin.isEmpty()) t.put("pinnedPeerCertSha256", pin.replace(":", "").toLowerCase());
            s.put("tlsSettings", t);
        }
        switch (net) {
            case "ws":
                s.put("wsSettings", new JSONObject().put("path", path.isEmpty() ? "/" : path).put("host", host));
                break;
            case "grpc":
                s.put("grpcSettings", new JSONObject().put("serviceName", vmess ? path : l.q("serviceName", path))
                        .put("multiMode", "multi".equals(l.q("mode", ""))));
                break;
            case "httpupgrade":
                s.put("httpupgradeSettings", new JSONObject().put("path", path.isEmpty() ? "/" : path).put("host", host));
                break;
            case "xhttp": case "splithttp": {
                s.put("network", "xhttp");
                s.put("sockopt", new JSONObject().put("tcpNoDelay", true));
                // xmux не трогаем (умолчания ядра). В 1.4.3 пробовали maxConcurrency 4-8 и замену соединений
                // каждые 10–15 мин: телефон держал ~24 соединения к серверу вместо 3–5, а новые соединения
                // из дома (МГТС) начали через раз зависать — откатили в 1.4.4.
                JSONObject x = new JSONObject().put("path", path.isEmpty() ? "/" : path).put("mode", l.q("mode", "auto"));
                if (!host.isEmpty()) x.put("host", host);
                String extra = l.q("extra", "");
                if (!extra.isEmpty()) try { x.put("extra", new JSONObject(extra)); } catch (Exception ignored) { }
                s.put("xhttpSettings", x);
                break;
            }
            case "tcp":
                s.put("sockopt", new JSONObject().put("tcpNoDelay", true));
                if ("http".equals(headerType))
                    s.put("tcpSettings", new JSONObject().put("header", new JSONObject().put("type", "http")
                            .put("request", new JSONObject().put("path", new JSONArray().put(path.isEmpty() ? "/" : path))
                                    .put("headers", new JSONObject().put("Host", new JSONArray().put(host))))));
                break;
        }
        return s;
    }

    private static int parseInt(String s) { try { return Integer.parseInt(s.trim()); } catch (Exception e) { return 0; } }

    /** Минимальный конфиг для замера одного сервера (до подключения VPN). */
    static String probe(Link l) throws JSONException {
        return new JSONObject()
                .put("log", new JSONObject().put("loglevel", "none"))
                .put("outbounds", new JSONArray().put(outbound(l, "proxy")))
                .toString();
    }

    private static List<String> list(String... s) {
        List<String> r = new ArrayList<>();
        for (String x : s) r.add(x);
        return r;
    }

    /** viaBalancer: при нескольких серверах «proxy» — это балансировщик, а не отдельный выход. */
    private static void rule(JSONArray rules, String field, List<String> items, String tag, boolean viaBalancer) throws JSONException {
        if (items.isEmpty()) return;
        JSONArray a = new JSONArray();
        for (String s : items) a.put(s);
        rules.put(new JSONObject().put("type", "field").put(field, a).put(viaBalancer ? "balancerTag" : "outboundTag", tag));
    }
}
