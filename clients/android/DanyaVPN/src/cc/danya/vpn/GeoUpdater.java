package cc.danya.vpn;

import android.content.Context;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Автообновление гео-баз (geoip.dat и geosite.dat) из runetfreedom для публичной сборки.
 * Работает напрямую и через ViaVpn при активном VPN.
 */
final class GeoUpdater {
    private static final long MAX_DAT_BYTES = 64L * 1024 * 1024;
    private static final long MAX_SUM_BYTES = 4096;
    private static final String RF_GEOIP =
            "https://raw.githubusercontent.com/runetfreedom/russia-v2ray-rules-dat/release/geoip.dat";
    private static final String RF_GEOSITE =
            "https://raw.githubusercontent.com/runetfreedom/russia-v2ray-rules-dat/release/geosite.dat";
    private static final Pattern HEX64 = Pattern.compile("\\b([0-9a-fA-F]{64})\\b");

    private GeoUpdater() {}

    static boolean update(Context c) throws Exception {
        if (BuildConfig.IS_PERSONAL) return false;
        Prefs p = new Prefs(c);
        File geoRoot = new File(c.getFilesDir(), "xray");
        String wantIp = extractSha256(downloadBytes(RF_GEOIP + ".sha256sum", MAX_SUM_BYTES));
        String wantSite = extractSha256(downloadBytes(RF_GEOSITE + ".sha256sum", MAX_SUM_BYTES));
        String id = sha256Hex((wantIp + wantSite).getBytes(StandardCharsets.US_ASCII)).substring(0, 16);
        String versionTag = "rf-" + id;
        if (GeoStore.hasVersion(geoRoot, versionTag)) {
            p.lastSuccessfulGeoCheck(System.currentTimeMillis());
            return false;
        }

        File pair = GeoStore.stage(geoRoot);
        boolean committed = false;
        try {
            String gotIp = downloadToFile(RF_GEOIP, new File(pair, "geoip.dat"), MAX_DAT_BYTES);
            String gotSite = downloadToFile(RF_GEOSITE, new File(pair, "geosite.dat"), MAX_DAT_BYTES);
            if (!wantIp.equalsIgnoreCase(gotIp) || !wantSite.equalsIgnoreCase(gotSite)) {
                throw new SecurityException("Контрольная сумма SHA-256 гео-баз не совпала");
            }
            GeoStore.activate(geoRoot, pair, versionTag);
            committed = true;
            p.lastSuccessfulGeoCheck(System.currentTimeMillis());
            return true;
        } finally {
            if (!committed) GeoStore.discard(pair);
        }
    }

    private static String extractSha256(byte[] raw) {
        String text = new String(raw, StandardCharsets.UTF_8).trim();
        Matcher m = HEX64.matcher(text);
        if (!m.find()) throw new SecurityException("Не найден SHA-256 в .sha256sum");
        return m.group(1).toLowerCase(Locale.US);
    }

    private static byte[] downloadBytes(String url, long maxBytes) throws Exception {
        try {
            return downloadBytesDirect(url, maxBytes);
        } catch (Exception direct) {
            if (DanyaVpnService.state != DanyaVpnService.State.ON) throw direct;
            return downloadBytesViaVpn(url, maxBytes);
        }
    }

    private static String downloadToFile(String url, File out, long maxBytes) throws Exception {
        try {
            return downloadToFileDirect(url, out, maxBytes);
        } catch (Exception direct) {
            if (DanyaVpnService.state != DanyaVpnService.State.ON) throw direct;
            return downloadToFileViaVpn(url, out, maxBytes);
        }
    }

    private static byte[] downloadBytesDirect(String url, long maxBytes) throws Exception {
        HttpURLConnection conn = openHttps(url);
        try {
            if (conn.getResponseCode() != 200) throw new IllegalStateException("HTTP " + conn.getResponseCode());
            if (conn.getContentLengthLong() > maxBytes) throw new IllegalStateException("слишком большой файл");
            try (InputStream in = conn.getInputStream()) {
                return readAllCapped(in, maxBytes);
            }
        } finally {
            conn.disconnect();
        }
    }

    private static byte[] downloadBytesViaVpn(String url, long maxBytes) throws Exception {
        String current = url;
        for (int hop = 0; hop < 6; hop++) {
            if (!current.startsWith("https://")) throw new SecurityException("Разрешён только HTTPS");
            try (ViaVpn.Resp resp = ViaVpn.request("GET", current, null, -1, null, 20000)) {
                if (isRedirect(resp.code)) {
                    String loc = resp.headers.get("location");
                    current = new URL(new URL(current), loc == null ? "" : loc).toString();
                    continue;
                }
                if (resp.code != 200) throw new IllegalStateException("HTTP " + resp.code);
                return readAllCapped(resp.body, maxBytes);
            }
        }
        throw new IllegalStateException("Слишком много редиректов");
    }

    private static String downloadToFileDirect(String url, File out, long maxBytes) throws Exception {
        HttpURLConnection conn = openHttps(url);
        try {
            if (conn.getResponseCode() != 200) throw new IllegalStateException("HTTP " + conn.getResponseCode());
            if (conn.getContentLengthLong() > maxBytes) throw new IllegalStateException("слишком большой файл");
            try (InputStream in = conn.getInputStream()) {
                return writeAndHash(in, out, maxBytes);
            }
        } finally {
            conn.disconnect();
        }
    }

    private static String downloadToFileViaVpn(String url, File out, long maxBytes) throws Exception {
        String current = url;
        for (int hop = 0; hop < 6; hop++) {
            if (!current.startsWith("https://")) throw new SecurityException("Разрешён только HTTPS");
            try (ViaVpn.Resp resp = ViaVpn.request("GET", current, null, -1, null, 60000)) {
                if (isRedirect(resp.code)) {
                    String loc = resp.headers.get("location");
                    current = new URL(new URL(current), loc == null ? "" : loc).toString();
                    continue;
                }
                if (resp.code != 200) throw new IllegalStateException("HTTP " + resp.code);
                return writeAndHash(resp.body, out, maxBytes);
            }
        }
        throw new IllegalStateException("Слишком много редиректов");
    }

    private static HttpURLConnection openHttps(String url) throws Exception {
        String current = url;
        for (int hop = 0; hop < 6; hop++) {
            if (!current.startsWith("https://")) throw new SecurityException("Разрешён только HTTPS");
            HttpURLConnection h = (HttpURLConnection) new URL(current).openConnection();
            h.setConnectTimeout(12000);
            h.setReadTimeout(60000);
            h.setInstanceFollowRedirects(false);
            h.setRequestProperty("User-Agent", "DanyaVPN-Android");
            int code = h.getResponseCode();
            if (isRedirect(code)) {
                String loc = h.getHeaderField("Location");
                URL next = new URL(new URL(current), loc == null ? "" : loc);
                h.disconnect();
                current = next.toString();
                continue;
            }
            return h;
        }
        throw new IllegalStateException("Слишком много редиректов");
    }

    private static boolean isRedirect(int code) {
        return code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
    }

    private static byte[] readAllCapped(InputStream in, long maxBytes) throws Exception {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[8192];
        int n;
        long total = 0;
        while ((n = in.read(buf)) > 0) {
            total += n;
            if (total > maxBytes) throw new IllegalStateException("слишком большой файл");
            out.write(buf, 0, n);
        }
        return out.toByteArray();
    }

    private static String writeAndHash(InputStream in, File out, long maxBytes) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        try (FileOutputStream fos = new FileOutputStream(out)) {
            byte[] buf = new byte[1 << 16];
            int n;
            long total = 0;
            while ((n = in.read(buf)) > 0) {
                total += n;
                if (total > maxBytes) throw new IllegalStateException("слишком большой файл");
                md.update(buf, 0, n);
                fos.write(buf, 0, n);
            }
            fos.getFD().sync();
        }
        return hex(md.digest());
    }

    private static String sha256Hex(byte[] data) throws Exception {
        return hex(MessageDigest.getInstance("SHA-256").digest(data));
    }

    private static String hex(byte[] digest) {
        StringBuilder sb = new StringBuilder(digest.length * 2);
        for (byte b : digest) sb.append(String.format(Locale.US, "%02x", b));
        return sb.toString();
    }
}
