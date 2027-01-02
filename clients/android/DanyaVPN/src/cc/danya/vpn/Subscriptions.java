package cc.danya.vpn;

import android.content.Context;
import android.util.Base64;
import android.util.Log;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.Proxy;
import java.net.URL;
import java.util.List;

/**
 * Подписки (ссылка https://…, как в Happ/INCY): список серверов, который обновляется сам.
 * Батарея: обновляем только когда открыто приложение или включается VPN, и не чаще раза в 6 часов.
 * Пока VPN активен, подключается или держит Kill Switch, запросы идут строго через VPN (без прямого обхода).
 */
final class Subscriptions {
    private static final String TAG = "DanyaVPN";
    static final long REFRESH_MS = 6 * 3600_000L;
    private static volatile boolean busy;

    static boolean looksLikeSub(String s) {
        s = s.trim().toLowerCase();
        return (s.startsWith("https://") || s.startsWith("http://")) && !s.contains("\n");
    }

    /** Добавить подписку и сразу загрузить. Возвращает текст для пользователя. */
    static boolean permitted(String address) {
        try {
            URL u = new URL(address.trim());
            return ("https".equals(u.getProtocol()) && !u.getHost().isEmpty())
                    || ("http".equals(u.getProtocol()) && "127.0.0.1".equals(u.getHost()));
        } catch (Exception invalid) { return false; }
    }

    static String add(Context c, String url) {
        if (!permitted(url)) return "Ошибка подписки: нужен корректный HTTPS-адрес";
        Prefs p = new Prefs(c);
        List<Prefs.Sub> subs = p.subs();
        for (Prefs.Sub s : subs) if (s.url.equals(url.trim())) return refreshOne(c, s.id, true);
        Prefs.Sub s = new Prefs.Sub();
        s.id = Long.toHexString(System.nanoTime());
        s.url = url.trim();
        try { s.name = new URL(s.url).getHost(); } catch (Exception e) { s.name = "Подписка"; }
        subs.add(s);
        p.saveSubs(subs);
        String r = refreshOne(c, s.id, true);
        if (r.startsWith("Ошибка")) { // не загрузилась — не оставляем пустую
            List<Prefs.Sub> l = p.subs();
            for (int i = 0; i < l.size(); i++) if (l.get(i).id.equals(s.id) && l.get(i).servers.isEmpty()) { l.remove(i); break; }
            p.saveSubs(l);
        }
        return r;
    }

    /** Обновить устаревшие подписки в фоне (если прошло больше 6 часов). */
    static void refreshStaleAsync(Context ctx, Runnable done) {
        final Context c = ctx.getApplicationContext();
        if (busy) return;
        boolean stale = false;
        for (Prefs.Sub s : new Prefs(c).subs()) if (System.currentTimeMillis() - s.updated > REFRESH_MS) stale = true;
        if (!stale) return;
        busy = true;
        new Thread(() -> {
            try {
                for (Prefs.Sub s : new Prefs(c).subs())
                    if (System.currentTimeMillis() - s.updated > REFRESH_MS) refreshOne(c, s.id, false);
            } finally {
                busy = false;
                if (done != null) new android.os.Handler(android.os.Looper.getMainLooper()).post(done);
            }
        }, "danya-subs").start();
    }

    /** Загрузить одну подписку. Если выбранный сервер из неё пропал — выбор переходит на первый свой. */
    static String refreshOne(Context c, String id, boolean manual) {
        Prefs p = new Prefs(c);
        List<Prefs.Sub> subs = p.subs();
        Prefs.Sub s = null;
        for (Prefs.Sub x : subs) if (x.id.equals(id)) s = x;
        if (s == null) return "Ошибка: подписка не найдена";
        if (!permitted(s.url)) return "Ошибка подписки: для внешних адресов требуется HTTPS";
        try {
            String[] meta = new String[2];
            String body = fetch(s.url, meta);
            String text = body.trim();
            List<Prefs.Server> found = new java.util.ArrayList<>();
            if (text.startsWith("[") || text.startsWith("{")) {
                // JSON-подписка: массив готовых конфигов Xray с «remarks». Берём первый выход каждого
                // (сам сервер; остальные — запасные балансировщика), «Автоматический выбор» пропускаем.
                org.json.JSONArray arr = text.startsWith("[") ? new org.json.JSONArray(text) : new org.json.JSONArray().put(new org.json.JSONObject(text));
                java.util.Set<String> seen = new java.util.HashSet<>();
                for (int i = 0; i < arr.length(); i++) {
                    org.json.JSONObject cfg = arr.optJSONObject(i);
                    if (cfg == null) continue;
                    String name = cfg.optString("remarks", "Сервер " + (i + 1));
                    if (name.toLowerCase().contains("автоматическ")) continue;
                    org.json.JSONArray obs = cfg.optJSONArray("outbounds");
                    if (obs == null) continue;
                    for (int k = 0; k < obs.length(); k++) {
                        org.json.JSONObject ob = obs.optJSONObject(k);
                        String pr = ob == null ? "" : ob.optString("protocol");
                        if (!pr.matches("vless|vmess|trojan|shadowsocks|hysteria")) continue;
                        try {
                            XrayConfig.Link l = XrayConfig.Link.fromOutbound(ob, name);
                            if (seen.add(l.raw)) found.add(new Prefs.Server(name, l.raw));
                        } catch (Exception ignored) { }
                        break;
                    }
                }
            } else if (ClashParser.looksLikeClashYaml(text)) {
                for (XrayConfig.Link l : ClashParser.parse(text)) found.add(new Prefs.Server(Prefs.defaultName(l), l.raw));
            } else {
                if (!text.contains("://")) text = XrayConfig.Link.b64(text); // обычно весь список в base64
                if (ClashParser.looksLikeClashYaml(text)) {
                    for (XrayConfig.Link l : ClashParser.parse(text)) found.add(new Prefs.Server(Prefs.defaultName(l), l.raw));
                } else {
                    for (XrayConfig.Link l : XrayConfig.Link.parseAll(text)) found.add(new Prefs.Server(Prefs.defaultName(l), l.raw));
                }
            }
            if (found.isEmpty()) throw new IllegalStateException("в подписке нет понятных серверов");
            s.servers.clear();
            s.servers.addAll(found);
            s.updated = System.currentTimeMillis();
            if (meta[0] != null && !meta[0].isEmpty()) s.name = meta[0];
            s.info = meta[1] == null ? "" : meta[1];
            p.saveSubs(subs);
            return "Подписка «" + s.name + "»: серверов " + s.servers.size();
        } catch (Exception e) {
            Log.w(TAG, "подписка: " + e.getClass().getSimpleName());
            String reason = e.getMessage();
            if (e instanceof java.net.SocketTimeoutException) reason = "время ожидания истекло";
            else if (!"в подписке нет понятных серверов".equals(reason)
                    && !"слишком большой ответ".equals(reason)
                    && !"Недопустимое перенаправление".equals(reason)
                    && !"Нужен HTTPS-адрес".equals(reason)
                    && !"VPN подключается или удерживает Kill Switch".equals(reason)
                    && (reason == null || !reason.matches("сервер ответил [0-9]{3}")))
                reason = "проверьте соединение и формат данных";
            return "Ошибка подписки: " + reason;
        }
    }

    /** meta[0] — название из заголовка profile-title, meta[1] — «осталось / истекает» из subscription-userinfo. */
    private static String fetch(String url, String[] meta) throws Exception {
        if (DanyaVpnService.mustUseVpn()) {
            if (DanyaVpnService.state != DanyaVpnService.State.ON) {
                throw new IllegalStateException("VPN подключается или удерживает Kill Switch");
            }
            if (!url.toLowerCase(java.util.Locale.US).startsWith("https://")) {
                throw new IllegalStateException("Нужен HTTPS-адрес");
            }
            return fetchViaVpn(url, meta, 0);
        }
        return fetch(url, meta, Proxy.NO_PROXY);
    }

    private static String fetchViaVpn(String url, String[] meta, int redirects) throws Exception {
        URL endpoint = new URL(url);
        if (!"https".equals(endpoint.getProtocol())) throw new IllegalStateException("Нужен HTTPS-адрес");
        java.util.Map<String, String> h = new java.util.HashMap<>();
        h.put("User-Agent", UA);
        try (ViaVpn.Resp r = ViaVpn.request("GET", url, h, -1, null, 20000)) {
            if (r.code == 301 || r.code == 302 || r.code == 303 || r.code == 307 || r.code == 308) {
                String location = r.headers.get("location");
                if (redirects >= 5 || location == null)
                    throw new IllegalStateException("Недопустимое перенаправление");
                URL next = new URL(endpoint, location);
                if (!"https".equals(next.getProtocol())) throw new IllegalStateException("Нужен HTTPS-адрес");
                return fetchViaVpn(next.toExternalForm(), meta, redirects + 1);
            }
            if (r.code != 200) throw new IllegalStateException("сервер ответил " + r.code);
            String title = r.headers.get("profile-title");
            if (title != null) {
                title = title.trim();
                meta[0] = title.startsWith("base64:") ? XrayConfig.Link.b64(title.substring(7)) : title;
            }
            meta[1] = userInfo(r.headers.get("subscription-userinfo"));
            return ViaVpn.readAll(r.body, 4 << 20);
        }
    }

    private static final String UA = "v2rayNG/1.10.5";

    private static String fetch(String url, String[] meta, Proxy proxy) throws Exception {
        return fetch(url, meta, proxy, 0);
    }

    private static String fetch(String url, String[] meta, Proxy proxy, int redirects) throws Exception {
        URL endpoint = new URL(url);
        if (!permitted(url)) throw new IllegalStateException("Нужен HTTPS-адрес");
        HttpURLConnection h = (HttpURLConnection) endpoint.openConnection(proxy);
        h.setInstanceFollowRedirects(false);
        // Многие панели отдают список ссылок только «знакомым» клиентам
        h.setRequestProperty("User-Agent", UA);
        h.setConnectTimeout(12000);
        h.setReadTimeout(20000);
        try {
            int code = h.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String location = h.getHeaderField("Location");
                if (redirects >= 5 || location == null || !"https".equals(endpoint.getProtocol()))
                    throw new IllegalStateException("Недопустимое перенаправление");
                URL next = new URL(endpoint, location);
                if (!"https".equals(next.getProtocol())) throw new IllegalStateException("Нужен HTTPS-адрес");
                h.disconnect();
                return fetch(next.toExternalForm(), meta, proxy, redirects + 1);
            }
            if (code != 200) throw new IllegalStateException("сервер ответил " + code);
            String title = h.getHeaderField("profile-title");
            if (title != null) {
                title = title.trim();
                if (title.startsWith("base64:")) title = XrayConfig.Link.b64(title.substring(7));
                meta[0] = title;
            }
            meta[1] = userInfo(h.getHeaderField("subscription-userinfo"));
            try (InputStream in = h.getInputStream()) {
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                byte[] buf = new byte[1 << 14];
                int n, total = 0;
                while ((n = in.read(buf)) > 0) {
                    total += n;
                    if (total > 4 << 20) throw new IllegalStateException("слишком большой ответ");
                    out.write(buf, 0, n);
                }
                return out.toString("UTF-8");
            }
        } finally {
            h.disconnect();
        }
    }

    /** «upload=..; download=..; total=..; expire=..» → «осталось 120 ГБ · до 22.02.2027». */
    private static String userInfo(String v) {
        if (v == null) return "";
        long up = 0, down = 0, total = 0, expire = 0;
        for (String part : v.split(";")) {
            String[] kv = part.trim().split("=", 2);
            if (kv.length < 2) continue;
            long n;
            try { n = Long.parseLong(kv[1].trim()); } catch (Exception e) { continue; }
            switch (kv[0].trim()) {
                case "upload": up = n; break;
                case "download": down = n; break;
                case "total": total = n; break;
                case "expire": expire = n; break;
            }
        }
        // Коротко, чтобы влезло в одну строку: «до 22.02.2027 · 2.9 ТБ»
        StringBuilder s = new StringBuilder();
        if (expire > 0) s.append("до ").append(new java.text.SimpleDateFormat("dd.MM.yyyy", java.util.Locale.US).format(new java.util.Date(expire * 1000)));
        if (total > 0) {
            if (s.length() > 0) s.append(" · ");
            s.append(MainActivity.size(Math.max(0, total - up - down)));
        }
        return s.toString();
    }
}
