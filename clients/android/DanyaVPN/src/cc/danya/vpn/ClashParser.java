package cc.danya.vpn;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

/**
 * Минимальный парсер Clash / Mihomo YAML (секция proxies:) без внешних зависимостей (Java 8).
 * Поддерживает inline ({...}) и block-стиль для vless, vmess, trojan, ss, hysteria2.
 */
final class ClashParser {
    private ClashParser() {}

    static boolean looksLikeClashYaml(String text) {
        if (text == null) return false;
        String clean = stripBom(text);
        String[] lines = clean.split("\\r?\\n");
        for (String raw : lines) {
            if (raw.isEmpty() || Character.isWhitespace(raw.charAt(0))) continue;
            String t = stripInlineComment(raw).trim();
            if (t.startsWith("proxies:")) return true;
        }
        return false;
    }

    static List<XrayConfig.Link> parse(String text) {
        List<XrayConfig.Link> result = new ArrayList<>();
        if (text == null || text.trim().isEmpty()) return result;

        String yaml = text;
        if (!looksLikeClashYaml(yaml)) {
            try {
                String decoded = XrayConfig.Link.b64(yaml);
                if (!looksLikeClashYaml(decoded)) return result;
                yaml = decoded;
            } catch (Exception ignored) {
                return result;
            }
        }

        List<Map<String, Object>> items = parseProxiesSection(yaml);
        Set<String> seen = new HashSet<>();
        for (Map<String, Object> map : items) {
            try {
                XrayConfig.Link link = toLink(map);
                if (link != null && seen.add(link.raw)) {
                    result.add(link);
                }
            } catch (Exception ignored) {
                // неподдерживаемый или повреждённый узел пропускаем
            }
        }
        return result;
    }

    private static String stripBom(String s) {
        return !s.isEmpty() && s.charAt(0) == '\uFEFF' ? s.substring(1) : s;
    }

    private static List<Map<String, Object>> parseProxiesSection(String yaml) {
        String normalized = stripBom(yaml).replace("\r\n", "\n").replace('\r', '\n');
        String[] lines = normalized.split("\n", -1);
        int start = -1;
        for (int i = 0; i < lines.length; i++) {
            String raw = lines[i];
            if (raw.isEmpty() || Character.isWhitespace(raw.charAt(0))) continue;
            if (stripInlineComment(raw).trim().startsWith("proxies:")) {
                start = i + 1;
                break;
            }
        }
        List<Map<String, Object>> items = new ArrayList<>();
        if (start < 0) return items;

        int iLine = start;
        while (iLine < lines.length) {
            String raw = lines[iLine];
            String stripped = stripInlineComment(raw);
            if (stripped.trim().isEmpty()) {
                iLine++;
                continue;
            }
            int indent = countIndent(raw);
            String content = stripped.trim();
            if (indent == 0 && !content.startsWith("-")) break;
            if (!content.startsWith("-")) {
                iLine++;
                continue;
            }

            String afterDash = content.length() > 1 ? content.substring(1).trim() : "";
            if (afterDash.startsWith("{")) {
                StringBuilder sb = new StringBuilder(afterDash);
                while (!isFlowBalanced(sb.toString()) && iLine + 1 < lines.length) {
                    iLine++;
                    sb.append(' ').append(stripInlineComment(lines[iLine]).trim());
                }
                Object parsed = parseFlowValue(sb.toString());
                if (parsed instanceof Map) {
                    @SuppressWarnings("unchecked")
                    Map<String, Object> flowMap = (Map<String, Object>) parsed;
                    items.add(flowMap);
                }
                iLine++;
                continue;
            }

            Map<String, Object> item = new LinkedHashMap<>();
            int dashIndent = indent;
            int fieldIndent = -1;
            if (!afterDash.isEmpty()) {
                String[] kv = splitKeyValue(afterDash);
                if (kv != null) {
                    fieldIndent = dashIndent + 2;
                    putLower(item, kv[0], parseScalarOrFlow(kv[1]));
                }
            }
            iLine++;

            List<Integer> indentStack = new ArrayList<>();
            List<Map<String, Object>> mapStack = new ArrayList<>();
            indentStack.add(fieldIndent > 0 ? fieldIndent : dashIndent + 1);
            mapStack.add(item);

            String pendingListKey = null;
            int pendingListIndent = -1;
            Map<String, Object> pendingListOwner = null;

            while (iLine < lines.length) {
                String subRaw = lines[iLine];
                String subStripped = stripInlineComment(subRaw);
                if (subStripped.trim().isEmpty()) {
                    iLine++;
                    continue;
                }
                int subIndent = countIndent(subRaw);
                String subContent = subStripped.trim();

                if (subIndent <= dashIndent && (subIndent == 0 || subContent.startsWith("-"))) {
                    break;
                }

                if (subContent.startsWith("-") && pendingListKey != null && pendingListOwner != null && subIndent >= pendingListIndent) {
                    String valText = subContent.length() > 1 ? subContent.substring(1).trim() : "";
                    Object existing = pendingListOwner.get(pendingListKey);
                    List<Object> list;
                    if (existing instanceof List) {
                        @SuppressWarnings("unchecked")
                        List<Object> cast = (List<Object>) existing;
                        list = cast;
                    } else {
                        list = new ArrayList<>();
                        pendingListOwner.put(pendingListKey, list);
                    }
                    list.add(parseScalarOrFlow(valText));
                    iLine++;
                    continue;
                }

                pendingListKey = null;
                pendingListOwner = null;

                while (indentStack.size() > 1 && subIndent < indentStack.get(indentStack.size() - 1)) {
                    indentStack.remove(indentStack.size() - 1);
                    mapStack.remove(mapStack.size() - 1);
                }

                String[] kv = splitKeyValue(subContent);
                if (kv == null) {
                    iLine++;
                    continue;
                }

                Map<String, Object> current = mapStack.get(mapStack.size() - 1);
                String k = kv[0].toLowerCase(Locale.ROOT);
                String v = kv[1];
                if (v.isEmpty()) {
                    int next = peekNextContentLine(lines, iLine + 1);
                    if (next >= 0 && countIndent(lines[next]) > subIndent && lines[next].trim().startsWith("-")) {
                        current.put(k, new ArrayList<>());
                        pendingListKey = k;
                        pendingListIndent = subIndent;
                        pendingListOwner = current;
                    } else {
                        Map<String, Object> child = new LinkedHashMap<>();
                        current.put(k, child);
                        indentStack.add(subIndent + 1);
                        mapStack.add(child);
                    }
                } else {
                    current.put(k, parseScalarOrFlow(v));
                }
                iLine++;
            }

            if (!item.isEmpty()) items.add(item);
        }
        return items;
    }

    private static void putLower(Map<String, Object> map, String key, Object val) {
        map.put(key.toLowerCase(Locale.ROOT), val);
    }

    private static int peekNextContentLine(String[] lines, int from) {
        for (int i = from; i < lines.length; i++) {
            if (!stripInlineComment(lines[i]).trim().isEmpty()) return i;
        }
        return -1;
    }

    private static int countIndent(String s) {
        int n = 0;
        while (n < s.length() && s.charAt(n) == ' ') n++;
        return n;
    }

    private static String stripInlineComment(String line) {
        boolean inSingle = false, inDouble = false;
        for (int i = 0; i < line.length(); i++) {
            char c = line.charAt(i);
            if (c == '\\' && inDouble && i + 1 < line.length()) {
                i++;
                continue;
            }
            if (c == '\'' && !inDouble) {
                inSingle = !inSingle;
                continue;
            }
            if (c == '"' && !inSingle) {
                inDouble = !inDouble;
                continue;
            }
            if (c == '#' && !inSingle && !inDouble) {
                if (i == 0 || Character.isWhitespace(line.charAt(i - 1))) {
                    return line.substring(0, i);
                }
            }
        }
        return line;
    }

    private static String[] splitKeyValue(String s) {
        boolean inSingle = false, inDouble = false;
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c == '\\' && inDouble && i + 1 < s.length()) {
                i++;
                continue;
            }
            if (c == '\'' && !inDouble) {
                inSingle = !inSingle;
                continue;
            }
            if (c == '"' && !inSingle) {
                inDouble = !inDouble;
                continue;
            }
            if (c == ':' && !inSingle && !inDouble) {
                if (i + 1 == s.length() || Character.isWhitespace(s.charAt(i + 1))) {
                    String key = unquote(s.substring(0, i).trim());
                    String val = i + 1 < s.length() ? s.substring(i + 1).trim() : "";
                    return key.isEmpty() ? null : new String[]{key, val};
                }
            }
        }
        return null;
    }

    private static boolean isFlowBalanced(String s) {
        int braces = 0, brackets = 0;
        boolean inSingle = false, inDouble = false;
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c == '\\' && inDouble && i + 1 < s.length()) {
                i++;
                continue;
            }
            if (c == '\'' && !inDouble) {
                inSingle = !inSingle;
                continue;
            }
            if (c == '"' && !inSingle) {
                inDouble = !inDouble;
                continue;
            }
            if (inSingle || inDouble) continue;
            if (c == '{') braces++;
            else if (c == '}') braces--;
            else if (c == '[') brackets++;
            else if (c == ']') brackets--;
        }
        return braces <= 0 && brackets <= 0 && !inSingle && !inDouble;
    }

    private static Object parseScalarOrFlow(String s) {
        String t = s.trim();
        if (t.isEmpty()) return "";
        if (t.startsWith("{") || t.startsWith("[")) return parseFlowValue(t);
        return unquote(t);
    }

    private static Object parseFlowValue(String s) {
        int[] pos = new int[]{0};
        return readFlow(s, pos);
    }

    private static void skipWs(String s, int[] pos) {
        while (pos[0] < s.length() && Character.isWhitespace(s.charAt(pos[0]))) pos[0]++;
    }

    private static Object readFlow(String s, int[] pos) {
        skipWs(s, pos);
        if (pos[0] >= s.length()) return "";
        char c = s.charAt(pos[0]);
        if (c == '{') {
            pos[0]++;
            Map<String, Object> map = new LinkedHashMap<>();
            while (pos[0] < s.length()) {
                skipWs(s, pos);
                if (pos[0] >= s.length()) break;
                char cur = s.charAt(pos[0]);
                if (cur == '}') {
                    pos[0]++;
                    break;
                }
                if (cur == ',') {
                    pos[0]++;
                    continue;
                }
                String key = readFlowKey(s, pos).toLowerCase(Locale.ROOT);
                skipWs(s, pos);
                if (pos[0] < s.length() && s.charAt(pos[0]) == ':') pos[0]++;
                Object val = readFlow(s, pos);
                if (!key.isEmpty()) map.put(key, val);
            }
            return map;
        }
        if (c == '[') {
            pos[0]++;
            List<Object> list = new ArrayList<>();
            while (pos[0] < s.length()) {
                skipWs(s, pos);
                if (pos[0] >= s.length()) break;
                char cur = s.charAt(pos[0]);
                if (cur == ']') {
                    pos[0]++;
                    break;
                }
                if (cur == ',') {
                    pos[0]++;
                    continue;
                }
                list.add(readFlow(s, pos));
            }
            return list;
        }
        if (c == '\'' || c == '"') return readQuoted(s, pos);
        int start = pos[0];
        while (pos[0] < s.length()) {
            char ch = s.charAt(pos[0]);
            if (ch == ',' || ch == '}' || ch == ']') break;
            pos[0]++;
        }
        return unquote(s.substring(start, pos[0]).trim());
    }

    private static String readFlowKey(String s, int[] pos) {
        skipWs(s, pos);
        if (pos[0] >= s.length()) return "";
        char c = s.charAt(pos[0]);
        if (c == '\'' || c == '"') return readQuoted(s, pos);
        int start = pos[0];
        while (pos[0] < s.length()) {
            char ch = s.charAt(pos[0]);
            if (ch == ':' || ch == ',' || ch == '}') break;
            pos[0]++;
        }
        return s.substring(start, pos[0]).trim();
    }

    private static String readQuoted(String s, int[] pos) {
        char quote = s.charAt(pos[0]++);
        StringBuilder sb = new StringBuilder();
        while (pos[0] < s.length()) {
            char c = s.charAt(pos[0]++);
            if (quote == '"' && c == '\\' && pos[0] < s.length()) {
                char n = s.charAt(pos[0]++);
                if (n == 'n') sb.append('\n');
                else if (n == 'r') sb.append('\r');
                else if (n == 't') sb.append('\t');
                else sb.append(n);
                continue;
            }
            if (quote == '\'' && c == '\'' && pos[0] < s.length() && s.charAt(pos[0]) == '\'') {
                sb.append('\'');
                pos[0]++;
                continue;
            }
            if (c == quote) break;
            sb.append(c);
        }
        return sb.toString();
    }

    private static String unquote(String s) {
        if (s.length() >= 2 && s.charAt(0) == '"' && s.charAt(s.length() - 1) == '"') {
            return readQuoted(s, new int[]{0});
        }
        if (s.length() >= 2 && s.charAt(0) == '\'' && s.charAt(s.length() - 1) == '\'') {
            return readQuoted(s, new int[]{0});
        }
        return s;
    }

    private static String str(Map<String, Object> m, String key, String def) {
        if (m == null) return def;
        Object v = m.get(key.toLowerCase(Locale.ROOT));
        if (v instanceof String) {
            String s = (String) v;
            return s.isEmpty() ? def : s;
        }
        return def;
    }

    private static int num(Map<String, Object> m, String key, int def) {
        try {
            return Integer.parseInt(str(m, key, "").trim());
        } catch (Exception ignored) {
            return def;
        }
    }

    private static boolean bool(Map<String, Object> m, String key) {
        String s = str(m, key, "").toLowerCase(Locale.ROOT);
        return "true".equals(s) || "yes".equals(s) || "1".equals(s);
    }

    @SuppressWarnings("unchecked")
    private static Map<String, Object> dict(Map<String, Object> m, String key) {
        if (m == null) return null;
        Object v = m.get(key.toLowerCase(Locale.ROOT));
        return v instanceof Map ? (Map<String, Object>) v : null;
    }

    private static List<String> strList(Map<String, Object> m, String key) {
        if (m == null) return Collections.emptyList();
        Object v = m.get(key.toLowerCase(Locale.ROOT));
        List<String> r = new ArrayList<>();
        if (v instanceof List) {
            for (Object item : (List<?>) v) {
                if (item instanceof String && !((String) item).isEmpty()) r.add((String) item);
            }
        } else if (v instanceof String && !((String) v).isEmpty()) {
            r.add((String) v);
        }
        return r;
    }

    private static XrayConfig.Link toLink(Map<String, Object> m) throws Exception {
        String type = str(m, "type", "").toLowerCase(Locale.ROOT);
        String server = str(m, "server", "");
        int port = num(m, "port", 0);
        String name = str(m, "name", server);
        if (server.isEmpty() || port <= 0 || port > 65535) return null;

        JSONObject ob;
        if ("vless".equals(type)) {
            String uuid = str(m, "uuid", "");
            if (uuid.isEmpty()) return null;
            JSONObject settings = new JSONObject()
                    .put("address", server)
                    .put("port", port)
                    .put("id", uuid)
                    .put("encryption", str(m, "encryption", "none"));
            String flow = str(m, "flow", "");
            if (!flow.isEmpty()) settings.put("flow", flow);
            ob = new JSONObject()
                    .put("protocol", "vless")
                    .put("settings", settings)
                    .put("streamSettings", buildStream(m, server, false));
        } else if ("vmess".equals(type)) {
            String uuid = str(m, "uuid", "");
            if (uuid.isEmpty()) return null;
            ob = new JSONObject()
                    .put("protocol", "vmess")
                    .put("settings", new JSONObject()
                            .put("address", server)
                            .put("port", port)
                            .put("id", uuid)
                            .put("alterId", num(m, "alterid", 0))
                            .put("security", str(m, "cipher", "auto")))
                    .put("streamSettings", buildStream(m, server, false));
        } else if ("trojan".equals(type)) {
            String pw = str(m, "password", "");
            if (pw.isEmpty()) return null;
            ob = new JSONObject()
                    .put("protocol", "trojan")
                    .put("settings", new JSONObject()
                            .put("address", server)
                            .put("port", port)
                            .put("password", pw))
                    .put("streamSettings", buildStream(m, server, true));
        } else if ("ss".equals(type)) {
            String cipher = str(m, "cipher", "");
            String pw = str(m, "password", "");
            if (cipher.isEmpty() || pw.isEmpty() || !str(m, "plugin", "").isEmpty()) return null;
            ob = new JSONObject()
                    .put("protocol", "shadowsocks")
                    .put("settings", new JSONObject()
                            .put("address", server)
                            .put("port", port)
                            .put("method", cipher)
                            .put("password", pw));
        } else if ("hysteria2".equals(type)) {
            if (!str(m, "obfs", "").isEmpty()) return null;
            String auth = str(m, "password", str(m, "auth", ""));
            if (auth.isEmpty()) return null;
            JSONObject tls = new JSONObject()
                    .put("serverName", str(m, "sni", str(m, "servername", server)));
            List<String> alpn = strList(m, "alpn");
            if (!alpn.isEmpty()) tls.put("alpn", new JSONArray(alpn));
            String pin = str(m, "fingerprint", "").replace(":", "");
            if (pin.matches("[0-9a-fA-F]{64}")) {
                tls.put("pinnedPeerCertSha256", pin.toLowerCase(Locale.ROOT));
            }
            ob = new JSONObject()
                    .put("protocol", "hysteria")
                    .put("settings", new JSONObject().put("version", 2).put("address", server).put("port", port))
                    .put("streamSettings", new JSONObject()
                            .put("network", "hysteria")
                            .put("security", "tls")
                            .put("tlsSettings", tls)
                            .put("hysteriaSettings", new JSONObject().put("version", 2).put("auth", auth)));
        } else {
            return null;
        }
        return XrayConfig.Link.fromOutbound(ob, name);
    }

    private static JSONObject buildStream(Map<String, Object> m, String server, boolean defaultTls) throws Exception {
        String net = str(m, "network", "tcp").toLowerCase(Locale.ROOT);
        if ("raw".equals(net)) net = "tcp";
        if ("h2".equals(net)) net = "http";
        if ("splithttp".equals(net)) net = "xhttp";

        Map<String, Object> reality = dict(m, "reality-opts");
        boolean hasReality = reality != null && !str(reality, "public-key", "").isEmpty();
        boolean useTls = defaultTls || bool(m, "tls");
        String sec = hasReality ? "reality" : useTls ? "tls" : "none";
        String sni = str(m, "servername", str(m, "sni", server));
        String fp = str(m, "client-fingerprint", "chrome");

        JSONObject ss = new JSONObject().put("network", net).put("security", sec);
        if ("reality".equals(sec)) {
            ss.put("realitySettings", new JSONObject()
                    .put("serverName", sni)
                    .put("fingerprint", fp)
                    .put("publicKey", str(reality, "public-key", ""))
                    .put("shortId", str(reality, "short-id", ""))
                    .put("spiderX", str(reality, "spider-x", "")));
        } else if ("tls".equals(sec)) {
            JSONObject tls = new JSONObject().put("serverName", sni).put("fingerprint", fp);
            List<String> alpn = strList(m, "alpn");
            if (!alpn.isEmpty()) tls.put("alpn", new JSONArray(alpn));
            String pin = str(m, "fingerprint", "").replace(":", "");
            if (pin.matches("[0-9a-fA-F]{64}")) {
                tls.put("pinnedPeerCertSha256", pin.toLowerCase(Locale.ROOT));
            }
            ss.put("tlsSettings", tls);
        }

        if ("ws".equals(net)) {
            Map<String, Object> ws = dict(m, "ws-opts");
            String path = ws != null ? str(ws, "path", "/") : "/";
            Map<String, Object> headers = ws != null ? dict(ws, "headers") : null;
            String host = headers != null ? str(headers, "host", "") : "";
            JSONObject wsObj = new JSONObject().put("path", path);
            if (!host.isEmpty()) wsObj.put("host", host);
            ss.put("wsSettings", wsObj);
        } else if ("grpc".equals(net)) {
            Map<String, Object> grpc = dict(m, "grpc-opts");
            String svc = grpc != null ? str(grpc, "grpc-service-name", str(grpc, "servicename", "")) : "";
            ss.put("grpcSettings", new JSONObject().put("serviceName", svc).put("multiMode", false));
        } else if ("httpupgrade".equals(net)) {
            Map<String, Object> opts = dict(m, "ws-opts");
            if (opts == null) opts = dict(m, "httpupgrade-opts");
            String path = opts != null ? str(opts, "path", "/") : "/";
            Map<String, Object> headers = opts != null ? dict(opts, "headers") : null;
            String host = headers != null ? str(headers, "host", "") : str(opts, "host", "");
            JSONObject hu = new JSONObject().put("path", path);
            if (!host.isEmpty()) hu.put("host", host);
            ss.put("httpupgradeSettings", hu);
        } else if ("xhttp".equals(net)) {
            Map<String, Object> xopts = dict(m, "xhttp-opts");
            if (xopts == null) xopts = dict(m, "splithttp-opts");
            JSONObject x = new JSONObject()
                    .put("path", xopts != null ? str(xopts, "path", "/") : "/")
                    .put("mode", xopts != null ? str(xopts, "mode", "auto") : "auto");
            String host = xopts != null ? str(xopts, "host", "") : "";
            if (!host.isEmpty()) x.put("host", host);
            ss.put("xhttpSettings", x);
        } else if ("http".equals(net)) {
            Map<String, Object> h2 = dict(m, "h2-opts");
            JSONObject httpObj = new JSONObject();
            if (h2 != null) {
                String path = str(h2, "path", "");
                if (!path.isEmpty()) httpObj.put("path", path);
                List<String> hosts = strList(h2, "host");
                if (!hosts.isEmpty()) httpObj.put("host", new JSONArray(hosts));
            }
            ss.put("httpSettings", httpObj);
        }
        return ss;
    }
}
