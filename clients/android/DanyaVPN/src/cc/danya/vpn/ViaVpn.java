package cc.danya.vpn;

import android.util.Base64;

import java.io.BufferedInputStream;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;

import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;

/**
 * HTTPS-запрос из самого приложения ЧЕРЕЗ VPN. Приложение исключено из туннеля, поэтому идём через
 * локальный вход ядра spd-in (HTTP-прокси с паролем): сами шлём CONNECT с паролем и поднимаем TLS.
 * (Встроенный HttpURLConnection не передаёт пароль прокси в CONNECT.)
 */
final class ViaVpn {
    /** Токен отмены активных HTTPS-запросов: закрывает сокеты и прерывает блокирующее чтение/запись. */
    static final class CancelToken {
        private volatile boolean cancelled;
        private final java.util.List<Socket> sockets = new java.util.ArrayList<>();

        boolean isCancelled() { return cancelled; }

        synchronized void attach(Socket s) throws java.io.IOException {
            if (cancelled) {
                try { s.close(); } catch (Exception ignored) { }
                throw new java.io.InterruptedIOException("cancelled");
            }
            sockets.add(s);
        }

        synchronized void detach(Socket s) {
            sockets.remove(s);
        }

        void cancel() {
            java.util.List<Socket> toClose;
            synchronized (this) {
                cancelled = true;
                toClose = new java.util.ArrayList<>(sockets);
                sockets.clear();
            }
            for (Socket s : toClose) {
                try { s.close(); } catch (Exception ignored) { }
            }
        }
    }

    /** Ответ: код, заголовки (в нижнем регистре), поток тела (для chunked — уже раскодирован). */
    static final class Resp implements AutoCloseable {
        int code;
        final Map<String, String> headers = new HashMap<>();
        InputStream body;
        Socket socket;
        CancelToken cancel;
        @Override public void close() {
            if (cancel != null && socket != null) cancel.detach(socket);
            try { socket.close(); } catch (Exception ignored) { }
        }
    }

    static final String PRIMARY = "https://www.gstatic.com/generate_204";
    static final String FALLBACK = "https://www.cloudflare.com/cdn-cgi/trace";
    private static final String USER_AGENT = "DanyaVPN/2.4";
    interface StatusRequest {
        int status(String url) throws Exception;
    }

    static final class HealthResult {
        final long ms;
        final String detail;

        HealthResult(long ms, String detail) {
            this.ms = ms;
            this.detail = detail;
        }
    }

    static HealthResult checkHealth(StatusRequest request) {
        HealthResult primary = checkEndpoint(request, PRIMARY, 204);
        return primary.ms > 0 ? primary : checkEndpoint(request, FALLBACK, 200);
    }

    static HealthResult checkWarmHealth() {
        HealthResult primary = checkWarmEndpoint(PRIMARY, 204);
        return primary.ms > 0 ? primary : checkWarmEndpoint(FALLBACK, 200);
    }

    private static HealthResult checkWarmEndpoint(String url, int expected) {
        try {
            URL u = new URL(url);
            int port = u.getPort() > 0 ? u.getPort() : 443;
            String path = u.getFile().isEmpty() ? "/" : u.getFile();
            try (SSLSocket s = connect(u.getHost(), port, 4000)) {
                OutputStream o = s.getOutputStream();
                InputStream in = new BufferedInputStream(s.getInputStream());
                long tCold = System.nanoTime();
                o.write(("GET " + path + " HTTP/1.1\r\nHost: " + u.getHost()
                        + "\r\nUser-Agent: " + USER_AGENT
                        + "\r\nConnection: keep-alive\r\nAccept-Encoding: identity\r\n\r\n")
                        .getBytes(StandardCharsets.US_ASCII));
                o.flush();
                String st1 = readLine(in);
                if (st1 == null) return new HealthResult(-1, "пустой ответ");
                String[] parts1 = st1.split(" ");
                int code1 = parts1.length > 1 ? Integer.parseInt(parts1[1]) : 0;
                long coldMs = Math.max(1, (System.nanoTime() - tCold) / 1_000_000);
                if (code1 != expected) return new HealthResult(-1, "HTTP " + code1);
                Map<String, String> hdr1 = readHeadersAndDrain(in);
                if ("close".equalsIgnoreCase(hdr1.get("connection"))) {
                    return new HealthResult(coldMs, "");
                }

                long bestMs = Long.MAX_VALUE;
                for (int i = 0; i < 3; i++) {
                    boolean last = (i == 2);
                    long t = System.nanoTime();
                    o.write(("GET " + path + " HTTP/1.1\r\nHost: " + u.getHost()
                            + "\r\nUser-Agent: " + USER_AGENT
                            + "\r\nConnection: " + (last ? "close" : "keep-alive")
                            + "\r\nAccept-Encoding: identity\r\n\r\n")
                            .getBytes(StandardCharsets.US_ASCII));
                    o.flush();
                    String st = readLine(in);
                    if (st == null) return new HealthResult(i == 0 ? coldMs : bestMs, "");
                    String[] parts = st.split(" ");
                    int code = parts.length > 1 ? Integer.parseInt(parts[1]) : 0;
                    long ms = Math.max(1, (System.nanoTime() - t) / 1_000_000);
                    if (code != expected) {
                        return i == 0 ? new HealthResult(-1, "HTTP " + code) : new HealthResult(bestMs, "");
                    }
                    if (ms < bestMs) bestMs = ms;
                    if (!last) {
                        Map<String, String> hdr = readHeadersAndDrain(in);
                        if ("close".equalsIgnoreCase(hdr.get("connection"))) {
                            return new HealthResult(bestMs, "");
                        }
                    }
                }
                return new HealthResult(bestMs, "");
            }
        } catch (Exception e) {
            return new HealthResult(-1, checkError(e));
        }
    }

    static Map<String, String> readHeadersAndDrain(InputStream in) throws Exception {
        Map<String, String> hdr = new HashMap<>();
        while (true) {
            String l = readLine(in);
            if (l == null || l.isEmpty()) break;
            int c = l.indexOf(':');
            if (c > 0) hdr.put(l.substring(0, c).trim().toLowerCase(Locale.ROOT), l.substring(c + 1).trim());
        }
        if ("chunked".equalsIgnoreCase(hdr.get("transfer-encoding"))) {
            drainChunked(in);
        } else {
            String cl = hdr.get("content-length");
            if (cl != null) {
                long rem = Long.parseLong(cl.trim());
                byte[] skipBuf = new byte[4096];
                while (rem > 0) {
                    int n = in.read(skipBuf, 0, (int) Math.min(skipBuf.length, rem));
                    if (n <= 0) break;
                    rem -= n;
                }
            }
        }
        return hdr;
    }

    private static void drainChunked(InputStream in) throws Exception {
        Chunked ch = new Chunked(in);
        byte[] buf = new byte[4096];
        while (ch.read(buf) > 0) { /* drain to keep socket reusable */ }
    }

    private static HealthResult checkEndpoint(StatusRequest request, String url, int expected) {
        long start = System.nanoTime();
        try {
            int code = request.status(url);
            if (code == expected) return new HealthResult(Math.max(1, (System.nanoTime() - start) / 1_000_000), "");
            return new HealthResult(-1, "HTTP " + code);
        } catch (Exception e) {
            return new HealthResult(-1, checkError(e));
        }
    }

    private static final class ProxyStatusException extends java.io.IOException {
        final int status;

        ProxyStatusException(int status) { this.status = status; }
    }

    static String checkError(Exception e) {
        if (e instanceof ProxyStatusException) {
            int status = ((ProxyStatusException) e).status;
            return status == 0 ? "Локальный прокси не ответил"
                    : "Локальный прокси вернул HTTP " + status;
        }
        if (e instanceof java.net.SocketTimeoutException) return "Таймаут HTTPS";
        if (e instanceof javax.net.ssl.SSLException || e instanceof SecurityException) return "Ошибка TLS";
        return "Не удалось выполнить HTTPS-запрос";
    }

    static int status(String url) throws Exception {
        try (Resp response = request("GET", url, null, -1, null, 4000)) {
            return response.code;
        }
    }

    static final class GeminiResult {
        final String status;
        final int httpCode;
        final String errorStatus;
        final String errorReason;
        final String detail;

        GeminiResult(String status, int httpCode, String errorStatus, String errorReason, String detail) {
            this.status = status;
            this.httpCode = httpCode;
            this.errorStatus = errorStatus == null ? "" : errorStatus;
            this.errorReason = errorReason == null ? "" : errorReason;
            this.detail = detail == null ? "" : detail;
        }
    }

    static GeminiResult classifyGemini(int httpCode, String body) {
        boolean isJson = false;
        String errStatus = "";
        String errReason = "";
        String errMessage = "";
        try {
            if (body != null && !body.isEmpty()) {
                org.json.JSONObject root = new org.json.JSONObject(body);
                isJson = true;
                org.json.JSONObject err = root.optJSONObject("error");
                if (err != null) {
                    errStatus = err.optString("status", "");
                    errMessage = err.optString("message", "");
                    org.json.JSONArray details = err.optJSONArray("details");
                    if (details != null) {
                        StringBuilder rs = new StringBuilder();
                        for (int i = 0; i < details.length(); i++) {
                            org.json.JSONObject item = details.optJSONObject(i);
                            if (item == null) continue;
                            String r = item.optString("reason", "");
                            if (!r.isEmpty()) {
                                if (rs.length() > 0) rs.append(',');
                                rs.append(r);
                            }
                        }
                        errReason = rs.toString();
                    }
                }
            }
        } catch (Exception ignored) { }

        String all = (errStatus + " " + errReason + " " + errMessage + " " + (body == null ? "" : body))
                .toLowerCase(Locale.ROOT);
        boolean isGeo = all.contains("location is not supported")
                || all.contains("region is not supported")
                || all.contains("user_location_unsupported");
        if (isGeo) {
            return new GeminiResult("REGION_BLOCKED", httpCode, errStatus, errReason,
                    "Регион не поддерживается (" + errStatus + ")");
        }
        if (httpCode == 429 || "RESOURCE_EXHAUSTED".equals(errStatus)
                || all.contains("quota_exceeded") || all.contains("rate_limit_exceeded")) {
            return new GeminiResult("QUOTA_OR_RATE_LIMIT", httpCode, errStatus, errReason,
                    "Превышен лимит API (HTTP " + httpCode + ")");
        }
        if (errReason.contains("API_KEY_INVALID") || all.contains("api key not valid")
                || httpCode == 401 || "UNAUTHENTICATED".equals(errStatus) || "PERMISSION_DENIED".equals(errStatus)) {
            return new GeminiResult("AUTH_ERROR", httpCode, errStatus, errReason,
                    "API отвечает, требуется ключ (" + (errReason.isEmpty() ? errStatus : errReason) + ")");
        }
        if (httpCode == 200 && isJson) {
            return new GeminiResult("OK", httpCode, errStatus, errReason, "OK · HTTP 200");
        }
        return new GeminiResult("MODEL_OR_API_ERROR", httpCode, errStatus, errReason,
                "Ошибка модели/API (HTTP " + httpCode + ")");
    }

    static GeminiResult checkGemini() {
        try (Resp response = request("GET",
                "https://generativelanguage.googleapis.com/v1beta/models?key=invalid_probe",
                null, -1, null, 6000)) {
            String body = readAll(response.body, 16384);
            return classifyGemini(response.code, body);
        } catch (Exception e) {
            return new GeminiResult("NETWORK_OR_TLS_ERROR", 0, "", "", checkError(e));
        }
    }

    static SSLSocket connect(String host, int port, int timeoutMs) throws Exception {
        return connect(host, port, timeoutMs, null);
    }

    static SSLSocket connect(String host, int port, int timeoutMs, CancelToken cancel) throws Exception {
        Socket s = new Socket();
        SSLSocket ssl = null;
        try {
            if (cancel != null) cancel.attach(s);
            s.setTcpNoDelay(true);
            s.setSendBufferSize(512 * 1024);
            s.setReceiveBufferSize(512 * 1024);
            s.connect(new InetSocketAddress("127.0.0.1", XrayConfig.SPD_PORT), timeoutMs);
            s.setSoTimeout(timeoutMs);
            String auth = Base64.encodeToString((XrayConfig.UPD_USER + ":" + XrayConfig.UPD_PASS).getBytes(StandardCharsets.UTF_8), Base64.NO_WRAP);
            OutputStream o = s.getOutputStream();
            o.write(("CONNECT " + host + ":" + port + " HTTP/1.1\r\nHost: " + host + ":" + port
                    + "\r\nProxy-Authorization: Basic " + auth + "\r\n\r\n").getBytes(StandardCharsets.US_ASCII));
            o.flush();
            String status = readLine(s.getInputStream());
            if (status == null || !status.matches("HTTP/1\\.[01] 200.*")) {
                String[] parts = status == null ? new String[0] : status.split(" ", 3);
                int code = parts.length > 1 && parts[1].matches("[0-9]{3}") ? Integer.parseInt(parts[1]) : 0;
                throw new ProxyStatusException(code);
            }
            while (true) { String l = readLine(s.getInputStream()); if (l == null || l.isEmpty()) break; }
            ssl = (SSLSocket) ((SSLSocketFactory) SSLSocketFactory.getDefault()).createSocket(s, host, port, true);
            if (cancel != null) {
                cancel.detach(s);
                cancel.attach(ssl);
            }
            ssl.setSoTimeout(timeoutMs);
            ssl.startHandshake();
            if (!HttpsURLConnection.getDefaultHostnameVerifier().verify(host, ssl.getSession())) {
                if (cancel != null) cancel.detach(ssl);
                ssl.close();
                throw new SecurityException("сертификат не для " + host);
            }
            return ssl;
        } catch (Exception e) {
            if (cancel != null) {
                cancel.detach(s);
                if (ssl != null) cancel.detach(ssl);
            }
            try { if (ssl != null) ssl.close(); } catch (Exception ignored) { }
            try { s.close(); } catch (Exception ignored) { }
            throw e;
        }
    }

    /** GET/POST (тело — bodyLen байт из writer). Возвращает ответ с открытым потоком тела. */
    static Resp request(String method, String url, Map<String, String> hdr, long bodyLen, BodyWriter writer, int timeoutMs) throws Exception {
        return request(method, url, hdr, bodyLen, writer, timeoutMs, null);
    }

    static Resp request(String method, String url, Map<String, String> hdr, long bodyLen, BodyWriter writer, int timeoutMs, CancelToken cancel) throws Exception {
        URL u = new URL(url);
        int port = u.getPort() > 0 ? u.getPort() : 443;
        SSLSocket s = connect(u.getHost(), port, timeoutMs, cancel);
        try {
            String path = u.getFile().isEmpty() ? "/" : u.getFile();
            StringBuilder r = new StringBuilder(method).append(' ').append(path).append(" HTTP/1.1\r\nHost: ").append(u.getHost())
                    .append("\r\nConnection: close\r\nAccept-Encoding: identity\r\n");
            boolean hasUa = false;
            if (hdr != null) {
                for (Map.Entry<String, String> e : hdr.entrySet()) {
                    if ("user-agent".equalsIgnoreCase(e.getKey())) hasUa = true;
                    r.append(e.getKey()).append(": ").append(e.getValue()).append("\r\n");
                }
            }
            if (!hasUa) r.append("User-Agent: ").append(USER_AGENT).append("\r\n");
            if (bodyLen >= 0) r.append("Content-Length: ").append(bodyLen).append("\r\n");
            else if (writer != null) r.append("Transfer-Encoding: chunked\r\n");
            r.append("\r\n");
            OutputStream o = s.getOutputStream();
            o.write(r.toString().getBytes(StandardCharsets.UTF_8));
            if (writer != null) writer.write(o);
            o.flush();
            InputStream in = new BufferedInputStream(s.getInputStream(), 65536);
            Resp resp = new Resp();
            resp.socket = s;
            resp.cancel = cancel;
            String st = readLine(in);
            if (st == null) {
                if (cancel != null) cancel.detach(s);
                s.close();
                throw new IllegalStateException("пустой ответ");
            }
            String[] parts = st.split(" ");
            resp.code = parts.length > 1 ? Integer.parseInt(parts[1]) : 0;
            while (true) {
                String l = readLine(in);
                if (l == null || l.isEmpty()) break;
                int c = l.indexOf(':');
                if (c > 0) resp.headers.put(l.substring(0, c).trim().toLowerCase(Locale.ROOT), l.substring(c + 1).trim());
            }
            resp.body = "chunked".equalsIgnoreCase(resp.headers.get("transfer-encoding")) ? new Chunked(in) : in;
            return resp;
        } catch (Exception e) {
            if (cancel != null) cancel.detach(s);
            try { s.close(); } catch (Exception ignored) { }
            throw e;
        }
    }

    interface BodyWriter { void write(OutputStream o) throws Exception; }

    /** Прочитать всё тело (не больше max байт). */
    static String readAll(InputStream in, int max) throws Exception {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[1 << 14];
        int n, total = 0;
        while ((n = in.read(buf)) > 0) {
            total += n;
            if (total > max) throw new IllegalStateException("слишком большой ответ");
            out.write(buf, 0, n);
        }
        return out.toString("UTF-8");
    }

    static String readLine(InputStream in) throws Exception {
        StringBuilder sb = new StringBuilder();
        int c;
        while ((c = in.read()) != -1) {
            if (c == '\n') break;
            if (c != '\r') sb.append((char) c);
            if (sb.length() > 8192) throw new IllegalStateException("слишком длинная строка");
        }
        return c == -1 && sb.length() == 0 ? null : sb.toString();
    }

    /** Раскодирование Transfer-Encoding: chunked. */
    private static final class Chunked extends InputStream {
        private final InputStream in;
        private long left;
        private boolean eof;
        Chunked(InputStream in) { this.in = in; }

        @Override public int read() throws java.io.IOException {
            byte[] b = new byte[1];
            int n = read(b, 0, 1);
            return n <= 0 ? -1 : b[0] & 0xFF;
        }

        @Override public int read(byte[] b, int off, int len) throws java.io.IOException {
            if (eof) return -1;
            if (left == 0) {
                try {
                    String l = readLine(in);
                    if (l != null && l.isEmpty()) l = readLine(in); // CRLF после предыдущего куска
                    if (l == null) { eof = true; return -1; }
                    int sc = l.indexOf(';');
                    left = Long.parseLong((sc >= 0 ? l.substring(0, sc) : l).trim(), 16);
                } catch (java.io.IOException e) { throw e; } catch (Exception e) { throw new java.io.IOException(e); }
                if (left == 0) { eof = true; return -1; }
            }
            int n = in.read(b, off, (int) Math.min(len, left));
            if (n > 0) left -= n;
            return n;
        }
    }
}
