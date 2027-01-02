package cc.danya.vpn;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.util.Base64;
import android.util.Log;

import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.Proxy;
import java.net.URL;
import java.security.MessageDigest;

/**
 * Обновления с нашего сервера (раздаются только локально на loopback сервера, снаружи их не видно).
 * Сюда запрос идёт через локальный вход ядра (XrayConfig.UPD_PORT) → туннель → сервер.
 * Подлинность APK проверяет Android (подпись тем же ключом), плюс сверяем SHA-256 из version.json.
 */
final class Updater {
    private static final String TAG = "DanyaVPN";
    private static final String BASE = BuildConfig.ANDROID_OTA_BASE;
    private static final String MANAGER_BASE = BuildConfig.MANAGER_OTA_BASE;
    private static final String ADMIN_BASE = BuildConfig.MANAGER_ADMIN_BASE;
    static final String ACTION_INSTALL_STATUS = "cc.danya.vpn.INSTALL_STATUS";
    private static final UpdateCheckState CHECK = new UpdateCheckState();
    private static final String HOSTKEY_REALITY_SHA256 = BuildConfig.HOSTKEY_REALITY_SHA256;

    static boolean isTrustedUpdateChannel(XrayConfig.Link link) {
        return BuildConfig.IS_PERSONAL && isTrustedHostkey(link);
    }

    static boolean matchesTrustedPin(String candidate) {
        if (HOSTKEY_REALITY_SHA256.isEmpty() || candidate == null || candidate.isEmpty()) return false;
        for (String part : HOSTKEY_REALITY_SHA256.split(",")) {
            if (part.trim().equalsIgnoreCase(candidate)) return true;
        }
        return false;
    }

    static boolean isTrustedHostkey(XrayConfig.Link link) {
        if (HOSTKEY_REALITY_SHA256.isEmpty()) return false;
        if (link == null || link.host == null || link.host.isEmpty() || !"vless".equals(link.proto)
                || !"reality".equals(link.q("security", ""))) return false;
        try {
            return matchesTrustedPin(
                    sha256(link.q("pbk", "").getBytes(java.nio.charset.StandardCharsets.UTF_8)));
        } catch (java.security.NoSuchAlgorithmException e) {
            return false;
        }
    }

    private static void requireActive(CoreClient session) {
        if (!DanyaVpnService.isActiveCore(session)) {
            throw new IllegalStateException("Сеанс HOSTKEY сменился");
        }
    }

    static String takeResult() { return CHECK.takeResult(); }

    private static final class CheckResult {
        final String message;
        final boolean announceAutomatically;

        CheckResult(String message, boolean announceAutomatically) {
            this.message = message;
            this.announceAutomatically = announceAutomatically;
        }
    }

    static void checkAsync(Context ctx, boolean manual) {
        final Context c = ctx.getApplicationContext();
        if (!CHECK.begin(manual)) return;
        new Thread(() -> {
            CheckResult result = new CheckResult("Не удалось проверить обновления", false);
            try {
                result = check(c);
            } catch (Exception e) {
                Log.w(TAG, "обновление: " + e.getClass().getSimpleName());
                String detail = e instanceof GeoUpdater.Failure ? e.getMessage() : GeoUpdater.reason(e);
                result = new CheckResult("Не удалось проверить обновления. " + detail, false);
            } finally {
                CHECK.finish(result.message, result.announceAutomatically);
                for (Runnable r : DanyaVpnService.listeners) new android.os.Handler(android.os.Looper.getMainLooper()).post(r);
            }
        }, "danya-update").start();
    }

    private static CheckResult check(Context c) throws Exception {
        if (!BuildConfig.IS_PERSONAL) return checkPublic(c);
        boolean endpointChanged = false;
        try {
            endpointChanged = EndpointManifest.fetchAndApply(c);
        } catch (Exception e) {
            Log.w(TAG, "endpoint: " + e);
        }
        if (endpointChanged) {
            if (DanyaVpnService.state == DanyaVpnService.State.ON) {
                DanyaVpnService.restartIfRunning(c);
                return new CheckResult("Адрес сервера DanyaVPN обновлён — переподключаю VPN", true);
            }
            return new CheckResult("Адрес сервера DanyaVPN обновлён — можно подключаться", true);
        }
        if (DanyaVpnService.state != DanyaVpnService.State.ON) {
            return new CheckResult("Обновления проверяются через VPN — включите его", false);
        }
        CoreClient session = DanyaVpnService.activeUpdateCore();
        if (session == null) {
            return new CheckResult("Обновления доступны через активное подключение к серверу DanyaVPN", false);
        }
        Prefs p = new Prefs(c);
        JSONObject v = new JSONObject(new String(get(session, "version.json", 64 * 1024), "UTF-8"));
        requireActive(session);
        p.lastUpdateCheck(System.currentTimeMillis());

        // Базы сайтов (geoip/geosite) — централизованно с сервера DanyaVPN
        JSONObject geoSet = v.has("geoSet") ? v.getJSONObject("geoSet") : null;
        String geo = geoSet == null ? v.optString("geo", "") : validateGeoSet(geoSet);
        File geoRoot = new File(c.getFilesDir(), "xray");
        if (geoSet == null && !geo.isEmpty() && !geo.matches("[0-9]{12}")) {
            throw new SecurityException("неверная версия баз");
        }
        boolean geoChanged = !geo.isEmpty() && !GeoStore.hasServerPair(geoRoot, geo);
        if (geoChanged) {
            File pair = GeoStore.stage(geoRoot);
            boolean committed = false;
            try {
                for (String f : GeoStore.FILES) {
                    String kind = f.substring(0, f.length() - 4);
                    JSONObject asset = geoSet == null ? null : geoSet.getJSONObject(kind);
                    String path = asset == null ? f : asset.getString("file");
                    String want = asset == null ? v.optString(kind + "_sha256", "") : asset.getString("sha256");
                    if (!want.matches("[0-9a-fA-F]{64}")) throw new SecurityException("нет SHA-256 " + f);
                    String got;
                    try { got = download(session, path, new File(pair, f), GeoUpdater.limit(f)); }
                    catch (Exception e) { throw new GeoUpdater.Failure("Загрузка " + f, e); }
                    if (!want.equalsIgnoreCase(got)) throw new GeoUpdater.Failure("Проверка SHA-256 " + f, new SecurityException());
                }
                requireActive(session);
                GeoStore.activate(geoRoot, pair, "server-" + geo);
                committed = true;
                Log.i(TAG, "базы сайтов обновлены: " + geo);
            } finally {
                if (!committed) GeoStore.discard(pair);
            }
        }
        try {
            if (!geo.isEmpty()) {
                requireActive(session);
                p.lastSuccessfulGeoCheck(System.currentTimeMillis());
            }
            checkXray(c, p, session);
            return checkApk(c, p, session, v);
        } finally {
            if (geoChanged && DanyaVpnService.isActiveCore(session)) {
                DanyaVpnService.restartIfRunning(c);
            }
        }
    }

    private static String validateGeoSet(JSONObject manifest) throws Exception {
        StringBuilder digests = new StringBuilder();
        for (String file : GeoStore.FILES) {
            String kind = file.substring(0, file.length() - 4);
            JSONObject asset = manifest.getJSONObject(kind);
            String hash = asset.getString("sha256");
            if (!hash.matches("[0-9a-f]{64}") ||
                    !asset.getString("file").equals(kind + "-" + hash + ".dat")) {
                throw new SecurityException("неверное имя или SHA-256 " + file);
            }
            digests.append(hash);
        }
        String identity = sha256(digests.toString().getBytes(java.nio.charset.StandardCharsets.US_ASCII));
        if (!identity.equals(manifest.getString("id"))) {
            throw new SecurityException("неверный идентификатор комплекта баз");
        }
        return identity;
    }

    private static CheckResult checkApk(Context c, Prefs p, CoreClient session, JSONObject v) throws Exception {
        requireActive(session);
        int code = v.getInt("versionCode");
        int mine = c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionCode;
        if (code <= mine) {
            p.pendingUpdate("");
            String installed = c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionName;
            return new CheckResult("У вас последняя версия (" + installed + ")", false);
        }
        String name = v.optString("versionName", String.valueOf(code));
        File apk = new File(c.getCacheDir(), "update.apk");
        if (!(name.equals(p.pendingUpdate()) && apk.exists())) { // уже скачано — второй раз не качаем
            File tmp = new File(c.getCacheDir(), "update.apk.tmp");
            try {
                String got = download(session, v.getString("apk"), tmp, 200L * 1024 * 1024);
                if (!v.getString("sha256").equalsIgnoreCase(got)) {
                    throw new SecurityException("контрольная сумма APK");
                }
                requireActive(session);
                if (!tmp.renameTo(apk)) throw new IllegalStateException("не записать APK");
            } finally {
                tmp.delete();
            }
        }
        requireActive(session);
        p.pendingUpdate(name);
        String notes = v.optString("notes");
        String message = "Есть обновление " + name + (notes.isEmpty() ? "" : ": " + notes);
        notifyUpdate(c, name);
        return new CheckResult(message, true);
    }

    /** Версия Xray внутри приложения, например «26.10.31». */
    static String myXray() {
        try {
            java.util.regex.Matcher m = java.util.regex.Pattern.compile("(\\d+\\.\\d+\\.\\d+)").matcher(
                    libv2ray.Libv2ray.checkVersionX().replaceAll("(?i).*xray[^0-9]*", ""));
            return m.find() ? m.group(1) : "";
        } catch (Throwable e) { return ""; }
    }

    /** -1, 0, 1 для версий вида 26.10.31 */
    static int cmp(String a, String b) {
        String[] x = a.split("\\."), y = b.split("\\.");
        for (int i = 0; i < Math.max(x.length, y.length); i++) {
            int u = i < x.length ? Integer.parseInt(x[i]) : 0, v = i < y.length ? Integer.parseInt(y[i]) : 0;
            if (u != v) return u < v ? -1 : 1;
        }
        return 0;
    }

    /** Сервер раз в день пишет xray.json: вышел ли новый Xray. Только сообщаем — ничего не обновляем. */
    private static void checkXray(Context c, Prefs p, CoreClient session) {
        try {
            JSONObject x = new JSONObject(new String(get(session, "xray.json", 16 * 1024), "UTF-8"));
            requireActive(session);
            String latest = x.optString("xray", "");
            p.xrayLatest(latest, x.optString("xray_date", ""), x.optString("lib", ""));
            String mine = myXray();
            if (!latest.isEmpty() && !mine.isEmpty() && cmp(latest, mine) > 0 && !latest.equals(p.xrayNotified())) {
                p.xrayNotified(latest);
                NotificationManager nm = c.getSystemService(NotificationManager.class);
                if (nm.getNotificationChannel("update") == null)
                    nm.createNotificationChannel(new NotificationChannel("update", "Обновления", NotificationManager.IMPORTANCE_DEFAULT));
                Intent open = new Intent(c, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                nm.notify(3, new Notification.Builder(c, "update")
                        .setSmallIcon(R.drawable.ic_shield)
                        .setContentTitle("Вышел новый Xray " + latest)
                        .setContentText("У вас " + mine + ". Обновите через DanyaVPN Manager на ПК.")
                        .setContentIntent(PendingIntent.getActivity(c, 7, open, PendingIntent.FLAG_IMMUTABLE))
                        .setAutoCancel(true)
                        .build());
            }
        } catch (Exception e) {
            Log.w(TAG, "xray.json: " + e);
        }
    }

    /** Скачать в файл потоком (без загрузки всего файла в память); вернуть SHA-256. */
    private static String download(CoreClient session, String path, File out, long max) throws Exception {
        HttpURLConnection h = open(session, path);
        try {
            if (h.getResponseCode() != 200) throw new IllegalStateException("ответ сервера " + h.getResponseCode());
            if (h.getContentLengthLong() > max) throw new IllegalStateException("слишком большой файл");
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            try (InputStream in = h.getInputStream(); FileOutputStream o = new FileOutputStream(out)) {
                byte[] buf = new byte[1 << 16];
                int n;
                long total = 0;
                while ((n = in.read(buf)) > 0) {
                    total += n;
                    if (total > max) throw new IllegalStateException("слишком большой файл");
                    md.update(buf, 0, n);
                    o.write(buf, 0, n);
                }
                o.getFD().sync();
            }
            requireActive(session);
            StringBuilder s = new StringBuilder();
            for (byte x : md.digest()) s.append(String.format("%02x", x));
            return s.toString();
        } finally {
            h.disconnect();
        }
    }

    private static HttpURLConnection open(CoreClient session, String path) throws Exception {
        return open(session, BASE, path);
    }

    private static HttpURLConnection open(CoreClient session, String base, String path) throws Exception {
        requireActive(session);
        if (!path.matches("[A-Za-z0-9][A-Za-z0-9._-]*")) {
            throw new IllegalArgumentException("Недопустимое имя файла обновления");
        }
        Proxy proxy = new Proxy(Proxy.Type.HTTP, new InetSocketAddress("127.0.0.1", XrayConfig.UPD_PORT));
        HttpURLConnection h = (HttpURLConnection) new URL(base + path).openConnection(proxy);
        String auth = XrayConfig.UPD_USER + ":" + XrayConfig.UPD_PASS;
        h.setRequestProperty("Proxy-Authorization", "Basic " + Base64.encodeToString(auth.getBytes("UTF-8"), Base64.NO_WRAP));
        h.setConnectTimeout(15000);
        h.setReadTimeout(60000);
        h.setInstanceFollowRedirects(false);
        return h;
    }

    private static byte[] get(CoreClient session, String path, long max) throws Exception {
        return get(session, BASE, path, max);
    }

    private static CheckResult checkPublic(Context c) throws Exception {
        Prefs p = new Prefs(c);
        boolean geoChanged = false;
        String geoIssue = null;
        try {
            geoChanged = GeoUpdater.update(c);
        } catch (Exception e) {
            geoIssue = e instanceof GeoUpdater.Failure ? e.getMessage() : "Проверка баз уже идёт";
        }
        try {
            CheckResult app = checkPublicApk(c, p, geoChanged);
            return geoIssue == null ? app : new CheckResult("Не удалось обновить базы. " + geoIssue + " " + app.message, app.announceAutomatically);
        } catch (Exception e) {
            if (geoIssue == null) throw e;
            return new CheckResult("Не удалось обновить базы. " + geoIssue + " Версия приложения не проверена.", false);
        } finally {
            if (geoChanged) DanyaVpnService.restartIfRunning(c);
        }
    }

    private static CheckResult checkPublicApk(Context c, Prefs p, boolean geoChanged) throws Exception {
            if (BuildConfig.GITHUB_REPO.isEmpty()) {
                return new CheckResult(geoChanged ? "Базы маршрутизации обновлены" : "Канал обновлений не настроен", geoChanged);
            }
        String installed = c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionName;
        String apiUrl = "https://api.github.com/repos/" + BuildConfig.GITHUB_REPO + "/releases/latest";
        String body = fetchPublicText(apiUrl, 10000, 15000, "application/vnd.github+json", 2 * 1024 * 1024, true);
        if (body == null) return new CheckResult("Обновлений пока нет", false);
        p.lastUpdateCheck(System.currentTimeMillis());

        JSONObject rel = new JSONObject(body);
        org.json.JSONArray assets = rel.optJSONArray("assets");
        String apkName = null, apkUrl = null, sumsUrl = null;
        if (assets != null) {
            String fallbackName = null, fallbackUrl = null;
            for (int i = 0; i < assets.length(); i++) {
                JSONObject a = assets.getJSONObject(i);
                String name = a.optString("name", "");
                String url = a.optString("browser_download_url", "");
                if (!url.startsWith("https://")) continue;
                if ("SHA256SUMS.txt".equalsIgnoreCase(name)) {
                    sumsUrl = url;
                } else if (name.matches("(?i)^DanyaVPN-.*public.*\\.apk$")) {
                    apkName = name;
                    apkUrl = url;
                } else if (fallbackName == null && name.matches("(?i)^DanyaVPN-.*\\.apk$")) {
                    fallbackName = name;
                    fallbackUrl = url;
                }
            }
            if (apkName == null) {
                apkName = fallbackName;
                apkUrl = fallbackUrl;
            }
        }
        String verSource = apkName != null ? apkName : rel.optString("tag_name", "");
        java.util.regex.Matcher vm = java.util.regex.Pattern.compile("(\\d+(?:\\.\\d+)+)").matcher(verSource);
        if (!vm.find()) {
            vm = java.util.regex.Pattern.compile("(\\d+(?:\\.\\d+)+)").matcher(rel.optString("tag_name", ""));
            if (!vm.find()) return new CheckResult("Не удалось определить версию релиза", false);
        }
        String latest = vm.group(1);
        if (cmp(latest, installed) <= 0) {
            p.pendingUpdate("");
            return new CheckResult("У вас последняя версия (" + installed + ")", false);
        }
        if (apkName == null || apkUrl == null || sumsUrl == null) {
            return new CheckResult("Доступна версия " + latest + " на GitHub (без APK/SHA256SUMS.txt)", true);
        }

        String sumsText = fetchPublicText(sumsUrl, 10000, 15000, null, 64 * 1024, false);
        if (sumsText == null) throw new IllegalStateException("SHA256SUMS HTTP 404");
        String wantHash = null;
        for (String line : sumsText.split("\\r?\\n")) {
            java.util.regex.Matcher hm = java.util.regex.Pattern
                    .compile("^([0-9a-fA-F]{64})\\s+\\*?(.+)$").matcher(line.trim());
            if (hm.matches() && apkName.equalsIgnoreCase(hm.group(2).trim())) {
                wantHash = hm.group(1);
                break;
            }
        }
        if (wantHash == null) throw new SecurityException("Нет SHA-256 для APK в релизе");

        File apk = new File(c.getCacheDir(), "update.apk");
        if (!(latest.equals(p.pendingUpdate()) && apk.exists())) {
            File tmp = new File(c.getCacheDir(), "update.apk.tmp");
            try {
                final long maxApk = 200L * 1024 * 1024;
                String got = downloadPublicFile(apkUrl, tmp, maxApk, 15000, 60000);
                if (!wantHash.equalsIgnoreCase(got)) {
                    throw new SecurityException("контрольная сумма APK");
                }
                if (!tmp.renameTo(apk)) throw new IllegalStateException("не записать APK");
            } finally {
                tmp.delete();
            }
        }
        p.pendingUpdate(latest);
        notifyUpdate(c, latest);
        return new CheckResult("Есть обновление " + latest, true);
    }

    private static boolean requireVpnOrDirect() {
        if (DanyaVpnService.mustUseVpn()) {
            if (DanyaVpnService.state != DanyaVpnService.State.ON) {
                throw new IllegalStateException("VPN подключается или удерживает Kill Switch");
            }
            return true;
        }
        return false;
    }

    private static String fetchPublicText(String urlStr, int connectMs, int readMs, String accept, long max, boolean allow404) throws Exception {
        if (requireVpnOrDirect()) {
            String current = urlStr;
            java.util.Map<String, String> hdr = new java.util.HashMap<>();
            hdr.put("User-Agent", "DanyaVPN-Android");
            if (accept != null) hdr.put("Accept", accept);
            for (int hops = 0; hops < 6; hops++) {
                if (current == null || !current.startsWith("https://")) {
                    throw new SecurityException("Разрешены только HTTPS-адреса");
                }
                try (ViaVpn.Resp resp = ViaVpn.request("GET", current, hdr, -1, null, readMs)) {
                    if (resp.code == 301 || resp.code == 302 || resp.code == 303 || resp.code == 307 || resp.code == 308) {
                        String loc = resp.headers.get("location");
                        current = new URL(new URL(current), loc == null ? "" : loc).toString();
                        continue;
                    }
                    if (allow404 && resp.code == 404) return null;
                    if (resp.code != 200) throw new IllegalStateException("HTTP " + resp.code);
                    return new String(readCappedStream(resp.body, max), java.nio.charset.StandardCharsets.UTF_8);
                }
            }
            throw new IllegalStateException("Слишком много перенаправлений HTTPS");
        }
        HttpURLConnection conn = openHttpsFollowRedirects(urlStr, connectMs, readMs, accept);
        try {
            int code = conn.getResponseCode();
            if (allow404 && code == 404) return null;
            if (code != 200) throw new IllegalStateException("HTTP " + code);
            return new String(readCapped(conn, max), java.nio.charset.StandardCharsets.UTF_8);
        } finally {
            conn.disconnect();
        }
    }

    private static String downloadPublicFile(String urlStr, File tmp, long max, int connectMs, int readMs) throws Exception {
        if (requireVpnOrDirect()) {
            String current = urlStr;
            java.util.Map<String, String> hdr = new java.util.HashMap<>();
            hdr.put("User-Agent", "DanyaVPN-Android");
            for (int hops = 0; hops < 6; hops++) {
                if (current == null || !current.startsWith("https://")) {
                    throw new SecurityException("Разрешены только HTTPS-адреса");
                }
                try (ViaVpn.Resp resp = ViaVpn.request("GET", current, hdr, -1, null, readMs)) {
                    if (resp.code == 301 || resp.code == 302 || resp.code == 303 || resp.code == 307 || resp.code == 308) {
                        String loc = resp.headers.get("location");
                        current = new URL(new URL(current), loc == null ? "" : loc).toString();
                        continue;
                    }
                    if (resp.code != 200) throw new IllegalStateException("APK HTTP " + resp.code);
                    String cl = resp.headers.get("content-length");
                    if (cl != null) {
                        try { if (Long.parseLong(cl.trim()) > max) throw new IllegalStateException("слишком большой файл"); }
                        catch (NumberFormatException ignored) { }
                    }
                    return writeAndSha256(resp.body, tmp, max);
                }
            }
            throw new IllegalStateException("Слишком много перенаправлений HTTPS");
        }
        HttpURLConnection ac = openHttpsFollowRedirects(urlStr, connectMs, readMs, null);
        try {
            if (ac.getResponseCode() != 200) throw new IllegalStateException("APK HTTP " + ac.getResponseCode());
            if (ac.getContentLengthLong() > max) throw new IllegalStateException("слишком большой файл");
            try (InputStream in = ac.getInputStream()) {
                return writeAndSha256(in, tmp, max);
            }
        } finally {
            ac.disconnect();
        }
    }

    private static byte[] readCappedStream(InputStream in, long max) throws Exception {
        java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream();
        byte[] buf = new byte[1 << 14];
        int n;
        long total = 0;
        while ((n = in.read(buf)) > 0) {
            total += n;
            if (total > max) throw new IllegalStateException("слишком большой файл");
            out.write(buf, 0, n);
        }
        return out.toByteArray();
    }

    private static String writeAndSha256(InputStream in, File tmp, long max) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        try (FileOutputStream out = new FileOutputStream(tmp)) {
            byte[] buf = new byte[1 << 16];
            int n;
            long total = 0;
            while ((n = in.read(buf)) > 0) {
                total += n;
                if (total > max) throw new IllegalStateException("слишком большой файл");
                md.update(buf, 0, n);
                out.write(buf, 0, n);
            }
            out.getFD().sync();
        }
        StringBuilder got = new StringBuilder();
        for (byte x : md.digest()) got.append(String.format("%02x", x));
        return got.toString();
    }

    private static HttpURLConnection openHttpsFollowRedirects(String urlStr, int connectMs, int readMs, String accept) throws Exception {
        String current = urlStr;
        for (int hops = 0; hops < 6; hops++) {
            if (current == null || !current.startsWith("https://")) {
                throw new SecurityException("Разрешены только HTTPS-адреса");
            }
            HttpURLConnection h = (HttpURLConnection) new URL(current).openConnection();
            h.setConnectTimeout(connectMs);
            h.setReadTimeout(readMs);
            h.setInstanceFollowRedirects(false);
            h.setRequestProperty("User-Agent", "DanyaVPN-Android");
            if (accept != null) h.setRequestProperty("Accept", accept);
            int code = h.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String loc = h.getHeaderField("Location");
                URL resolved = new URL(new URL(current), loc == null ? "" : loc);
                h.disconnect();
                current = resolved.toString();
                continue;
            }
            return h;
        }
        throw new IllegalStateException("Слишком много перенаправлений HTTPS");
    }

    private static byte[] readCapped(HttpURLConnection h, long max) throws Exception {
        long len = h.getContentLengthLong();
        if (len > max) throw new IllegalStateException("слишком большой файл");
        try (InputStream in = h.getInputStream()) {
            java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream(len > 0 ? (int) len : 1 << 14);
            byte[] buf = new byte[1 << 14];
            int n;
            long total = 0;
            while ((n = in.read(buf)) > 0) {
                total += n;
                if (total > max) throw new IllegalStateException("слишком большой файл");
                out.write(buf, 0, n);
            }
            return out.toByteArray();
        }
    }

    static byte[] getManagerRelease(String path) throws Exception {
        if (!BuildConfig.IS_PERSONAL) throw new SecurityException("Недоступно в публичной сборке");
        if (!ManagerUpdateProvider.isReleaseFile(path)) throw new IllegalArgumentException("Файл не из канала менеджера");
        CoreClient session = DanyaVpnService.activeUpdateCore();
        if (session == null) throw new IllegalStateException("Нет активного сеанса сервера DanyaVPN");
        return get(session, MANAGER_BASE, path, "version.json".equals(path) ? 32 * 1024 : 32L * 1024 * 1024);
    }

    static JSONObject managerAdmin(String route, String token, String body) throws Exception {
        if (!BuildConfig.IS_PERSONAL) throw new SecurityException("Недоступно в публичной сборке");
        if (!route.matches("pair|overview|job|status|link") || body == null || body.length() > 4096
                || token == null || (!token.isEmpty() && !token.matches("[A-Za-z0-9_-]{32,64}"))) {
            throw new IllegalArgumentException("Некорректный запрос менеджера");
        }
        CoreClient session = DanyaVpnService.activeUpdateCore();
        if (session == null) throw new IllegalStateException("Подключи сервер DanyaVPN в приложении.");
        HttpURLConnection channel = open(session, ADMIN_BASE, route);
        try {
            byte[] request = body.getBytes(java.nio.charset.StandardCharsets.UTF_8);
            if (request.length > 4096) throw new IllegalArgumentException("Слишком большой запрос");
            channel.setRequestMethod("POST");
            channel.setDoOutput(true);
            channel.setConnectTimeout(7000);
            channel.setReadTimeout(12000);
            channel.setFixedLengthStreamingMode(request.length);
            channel.setRequestProperty("Content-Type", "application/json");
            if (!token.isEmpty()) channel.setRequestProperty("Authorization", "Bearer " + token);
            try (OutputStream output = channel.getOutputStream()) { output.write(request); }
            int status = channel.getResponseCode();
            try (InputStream input = status < 400 ? channel.getInputStream() : channel.getErrorStream()) {
                if (input == null) throw new IllegalStateException("Служба управления не ответила.");
                java.io.ByteArrayOutputStream bytes = new java.io.ByteArrayOutputStream();
                byte[] buffer = new byte[4096];
                int read;
                while ((read = input.read(buffer)) != -1) {
                    if (bytes.size() + read > 256 * 1024) throw new IllegalStateException("Превышен размер ответа.");
                    bytes.write(buffer, 0, read);
                }
                requireActive(session);
                return new JSONObject(new String(bytes.toByteArray(), java.nio.charset.StandardCharsets.UTF_8))
                        .put("http", status);
            }
        } finally {
            channel.disconnect();
        }
    }

    private static byte[] get(CoreClient session, String base, String path, long max) throws Exception {
        HttpURLConnection h = open(session, base, path);
        try {
            if (h.getResponseCode() != 200) throw new IllegalStateException("ответ сервера " + h.getResponseCode());
            long len = h.getContentLengthLong();
            if (len > max) throw new IllegalStateException("слишком большой файл");
            try (InputStream in = h.getInputStream()) {
                java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream(len > 0 ? (int) len : 1 << 16);
                byte[] buf = new byte[1 << 16];
                int n;
                long total = 0;
                while ((n = in.read(buf)) > 0) {
                    total += n;
                    if (total > max) throw new IllegalStateException("слишком большой файл");
                    out.write(buf, 0, n);
                }
                requireActive(session);
                return out.toByteArray();
            }
        } finally {
            h.disconnect();
        }
    }

    private static String sha256(byte[] b) throws java.security.NoSuchAlgorithmException {
        StringBuilder s = new StringBuilder();
        for (byte x : MessageDigest.getInstance("SHA-256").digest(b)) s.append(String.format("%02x", x));
        return s.toString();
    }

    private static void notifyUpdate(Context c, String name) {
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        if (nm.getNotificationChannel("update") == null)
            nm.createNotificationChannel(new NotificationChannel("update", "Обновления", NotificationManager.IMPORTANCE_DEFAULT));
        Intent open = new Intent(c, MainActivity.class).setAction(MainActivity.ACTION_UPDATE).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        Notification n = new Notification.Builder(c, "update")
                .setSmallIcon(R.drawable.ic_shield)
                .setContentTitle("DanyaVPN: есть обновление " + name)
                .setContentText("Нажмите, чтобы установить")
                .setContentIntent(PendingIntent.getActivity(c, 5, open, PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT))
                .setAutoCancel(true)
                .build();
        nm.notify(2, n);
    }

    /** Установка скачанного APK. Android покажет своё окно подтверждения. */
    static void install(android.app.Activity a) throws Exception {
        File apk = new File(a.getCacheDir(), "update.apk");
        if (!apk.exists()) throw new IllegalStateException("Файл обновления не найден — проверьте обновления ещё раз");
        PackageInstaller pi = a.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams sp = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        sp.setAppPackageName(a.getPackageName());
        int id = pi.createSession(sp);
        try (PackageInstaller.Session s = pi.openSession(id)) {
            try (OutputStream out = s.openWrite("base.apk", 0, apk.length()); InputStream in = new FileInputStream(apk)) {
                byte[] buf = new byte[1 << 16];
                int n;
                while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
                s.fsync(out);
            }
            Intent cb = new Intent(a, MainActivity.class).setAction(ACTION_INSTALL_STATUS);
            PendingIntent p = PendingIntent.getActivity(a, 6, cb, PendingIntent.FLAG_MUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
            s.commit(p.getIntentSender());
        }
    }
}
