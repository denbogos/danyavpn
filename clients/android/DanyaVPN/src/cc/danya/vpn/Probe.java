package cc.danya.vpn;

import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.ServiceConnection;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.IBinder;
import android.os.Message;
import android.os.Messenger;
import android.util.Base64;

import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.Proxy;
import java.net.URL;
import java.util.List;
import java.util.Map;
import java.util.HashMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/** Замеры: задержка всех серверов (до подключения) и скорость через включённый VPN. Только по кнопке. */
final class Probe {
    static volatile boolean busy;
    static volatile boolean speeding;
    private static volatile CountDownLatch current;

    interface Progress { void on(int done, int total); }
    /** Ход проверки задержки (вызывается из фонового потока). */
    static volatile Progress onProgress;

    /** Остановить идущую проверку задержки: прежние замеры остаются, новые не записываются. */
    static void cancelPing() { CountDownLatch c = current; if (c != null) c.countDown(); }

    /**
     * Свежие результаты этой проверки (мс, -1 — пробный запрос не прошёл). Замеры сохраняются в Prefs.pings.
     * Блокирующий вызов, не из главного потока.
     */
    static Map<String, Long> pingAll(Context ctx, List<String> links) {
        Context c = ctx.getApplicationContext();
        Map<String, Long> measured = new HashMap<>();
        String[] cfg = new String[links.size()];
        for (int i = 0; i < cfg.length; i++) {
            try { cfg[i] = XrayConfig.probe(XrayConfig.Link.parse(links.get(i))); } catch (Exception e) { cfg[i] = "{}"; }
        }
        HandlerThread t = new HandlerThread("danya-ping-reply");
        t.start();
        long[][] got = {null};
        CountDownLatch done = new CountDownLatch(1);
        current = done;
        Messenger replyTo = new Messenger(new Handler(t.getLooper()) {
            @Override public void handleMessage(Message m) {
                if (m.what == PingHost.MSG_PROGRESS) { Progress p = onProgress; if (p != null) p.on(m.arg1, m.arg2); return; }
                got[0] = m.getData().getLongArray("ms"); done.countDown();
            }
        });
        CountDownLatch bound = new CountDownLatch(1);
        Messenger[] remote = {null};
        ServiceConnection conn = new ServiceConnection() {
            @Override public void onServiceConnected(ComponentName n, IBinder b) { remote[0] = new Messenger(b); bound.countDown(); }
            @Override public void onServiceDisconnected(ComponentName n) { done.countDown(); }
        };
        try {
            if (!c.bindService(new Intent(c, PingHost.class), conn, Context.BIND_AUTO_CREATE)) return measured;
            if (!bound.await(10, TimeUnit.SECONDS)) return measured;
            Bundle b = new Bundle();
            b.putStringArray("configs", cfg);
            b.putString("assets", new java.io.File(c.getFilesDir(), "xray").getAbsolutePath());
            Message m = Message.obtain(null, PingHost.MSG_PING);
            m.setData(b);
            m.replyTo = replyTo;
            remote[0].send(m);
            done.await(160, TimeUnit.SECONDS);
        } catch (Exception ignored) {
        } finally {
            try { c.unbindService(conn); } catch (Exception ignored) { }
            t.quitSafely();
            current = null;
        }
        // 0 — сервер не успели проверить: прежний замер убираем (он устарел), но «не отвечает» не пишем
        if (got[0] != null) {
            Prefs prefs = new Prefs(c);
            Map<String, Long> saved = prefs.pings();
            for (int i = 0; i < links.size() && i < got[0].length; i++) {
                String link = links.get(i);
                long value = got[0][i];
                if (value == 0) saved.remove(link);
                else {
                    saved.put(link, value);
                    measured.put(link, value);
                }
            }
            prefs.pings(saved);
        }
        return measured;
    }

    /** Скорость через VPN: [вниз, вверх] в Мбит/с; -1 — не получилось. ≤ 4,5 с и ≤ 50 МБ вниз / ≤ 4 с и ≤ 16 МБ вверх. */
    static double[] speed() {
        double down = -1, up = -1;
        try { down = transfer(true); } catch (Exception e) { android.util.Log.w("DanyaVPN", "скорость вниз: " + e); }
        try { up = transfer(false); } catch (Exception e) { android.util.Log.w("DanyaVPN", "скорость вверх: " + e); }
        return new double[]{down, up};
    }

    private static double transfer(boolean download) throws Exception {
        final byte[] buf = new byte[1 << 16];
        if (download) {
            final long limitMs = 4500, maxBytes = 50_000_000, warmNs = 600_000_000L, minBytes = 512 * 1024;
            final String[] urls = {
                    "https://cachefly.cachefly.net/100mb.test",
                    "https://fsn1-speed.hetzner.com/100MB.bin",
                    "https://speed.cloudflare.com/__down?bytes=50000000"
            };
            Exception lastErr = null;
            for (String url : urls) {
                try (ViaVpn.Resp r = ViaVpn.request("GET", url, null, -1, null, 12000)) {
                    if (r.code < 200 || r.code >= 300) { lastErr = new IllegalStateException("ответ " + r.code + " (" + url + ")"); continue; }
                    String ct = r.headers.get("content-type");
                    if (ct != null && ct.toLowerCase(java.util.Locale.ROOT).startsWith("text/")) {
                        lastErr = new IllegalStateException("небинарный ответ " + ct + " (" + url + ")");
                        continue;
                    }
                    long bytes = 0, warmBytes = 0, t0 = System.nanoTime(), warmT0 = 0;
                    int n;
                    while ((n = r.body.read(buf)) > 0) {
                        long now = System.nanoTime();
                        bytes += n;
                        if (warmT0 == 0 && (now - t0) >= warmNs) warmT0 = now;
                        else if (warmT0 > 0) warmBytes += n;
                        if (bytes >= maxBytes || (now - t0) / 1_000_000 >= limitMs) break;
                    }
                    long end = System.nanoTime();
                    if (bytes < minBytes) {
                        lastErr = new IllegalStateException("слишком мало данных: " + bytes + " Б (" + url + ")");
                        continue;
                    }
                    if (warmT0 > 0 && warmBytes >= 262_144 && (end - warmT0) >= 500_000_000L) {
                        return warmBytes * 8.0 / ((end - warmT0) / 1e9) / 1e6;
                    }
                    double sec = (end - t0) / 1e9;
                    return sec <= 0 ? -1 : bytes * 8.0 / sec / 1e6;
                } catch (Exception e) { lastErr = e; }
            }
            throw lastErr != null ? lastErr : new IllegalStateException("нет ответа");
        }
        // Вверх: 2 параллельных chunked-потока (до 20 МБ и 3,2 с на поток), учитываются только ответы HTTP 2xx
        final int streams = 2;
        final long perStreamMax = 20_000_000L;
        final long upLimitMs = 3200L;
        final byte[] head = (Integer.toHexString(buf.length) + "\r\n").getBytes(StandardCharsets.US_ASCII);
        final byte[] fullChunk = new byte[head.length + buf.length + 2];
        System.arraycopy(head, 0, fullChunk, 0, head.length);
        fullChunk[fullChunk.length - 2] = '\r';
        fullChunk[fullChunk.length - 1] = '\n';
        final long[] okBytes = new long[streams];
        final long[] okStart = new long[streams];
        final long[] okEnd = new long[streams];
        final Thread[] workers = new Thread[streams];
        for (int i = 0; i < streams; i++) {
            final int idx = i;
            workers[i] = new Thread(() -> {
                final long[] sent = {0};
                final long[] st0 = {0};
                try (ViaVpn.Resp r = ViaVpn.request("POST", "https://speed.cloudflare.com/__up", null, -1, o -> {
                    st0[0] = System.nanoTime();
                    while (sent[0] < perStreamMax && (System.nanoTime() - st0[0]) / 1_000_000 < upLimitMs) {
                        int n = (int) Math.min(buf.length, perStreamMax - sent[0]);
                        if (n == buf.length) {
                            o.write(fullChunk);
                        } else {
                            byte[] h = (Integer.toHexString(n) + "\r\n").getBytes(StandardCharsets.US_ASCII);
                            byte[] tail = new byte[h.length + n + 2];
                            System.arraycopy(h, 0, tail, 0, h.length);
                            tail[tail.length - 2] = '\r';
                            tail[tail.length - 1] = '\n';
                            o.write(tail);
                        }
                        sent[0] += n;
                    }
                    o.write("0\r\n\r\n".getBytes(StandardCharsets.US_ASCII));
                    o.flush();
                }, 18000)) {
                    if (r.code >= 200 && r.code < 300 && st0[0] > 0 && sent[0] > 0) {
                        okBytes[idx] = sent[0];
                        okStart[idx] = st0[0];
                        okEnd[idx] = System.nanoTime();
                    } else {
                        android.util.Log.w("DanyaVPN", "скорость вверх поток " + idx + ": HTTP " + r.code);
                    }
                } catch (Exception e) {
                    android.util.Log.w("DanyaVPN", "скорость вверх поток " + idx + ": " + e);
                }
            }, "danya-up-" + i);
            workers[i].start();
        }
        for (Thread w : workers) {
            try { w.join(20_000); } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
        }
        long totalBytes = 0;
        long minStart = Long.MAX_VALUE;
        long maxEnd = 0;
        for (int i = 0; i < streams; i++) {
            if (okBytes[i] > 0 && okStart[i] > 0 && okEnd[i] > okStart[i]) {
                totalBytes += okBytes[i];
                if (okStart[i] < minStart) minStart = okStart[i];
                if (okEnd[i] > maxEnd) maxEnd = okEnd[i];
            }
        }
        double sec = (maxEnd - minStart) / 1e9;
        return totalBytes <= 0 || minStart == Long.MAX_VALUE || sec <= 0 ? -1 : totalBytes * 8.0 / sec / 1e6;
    }
}
