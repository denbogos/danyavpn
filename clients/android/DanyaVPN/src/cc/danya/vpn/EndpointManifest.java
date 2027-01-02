package cc.danya.vpn;

import android.content.Context;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.KeyFactory;
import java.security.MessageDigest;
import java.security.PublicKey;
import java.security.Signature;
import java.security.spec.X509EncodedKeySpec;
import java.time.Instant;
import java.util.Base64;
import java.util.List;
import java.util.Locale;
import java.util.regex.Pattern;

/**
 * Проверка подписанного ECDSA P-256 манифеста endpoint.json и безопасная замена адреса доверенного профиля сервера DanyaVPN.
 * Резервные профили (Резерв / Backup) не перезаписываются.
 * При пустых endpointUrl/endpointPubKey сетевых обращений нет.
 */
final class EndpointManifest {
    static final String HOSTKEY_REALITY_SHA256 = BuildConfig.HOSTKEY_REALITY_SHA256;
    private static final int MAX_MANIFEST_BYTES = 16 * 1024;
    private static final int TIMEOUT_MS = 8000;
    private static final Pattern DNS_NAME = Pattern.compile(
            "^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+$");
    private static final Pattern IPV4 = Pattern.compile("^(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})$");
    private static final Pattern DIGITS_DOTS = Pattern.compile("^[0-9.]+$");

    static final class Endpoint {
        final long seq;
        final String host;
        final int port;
        final long issuedAtMs;
        final long expiresAtMs;

        Endpoint(long seq, String host, int port, long issuedAtMs, long expiresAtMs) {
            this.seq = seq;
            this.host = host;
            this.port = port;
            this.issuedAtMs = issuedAtMs;
            this.expiresAtMs = expiresAtMs;
        }
    }

    static boolean isValidEndpointHost(String value) {
        if (value == null || value.isEmpty() || value.length() > 253) return false;
        java.util.regex.Matcher m = IPV4.matcher(value);
        if (m.matches()) {
            int[] b = new int[4];
            for (int i = 0; i < 4; i++) {
                String part = m.group(i + 1);
                if (part.length() > 1 && part.startsWith("0")) return false;
                b[i] = Integer.parseInt(part);
                if (b[i] < 0 || b[i] > 255) return false;
            }
            if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            return true;
        }
        if (DIGITS_DOTS.matcher(value).matches()) return false;
        return DNS_NAME.matcher(value).matches();
    }

    static Endpoint verify(String json, String publicKeySpkiB64, long minSeq, long nowMs) throws Exception {
        if (json == null || json.trim().isEmpty()) throw new SecurityException("Пустой endpoint.json");
        if (publicKeySpkiB64 == null || publicKeySpkiB64.trim().isEmpty()) {
            throw new SecurityException("Пустой публичный ключ SPKI");
        }
        JSONObject env = new JSONObject(json);
        if (env.getInt("schema") != 1) throw new SecurityException("Неверная схема манифеста");

        String payloadB64 = env.getString("payload");
        String sigB64 = env.getString("signature");
        String keyId = env.getString("keyId");
        if (payloadB64.isEmpty() || sigB64.isEmpty() || keyId.isEmpty()) {
            throw new SecurityException("Неполная оболочка endpoint.json");
        }

        byte[] spki = Base64.getDecoder().decode(publicKeySpkiB64.trim());
        String expectedKeyId = sha256Hex(spki).substring(0, 16);
        if (!keyId.equals(expectedKeyId)) {
            throw new SecurityException("Несовпадение keyId: " + keyId);
        }

        byte[] payloadBytes = Base64.getDecoder().decode(payloadB64);
        byte[] sigBytes = Base64.getDecoder().decode(sigB64);

        PublicKey pubKey = KeyFactory.getInstance("EC").generatePublic(new X509EncodedKeySpec(spki));
        Signature verifier = Signature.getInstance("SHA256withECDSA");
        verifier.initVerify(pubKey);
        verifier.update(payloadBytes);
        if (!verifier.verify(sigBytes)) {
            throw new SecurityException("Подпись ECDSA не прошла проверку");
        }

        JSONObject p = new JSONObject(new String(payloadBytes, StandardCharsets.UTF_8));
        long seq = p.getLong("seq");
        if (seq <= 0 || seq <= minSeq) {
            throw new SecurityException("Откат или неверный seq: " + seq);
        }

        long issuedAtMs = Instant.parse(p.getString("issuedAt")).toEpochMilli();
        long expiresAtMs = Instant.parse(p.getString("expiresAt")).toEpochMilli();
        if (expiresAtMs <= issuedAtMs) throw new SecurityException("expiresAt <= issuedAt");
        if (nowMs > expiresAtMs) throw new SecurityException("Срок действия endpoint.json истёк");

        String host = p.getString("host");
        if (!isValidEndpointHost(host)) throw new SecurityException("Недопустимый host: " + host);

        int port = p.getInt("port");
        if (port < 1 || port > 65535) throw new SecurityException("Недопустимый port: " + port);

        if (HOSTKEY_REALITY_SHA256.isEmpty()) {
            throw new SecurityException("EndpointManifest отключён в публичной сборке");
        }
        String pin = p.getString("realityPbkSha256");
        if (!Updater.matchesTrustedPin(pin)) {
            throw new SecurityException("Несовпадение realityPbkSha256");
        }

        return new Endpoint(seq, host, port, issuedAtMs, expiresAtMs);
    }

    static boolean isReserveProfile(String name, String rawLink) {
        if (hasReserveTag(name)) return true;
        if (rawLink == null || rawLink.isEmpty()) return false;
        int hash = rawLink.indexOf('#');
        if (hash < 0 || hash + 1 >= rawLink.length()) return false;
        String frag = rawLink.substring(hash + 1);
        try { frag = android.net.Uri.decode(frag); } catch (Exception ignored) { }
        return hasReserveTag(frag);
    }

    private static boolean hasReserveTag(String text) {
        if (text == null || text.isEmpty()) return false;
        String low = text.toLowerCase(Locale.ROOT);
        return low.contains("резерв") || low.contains("backup");
    }

    static String rewriteHost(String rawVless, String newHost, int newPort) {
        XrayConfig.Link link = XrayConfig.Link.parse(rawVless);
        if (!Updater.isTrustedHostkey(link)) {
            throw new SecurityException("Ссылка не является доверенным профилем DanyaVPN");
        }
        if (!isValidEndpointHost(newHost) || newPort < 1 || newPort > 65535) {
            throw new IllegalArgumentException("Недопустимый адрес или порт");
        }
        int schemeEnd = rawVless.indexOf("://");
        int at = schemeEnd >= 0 ? rawVless.indexOf('@', schemeEnd + 3) : -1;
        if (schemeEnd < 0 || at < 0) throw new IllegalArgumentException("Неверный формат vless://");

        int end = rawVless.length();
        for (char sep : new char[]{'?', '#', '/'}) {
            int idx = rawVless.indexOf(sep, at + 1);
            if (idx >= 0 && idx < end) end = idx;
        }
        String updated = rawVless.substring(0, at + 1) + newHost + ":" + newPort + rawVless.substring(end);
        XrayConfig.Link check = XrayConfig.Link.parse(updated);
        if (!Updater.isTrustedHostkey(check) || !newHost.equals(check.host) || check.port != newPort) {
            throw new SecurityException("Проверка обновлённой ссылки DanyaVPN не пройдена");
        }
        return updated;
    }

    static boolean fetchAndApply(Context ctx) throws Exception {
        Prefs prefs = new Prefs(ctx);
        String urlText = prefs.endpointUrl().trim();
        String pubKey = prefs.endpointPubKey().trim();
        if (urlText.isEmpty() || pubKey.isEmpty()) return false;
        if (!urlText.startsWith("https://")) {
            throw new SecurityException("endpointUrl должен использовать HTTPS");
        }

        String body;
        if (DanyaVpnService.mustUseVpn()) {
            if (DanyaVpnService.state != DanyaVpnService.State.ON) {
                throw new IllegalStateException("VPN активен или удерживает Kill Switch — выключите VPN для прямого обновления адреса");
            }
            body = fetchManifestViaVpn(urlText);
        } else {
            body = fetchManifestDirect(urlText);
        }

        long currentSeq = prefs.endpointSeq();
        long minSeq = currentSeq > 0 ? currentSeq - 1L : 0L;
        Endpoint ep = verify(body, pubKey, minSeq, System.currentTimeMillis());
        if (ep.seq == currentSeq) return false;
        boolean changed = false;
        List<Prefs.Server> servers = prefs.servers();
        for (Prefs.Server s : servers) {
            XrayConfig.Link parsed;
            try { parsed = XrayConfig.Link.parse(s.link); } catch (Exception ignored) { continue; }
            if (!Updater.isTrustedHostkey(parsed)) continue;
            if (isReserveProfile(s.name, s.link)) continue;
            if (ep.host.equalsIgnoreCase(parsed.host) && ep.port == parsed.port) continue;
            String updated = rewriteHost(s.link, ep.host, ep.port);
            prefs.addServer(XrayConfig.Link.parse(updated), s.name);
            changed = true;
        }
        prefs.endpointSeq(ep.seq);
        return changed;
    }

    private static String fetchManifestViaVpn(String urlText) throws Exception {
        try (ViaVpn.Resp resp = ViaVpn.request("GET", urlText, null, -1, null, TIMEOUT_MS)) {
            if (resp.code != 200) {
                throw new IllegalStateException("HTTP " + resp.code);
            }
            String cl = resp.headers.get("content-length");
            if (cl != null) {
                try {
                    if (Long.parseLong(cl.trim()) > MAX_MANIFEST_BYTES) {
                        throw new SecurityException("endpoint.json превышает 16 КиБ");
                    }
                } catch (NumberFormatException ignored) { }
            }
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[4096];
            int n;
            while ((n = resp.body.read(buf)) > 0) {
                if (out.size() + n > MAX_MANIFEST_BYTES) {
                    throw new SecurityException("endpoint.json превышает 16 КиБ");
                }
                out.write(buf, 0, n);
            }
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    private static String fetchManifestDirect(String urlText) throws Exception {
        HttpURLConnection conn = (HttpURLConnection) new URL(urlText).openConnection();
        try {
            conn.setConnectTimeout(TIMEOUT_MS);
            conn.setReadTimeout(TIMEOUT_MS);
            conn.setInstanceFollowRedirects(false);
            if (conn.getResponseCode() != 200) {
                throw new IllegalStateException("HTTP " + conn.getResponseCode());
            }
            if (conn.getContentLengthLong() > MAX_MANIFEST_BYTES) {
                throw new SecurityException("endpoint.json превышает 16 КиБ");
            }
            try (InputStream in = conn.getInputStream()) {
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                byte[] buf = new byte[4096];
                int n;
                while ((n = in.read(buf)) > 0) {
                    if (out.size() + n > MAX_MANIFEST_BYTES) {
                        throw new SecurityException("endpoint.json превышает 16 КиБ");
                    }
                    out.write(buf, 0, n);
                }
                return new String(out.toByteArray(), StandardCharsets.UTF_8);
            }
        } finally {
            conn.disconnect();
        }
    }

    private static String sha256Hex(byte[] data) throws Exception {
        byte[] hash = MessageDigest.getInstance("SHA-256").digest(data);
        StringBuilder sb = new StringBuilder(hash.length * 2);
        for (byte b : hash) sb.append(String.format(Locale.US, "%02x", b));
        return sb.toString();
    }
}
