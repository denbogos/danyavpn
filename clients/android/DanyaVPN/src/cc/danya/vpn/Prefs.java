package cc.danya.vpn;

import android.content.Context;
import android.content.SharedPreferences;

import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;
import java.util.Collections;
import java.util.HashSet;
import java.util.Set;

/** Настройки и учёт трафика. Ссылка сервера хранится только в памяти приложения на телефоне. */
final class Prefs {
    static final String[][] MODES = {
            {"ai", "Только ИИ", "happ-mode-B-ai"},
            {"noru", "Всё кроме РФ", "happ-mode-C-noru"},
            {"full", "Всё через VPN", "happ-mode-A-full"},
    };

    private final SharedPreferences sp;

    Prefs(Context c) { sp = c.getSharedPreferences("danyavpn", Context.MODE_PRIVATE); }

    Set<String> excludedApps() {
        return new HashSet<>(sp.getStringSet("excludedApps", Collections.emptySet()));
    }

    void excludedApps(Set<String> packages) {
        sp.edit().putStringSet("excludedApps", new HashSet<>(packages)).apply();
    }

    // ---- Серверы: список {name, link} + выбранный. Подключение всегда к одному выбранному. ----

    static final class Server {
        String name, link;
        Server(String name, String link) { this.name = name; this.link = link; }
    }

    /** Список серверов. При первом запуске новой версии переносит старые link / link2. */
    java.util.List<Server> servers() {
        java.util.List<Server> r = new java.util.ArrayList<>();
        String js = sp.getString("servers", null);
        if (js == null) {
            for (String s : new String[]{sp.getString("link", ""), sp.getString("link2", "")}) {
                if (s.isEmpty()) continue;
                try { r.add(new Server(defaultName(XrayConfig.Link.parse(s)), s)); } catch (Exception ignored) { }
            }
            saveServers(r);
            sp.edit().remove("link").remove("link2").apply();
            return r;
        }
        try {
            org.json.JSONArray a = new org.json.JSONArray(js);
            for (int i = 0; i < a.length(); i++) {
                org.json.JSONObject o = a.getJSONObject(i);
                r.add(new Server(o.optString("name"), o.optString("link")));
            }
        } catch (Exception ignored) { }
        return r;
    }

    void saveServers(java.util.List<Server> list) {
        org.json.JSONArray a = new org.json.JSONArray();
        try {
            for (Server s : list) a.put(new org.json.JSONObject().put("name", s.name).put("link", s.link));
        } catch (Exception ignored) { }
        int sel = Math.max(0, Math.min(selected(), list.size() - 1));
        sp.edit().putString("servers", a.toString()).putInt("sel", sel).commit();
    }

    int selected() { return sp.getInt("sel", 0); }
    void selected(int i) { sp.edit().putInt("sel", i).remove("selLink").commit(); }

    // ---- Подписки: [{id, name, url, updated, info, servers:[{name, link}]}] ----

    static final class Sub {
        String id, name, url, info = "";
        long updated;
        java.util.List<Server> servers = new java.util.ArrayList<>();
    }

    java.util.List<Sub> subs() {
        java.util.List<Sub> r = new java.util.ArrayList<>();
        try {
            org.json.JSONArray a = new org.json.JSONArray(sp.getString("subs", "[]"));
            for (int i = 0; i < a.length(); i++) {
                org.json.JSONObject o = a.getJSONObject(i);
                Sub s = new Sub();
                s.id = o.optString("id"); s.name = o.optString("name"); s.url = o.optString("url");
                s.updated = o.optLong("updated"); s.info = o.optString("info");
                org.json.JSONArray l = o.optJSONArray("servers");
                if (l != null) for (int k = 0; k < l.length(); k++)
                    s.servers.add(new Server(l.getJSONObject(k).optString("name"), l.getJSONObject(k).optString("link")));
                r.add(s);
            }
        } catch (Exception ignored) { }
        return r;
    }

    void saveSubs(java.util.List<Sub> list) {
        org.json.JSONArray a = new org.json.JSONArray();
        try {
            for (Sub s : list) {
                org.json.JSONArray l = new org.json.JSONArray();
                for (Server v : s.servers) l.put(new org.json.JSONObject().put("name", v.name).put("link", v.link));
                a.put(new org.json.JSONObject().put("id", s.id).put("name", s.name).put("url", s.url)
                        .put("updated", s.updated).put("info", s.info).put("servers", l));
            }
        } catch (Exception ignored) { }
        sp.edit().putString("subs", a.toString()).commit();
    }

    // ---- Выбранный сервер: свой (по номеру), из подписки (по ссылке) или автовыбор Топ-3 ----
    static final String AUTO_LINK = "auto";

    java.util.List<Server> allServers() {
        java.util.List<Server> r = new java.util.ArrayList<>(servers());
        for (Sub s : subs()) r.addAll(s.servers);
        return r;
    }

    boolean isAuto() {
        return AUTO_LINK.equals(sp.getString("selLink", "")) && !allServers().isEmpty();
    }

    void selectAuto() { sp.edit().putString("selLink", AUTO_LINK).commit(); }

    /** Топ-N уникальных валидных серверов: с положительным пингом по возрастанию → без замера → с ошибкой. */
    java.util.List<Server> autoTopCandidates(int max) {
        java.util.List<Server> out = new java.util.ArrayList<>();
        if (max <= 0) return out;
        java.util.Map<String, Long> pings = pings();
        java.util.Set<String> seen = new java.util.HashSet<>();
        class Cand {
            final Server srv;
            final int order;
            final int tier;
            final long ms;
            Cand(Server srv, int order, int tier, long ms) {
                this.srv = srv; this.order = order; this.tier = tier; this.ms = ms;
            }
        }
        java.util.List<Cand> cands = new java.util.ArrayList<>();
        int idx = 0;
        for (Server s : allServers()) {
            XrayConfig.Link parsed;
            try { parsed = XrayConfig.Link.parse(s.link); }
            catch (Exception ignored) { continue; }
            if (!seen.add(key(parsed).toLowerCase(Locale.ROOT))) continue;
            int tier = 1;
            long ms = Long.MAX_VALUE;
            Long p = pings.get(s.link);
            if (p != null) {
                if (p > 0) { tier = 0; ms = p; }
                else { tier = 2; ms = Long.MAX_VALUE; }
            }
            cands.add(new Cand(s, idx++, tier, ms));
        }
        Collections.sort(cands, (a, b) -> {
            if (a.tier != b.tier) return Integer.compare(a.tier, b.tier);
            if (a.ms != b.ms) return Long.compare(a.ms, b.ms);
            return Integer.compare(a.order, b.order);
        });
        for (int i = 0; i < cands.size() && i < max; i++) out.add(cands.get(i).srv);
        return out;
    }

    /** Выбрать сервер из подписки. */
    void selectLink(String link) { sp.edit().putString("selLink", link).commit(); }

    private Server current() {
        String sl = sp.getString("selLink", "");
        if (AUTO_LINK.equals(sl)) {
            java.util.List<Server> top = autoTopCandidates(1);
            if (!top.isEmpty()) return top.get(0);
        } else if (!sl.isEmpty()) {
            for (Sub s : subs()) for (Server v : s.servers) if (v.link.equals(sl)) return v;
        }
        java.util.List<Server> l = servers();
        if (!l.isEmpty()) return l.get(Math.max(0, Math.min(selected(), l.size() - 1)));
        for (Sub s : subs()) if (!s.servers.isEmpty()) return s.servers.get(0);
        return null;
    }

    /** Выбран ли сервер из подписки (а не свой). */
    boolean subSelected() {
        if (isAuto()) return false;
        String sl = sp.getString("selLink", "");
        Server c = current();
        return c != null && !sl.isEmpty() && c.link.equals(sl);
    }

    /** Ссылка выбранного сервера ("" — серверов нет). */
    String link() { Server c = current(); return c == null ? "" : c.link; }

    String selectedName() {
        if (isAuto()) {
            java.util.List<Server> top = autoTopCandidates(1);
            return top.isEmpty() ? "Авто (быстрейший)" : "Авто · " + top.get(0).name;
        }
        Server c = current();
        return c == null ? "" : c.name;
    }

    // ---- Последние замеры задержки (ссылка → мс; -1 — нет связи) ----
    java.util.Map<String, Long> pings() {
        java.util.Map<String, Long> m = new java.util.HashMap<>();
        try {
            org.json.JSONObject o = new org.json.JSONObject(sp.getString("pings", "{}"));
            for (java.util.Iterator<String> it = o.keys(); it.hasNext(); ) { String k = it.next(); m.put(k, o.getLong(k)); }
        } catch (Exception ignored) { }
        return m;
    }

    void pings(java.util.Map<String, Long> m) {
        sp.edit().putString("pings", new org.json.JSONObject(m).toString()).apply();
    }

    /** Когда последний раз проверяли задержку группы (id → unix мс). */
    long pingedAt(String group) { return sp.getLong("pingAt_" + group, 0); }
    void pingedAt(String group, long t) { sp.edit().putLong("pingAt_" + group, t).apply(); }

    // ---- Избранное и сортировка ----
    java.util.Set<String> favorites() { return new java.util.HashSet<>(sp.getStringSet("favs", java.util.Collections.<String>emptySet())); }
    boolean favorite(String link) { return favorites().contains(link); }
    void favorite(String link, boolean v) {
        java.util.Set<String> s = favorites();
        if (v) s.add(link); else s.remove(link);
        sp.edit().putStringSet("favs", s).apply();
    }
    /** Сортировать строки по задержке (явно, по выбору пользователя). */
    boolean sortByPing() { return sp.getBoolean("sortPing", false); }
    void sortByPing(boolean v) { sp.edit().putBoolean("sortPing", v).apply(); }

    /**
     * Свёрнута ли группа серверов: "own" — наши (по умолчанию открыта), иначе id подписки (по умолчанию свёрнута).
     */
    boolean collapsed(String group) {
        if (group.equals("own")) return sp.getBoolean("ownCollapsed", false);
        return !sp.getStringSet("expanded", java.util.Collections.<String>emptySet()).contains(group);
    }

    void collapsed(String group, boolean v) {
        if (group.equals("own")) { sp.edit().putBoolean("ownCollapsed", v).apply(); return; }
        java.util.Set<String> s = new java.util.HashSet<>(sp.getStringSet("expanded", java.util.Collections.<String>emptySet()));
        if (v) s.remove(group); else s.add(group);
        sp.edit().putStringSet("expanded", s).apply();
    }

    /** Порядок групп на экране: "own" (наши серверы) и id подписок. Новые подписки — в конец. */
    java.util.List<String> groupOrder() {
        java.util.List<String> all = new java.util.ArrayList<>();
        if (!servers().isEmpty()) all.add("own");
        for (Sub s : subs()) all.add(s.id);
        java.util.List<String> r = new java.util.ArrayList<>();
        for (String g : sp.getString("groupOrder", "").split(",")) if (all.contains(g) && !r.contains(g)) r.add(g);
        for (String g : all) if (!r.contains(g)) r.add(g);
        return r;
    }

    /** Сдвинуть группу на одну позицию (-1 — выше, +1 — ниже). */
    void moveGroup(String g, int dir) {
        java.util.List<String> o = groupOrder();
        int i = o.indexOf(g), j = i + dir;
        if (i < 0 || j < 0 || j >= o.size()) return;
        o.set(i, o.get(j));
        o.set(j, g);
        sp.edit().putString("groupOrder", android.text.TextUtils.join(",", o)).apply();
    }

    /** Тема: auto / dark / light. */
    String theme() { return sp.getString("theme", "auto"); }
    void theme(String v) { sp.edit().putString("theme", v).apply(); }

    java.util.List<XrayConfig.Link> links() {
        java.util.List<XrayConfig.Link> r = new java.util.ArrayList<>();
        if (isAuto()) {
            for (Server srv : autoTopCandidates(3)) {
                try { r.add(XrayConfig.Link.parse(srv.link)); } catch (Exception ignored) { }
            }
            return r;
        }
        String s = link();
        if (!s.isEmpty()) try { r.add(XrayConfig.Link.parse(s)); } catch (Exception ignored) { }
        return r;
    }

    /**
     * Добавить сервер (тот же ключ на том же адресе — обновить, а не дублировать).
     * Возвращает его номер в списке.
     */
    int addServer(XrayConfig.Link l, String name) {
        java.util.List<Server> list = servers();
        for (int i = 0; i < list.size(); i++) {
            try {
                XrayConfig.Link existing = XrayConfig.Link.parse(list.get(i).link);
                if (sameEndpoint(existing, l)) {
                    String oldLink = list.get(i).link;
                    list.get(i).link = l.raw;
                    if (name != null && !name.isEmpty()) list.get(i).name = name;
                    migrateLinkMeta(oldLink, l.raw);
                    saveServers(list);
                    return i;
                }
            } catch (Exception ignored) { }
        }
        list.add(new Server(name != null && !name.isEmpty() ? name : defaultName(l), l.raw));
        saveServers(list);
        return list.size() - 1;
    }

    private void migrateLinkMeta(String oldLink, String newLink) {
        if (oldLink == null || oldLink.equals(newLink)) return;
        if (favorite(oldLink)) {
            java.util.Set<String> favs = favorites();
            favs.remove(oldLink);
            favs.add(newLink);
            sp.edit().putStringSet("favs", favs).apply();
        }
        java.util.Map<String, Long> p = pings();
        if (p.remove(oldLink) != null) pings(p);
    }

    private static boolean sameEndpoint(XrayConfig.Link a, XrayConfig.Link b) {
        if (key(a).equals(key(b))) return true;
        return Updater.isTrustedHostkey(a) && Updater.isTrustedHostkey(b)
                && a.uuid != null && a.uuid.equals(b.uuid)
                && a.port == b.port
                && a.q("type", "").equals(b.q("type", ""));
    }

    private static String key(XrayConfig.Link l) { return l.uuid + "@" + l.host + ":" + l.port; }

    /** Название из ссылки (#…), иначе адрес сервера. */
    static String defaultName(XrayConfig.Link l) {
        String n = l.name == null ? "" : l.name.trim();
        return n.isEmpty() ? l.host : n;
    }

    /** Пользователь оставил VPN включённым (для автозапуска после перезагрузки/обновления). */
    boolean wasOn() { return sp.getBoolean("wasOn", false); }
    void wasOn(boolean v) { sp.edit().putBoolean("wasOn", v).apply(); }

    long lastUpdateCheck() { return sp.getLong("updCheck", 0); }
    void lastUpdateCheck(long v) { sp.edit().putLong("updCheck", v).apply(); }
    long lastSuccessfulGeoCheck() { return sp.getLong("geoCheckOk", 0); }
    void lastSuccessfulGeoCheck(long v) { sp.edit().putLong("geoCheckOk", v).apply(); }
    String geoVersion() { return sp.getString("geoVer", ""); }
    void geoVersion(String v) { sp.edit().putString("geoVer", v).apply(); }
    /** Записать сразу на диск (сразу после записи может последовать перезапуск). */
    void geoVersionNow(String v) { sp.edit().putString("geoVer", v).commit(); }
    /** Имя скачанной, но ещё не установленной версии ("" — нет). */
    String pendingUpdate() { return sp.getString("pendingUpd", ""); }
    void pendingUpdate(String v) { sp.edit().putString("pendingUpd", v).apply(); }

    /** Необязательный HTTPS URL и ключ ECDSA P-256 для подписанного endpoint.json. */
    private static final String DEFAULT_ENDPOINT_URL = BuildConfig.ENDPOINT_MANIFEST_URL;
    private static final String DEFAULT_ENDPOINT_PUBKEY = BuildConfig.ENDPOINT_PUBLIC_KEY;
    String endpointUrl() { return sp.getString("endpointUrl", DEFAULT_ENDPOINT_URL); }
    void endpointUrl(String v) { sp.edit().putString("endpointUrl", v).apply(); }
    String endpointPubKey() { return sp.getString("endpointPubKey", DEFAULT_ENDPOINT_PUBKEY); }
    void endpointPubKey(String v) { sp.edit().putString("endpointPubKey", v).apply(); }
    long endpointSeq() { return sp.getLong("endpointSeq", 0L); }
    void endpointSeq(long v) { sp.edit().putLong("endpointSeq", v).apply(); }

    /** Последний вышедший Xray (по данным сервера): версия, дата, версия ядра для Android. */
    void xrayLatest(String v, String date, String lib) {
        sp.edit().putString("xrayLatest", v).putString("xrayDate", date).putString("xrayLib", lib).apply();
    }
    String xrayLatest() { return sp.getString("xrayLatest", ""); }
    String xrayDate() { return sp.getString("xrayDate", ""); }
    String xrayLib() { return sp.getString("xrayLib", ""); }
    String xrayNotified() { return sp.getString("xrayNotified", ""); }
    void xrayNotified(String v) { sp.edit().putString("xrayNotified", v).apply(); }

    String mode() { return sp.getString("mode", "noru"); }
    void mode(String v) { sp.edit().putString("mode", v).apply(); }

    /** Kill Switch: удерживать TUN при сбое ядра, чтобы трафик не ушёл напрямую (по умолчанию включён). */
    String backupKey() { return sp.getString("backupKey", ""); }
    static String profileKey(String link) {
        try {
            byte[] digest = java.security.MessageDigest.getInstance("SHA-256").digest(link.getBytes(java.nio.charset.StandardCharsets.UTF_8));
            return android.util.Base64.encodeToString(digest,android.util.Base64.NO_WRAP);
        } catch (java.security.NoSuchAlgorithmException e) { throw new IllegalStateException(e); }
    }
    void backupKey(String key) { sp.edit().putString("backupKey",key).commit(); }
    Server backupProfile() {
        String key=backupKey();
        if (key.isEmpty() || isAuto() || subSelected()) return null;
        String primary=link();
        Server candidate=null;
        boolean personal=false;
        for (Server s:servers()) {
            if(s.link.equals(primary)) personal=true;
            else if(key.equals(profileKey(s.link))) candidate=s;
        }
        return personal ? candidate : null;
    }

    boolean killSwitch() { return sp.getBoolean("killSwitch", true); }
    void killSwitch(boolean v) { sp.edit().putBoolean("killSwitch", v).apply(); }

    String profileAsset() {
        String file = MODES[1][2];
        for (String[] m : MODES) if (m[0].equals(mode())) file = m[2];
        // Профили лежат в корне assets: aapt2 на Windows пишет подпапки с «\», и Android их не находит
        return file + ".json";
    }

    static String modeTitle(String key) {
        for (String[] m : MODES) if (m[0].equals(key)) return m[1];
        return key;
    }

    /** Трафик за месяц: сохранённое + текущий сеанс. */
    private String monthKey() { return new SimpleDateFormat("yyyy-MM", Locale.US).format(new Date()); }

    long monthBytes() {
        return monthKey().equals(sp.getString("month", "")) ? sp.getLong("monthBytes", 0) : 0;
    }

    void addMonthBytes(long b) {
        if (b <= 0) return;
        sp.edit().putString("month", monthKey()).putLong("monthBytes", monthBytes() + b).apply();
    }
}
