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
import java.util.concurrent.atomic.AtomicLong;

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
    private static final java.util.concurrent.locks.ReentrantLock probeLock = new java.util.concurrent.locks.ReentrantLock();

    static boolean reachable(Context ctx,String link) {
        if (speeding || !probeLock.tryLock()) return false;
        try {
            Long ms=measure(ctx,java.util.Collections.singletonList(link),true).get(link);
            return ms!=null && ms>0;
        } finally { probeLock.unlock(); }
    }

    static Map<String, Long> pingAll(Context ctx, List<String> links) {
        probeLock.lock();
        try { return measure(ctx,links,false); }
        finally { probeLock.unlock(); }
    }

    private static Map<String, Long> measure(Context ctx,List<String> links,boolean quiet) {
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
        if(!quiet) current = done;
        Messenger replyTo = new Messenger(new Handler(t.getLooper()) {
            @Override public void handleMessage(Message m) {
                if (m.what == PingHost.MSG_PROGRESS) { Progress p = quiet ? null : onProgress; if (p != null) p.on(m.arg1, m.arg2); return; }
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
            done.await(quiet ? 18 : 160, TimeUnit.SECONDS);
        } catch (Exception ignored) {
        } finally {
            try { c.unbindService(conn); } catch (Exception ignored) { }
            t.quitSafely();
            if(!quiet) current = null;
        }
        // 0 — сервер не успели проверить: прежний замер убираем (он устарел), но «не отвечает» не пишем
        if (got[0] != null) {
            if (quiet) {
                if(got[0].length>0) measured.put(links.get(0),got[0][0]);
                return measured;
            }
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

    /** Прогресс теста скорости (вызывается из фонового потока). phase: 1 = приём, 2 = отдача. */
    interface SpeedListener {
        void onUpdate(int phase, double downMbps, double upMbps, float progress);
    }

    /** Скорость через VPN: [вниз, вверх] в Мбит/с; -1 — не получилось. */
    static double[] speed() {
        return speed(false, null, null);
    }

    /**
     * Скорость через VPN с выбором режима, отменой и реальным промежуточным прогрессом.
     * Быстрый: до 25 МБ вниз / 10 МБ вверх (~3–5 с). Точный: до 120 МБ вниз / 60 МБ вверх (~10–14 с).
     */
    static double[] speed(boolean accurate, ViaVpn.CancelToken cancel, SpeedListener listener) {
        double down = -1, up = -1;
        if (cancel != null && cancel.isCancelled()) return new double[]{-1, -1};
        try {
            down = transfer(true, accurate, cancel, listener, -1);
        } catch (Exception e) {
            if (cancel == null || !cancel.isCancelled())
                android.util.Log.w("DanyaVPN", "скорость вниз: " + e);
        }
        if (cancel != null && cancel.isCancelled()) return new double[]{down, -1};
        if (listener != null) listener.onUpdate(2, down, -1, 0.60f);
        try {
            up = transfer(false, accurate, cancel, listener, down);
        } catch (Exception e) {
            if (cancel == null || !cancel.isCancelled())
                android.util.Log.w("DanyaVPN", "скорость вверх: " + e);
        }
        return new double[]{down, up};
    }

    private static void syncLoopback(boolean download, long totalReal, long rxStart, long txStart, long[] applied) {
        if (totalReal <= 0) return;
        long uidRxDelta = Math.max(0, DanyaVpnService.rawUidRxDelta() - rxStart);
        long uidTxDelta = Math.max(0, DanyaVpnService.rawUidTxDelta() - txStart);
        long wantRx = 0, wantTx = 0;
        if (download) {
            if (uidTxDelta >= (long) (totalReal * 0.7)) {
                wantRx = Math.min(totalReal, Math.max(0, uidRxDelta - totalReal));
                wantTx = Math.min(totalReal, Math.max(0, uidTxDelta));
            }
        } else {
            if (uidRxDelta >= (long) (totalReal * 0.7)) {
                wantTx = Math.min(totalReal, Math.max(0, uidTxDelta - totalReal));
                wantRx = Math.min(totalReal, Math.max(0, uidRxDelta));
            }
        }
        long rxInc = Math.max(0, wantRx - applied[0]);
        long txInc = Math.max(0, wantTx - applied[1]);
        if (rxInc > 0 || txInc > 0) {
            DanyaVpnService.addLoopbackExcess(rxInc, txInc);
            applied[0] += rxInc;
            applied[1] += txInc;
        }
    }

    private static double transfer(boolean download, boolean accurate, ViaVpn.CancelToken cancel,
                                   SpeedListener listener, double knownDown) throws Exception {
        final byte[] buf = new byte[1 << 16];
        final long rxStart = DanyaVpnService.rawUidRxDelta();
        final long txStart = DanyaVpnService.rawUidTxDelta();
        final AtomicLong realBytesAcc = new AtomicLong();
        final long[] appliedExcess = {0, 0};
        final Object adjLock = new Object();
        try {
            if (download) {
                final long limitMs = accurate ? 6500L : 3000L;
                final long maxBytes = accurate ? 120_000_000L : 25_000_000L;
                final long warmNs = accurate ? 700_000_000L : 450_000_000L;
                final long minBytes = accurate ? 512 * 1024L : 256 * 1024L;
                final String[] urls = accurate ? new String[]{
                        "https://cachefly.cachefly.net/100mb.test",
                        "https://fsn1-speed.hetzner.com/100MB.bin",
                        "https://speed.cloudflare.com/__down?bytes=100000000"
                } : new String[]{
                        "https://cachefly.cachefly.net/100mb.test",
                        "https://fsn1-speed.hetzner.com/100MB.bin",
                        "https://speed.cloudflare.com/__down?bytes=25000000"
                };
                Exception lastErr = null;
                for (String url : urls) {
                    if (cancel != null && cancel.isCancelled()) return -1;
                    try (ViaVpn.Resp r = ViaVpn.request("GET", url, null, -1, null, 12000, cancel)) {
                        if (r.code < 200 || r.code >= 300) { lastErr = new IllegalStateException("ответ " + r.code + " (" + url + ")"); continue; }
                        String ct = r.headers.get("content-type");
                        if (ct != null && ct.toLowerCase(java.util.Locale.ROOT).startsWith("text/")) {
                            lastErr = new IllegalStateException("небинарный ответ " + ct + " (" + url + ")");
                            continue;
                        }
                        long bytes = 0, warmBytes = 0, t0 = System.nanoTime(), warmT0 = 0, lastReportNs = t0;
                        int n;
                        while ((n = r.body.read(buf)) > 0) {
                            if (cancel != null && cancel.isCancelled()) return -1;
                            long now = System.nanoTime();
                            bytes += n;
                            realBytesAcc.addAndGet(n);
                            if (warmT0 == 0 && (now - t0) >= warmNs) warmT0 = now;
                            else if (warmT0 > 0) warmBytes += n;
                            long elapsedMs = (now - t0) / 1_000_000L;
                            if (listener != null && (now - lastReportNs) >= 180_000_000L) {
                                double cur = -1;
                                if (warmT0 > 0 && warmBytes >= 131_072L && (now - warmT0) >= 250_000_000L) {
                                    cur = warmBytes * 8.0 / ((now - warmT0) / 1e9) / 1e6;
                                } else if (bytes >= 65_536L && elapsedMs >= 350L) {
                                    cur = bytes * 8.0 / ((now - t0) / 1e9) / 1e6;
                                }
                                float p = Math.min(1f, Math.max((float) bytes / (float) maxBytes, elapsedMs / (float) limitMs));
                                synchronized (adjLock) {
                                    syncLoopback(true, realBytesAcc.get(), rxStart, txStart, appliedExcess);
                                }
                                listener.onUpdate(1, cur, -1, 0.14f + p * 0.46f);
                                lastReportNs = now;
                            }
                            if (bytes >= maxBytes || elapsedMs >= limitMs) break;
                        }
                        long end = System.nanoTime();
                        if (cancel != null && cancel.isCancelled()) return -1;
                        if (bytes < minBytes) {
                            lastErr = new IllegalStateException("слишком мало данных: " + bytes + " Б (" + url + ")");
                            continue;
                        }
                        double result;
                        if (warmT0 > 0 && warmBytes >= 262_144 && (end - warmT0) >= 400_000_000L) {
                            result = warmBytes * 8.0 / ((end - warmT0) / 1e9) / 1e6;
                        } else {
                            double sec = (end - t0) / 1e9;
                            result = sec <= 0 ? -1 : bytes * 8.0 / sec / 1e6;
                        }
                        if (listener != null && result > 0) listener.onUpdate(1, result, -1, 0.60f);
                        return result;
                    } catch (Exception e) {
                        if (cancel != null && cancel.isCancelled()) return -1;
                        lastErr = e;
                    }
                }
                throw lastErr != null ? lastErr : new IllegalStateException("нет ответа");
            }
            // Вверх: быстрый (1 поток ≤ 10 МБ / 2.5 с), точный (2 потока ≤ 30 МБ / 4.5 с на поток).
            // Адаптивные POST-запросы (256 КБ – 4 МБ) с Content-Length по keep-alive: байты и live-скорость
            // засчитываются только после HTTP 200 от Cloudflare — без раздутия от локальных буферов и зависания на 93%.
            final int streams = accurate ? 2 : 1;
            final long perStreamMax = accurate ? 30_000_000L : 10_000_000L;
            final long totalMax = perStreamMax * streams;
            final long upLimitMs = accurate ? 4500L : 2500L;
            final long minBurst = 256 * 1024L;
            final long maxBurst = 4 * 1024 * 1024L;
            final long initBurst = knownDown > 0
                    ? Math.max(minBurst, Math.min(2 * 1024 * 1024L, (long) (knownDown * 1e6 / 8.0 * 0.35 / streams)))
                    : 512 * 1024L;
            final long[] okBytes = new long[streams];
            final long[] okStart = new long[streams];
            final long[] okEnd = new long[streams];
            final AtomicLong liveSent = new AtomicLong();
            final AtomicLong firstStartNs = new AtomicLong(0);
            final Thread[] workers = new Thread[streams];
            for (int i = 0; i < streams; i++) {
                final int idx = i;
                workers[i] = new Thread(() -> {
                    if (cancel != null && cancel.isCancelled()) return;
                    javax.net.ssl.SSLSocket ssl = null;
                    try {
                        long sent = 0;
                        long burst = initBurst;
                        long st0 = 0;
                        OutputStream out = null;
                        InputStream in = null;
                        while (sent < perStreamMax && (st0 == 0 || (System.nanoTime() - st0) / 1_000_000L < upLimitMs)) {
                            if (cancel != null && cancel.isCancelled()) return;
                            if (ssl == null) {
                                ssl = ViaVpn.connect("speed.cloudflare.com", 443, 12000, cancel);
                                out = ssl.getOutputStream();
                                in = new java.io.BufferedInputStream(ssl.getInputStream(), 16384);
                            }
                            long curLen = Math.min(burst, perStreamMax - sent);
                            long b0 = System.nanoTime();
                            if (st0 == 0) {
                                st0 = b0;
                                firstStartNs.compareAndSet(0, st0);
                            }
                            String req = "POST /__up HTTP/1.1\r\nHost: speed.cloudflare.com\r\nUser-Agent: DanyaVPN/2.4\r\n"
                                    + "Connection: keep-alive\r\nContent-Type: application/octet-stream\r\n"
                                    + "Content-Length: " + curLen + "\r\n\r\n";
                            out.write(req.getBytes(StandardCharsets.US_ASCII));
                            long rem = curLen;
                            while (rem > 0) {
                                if (cancel != null && cancel.isCancelled()) throw new java.io.InterruptedIOException("cancelled");
                                int n = (int) Math.min(buf.length, rem);
                                out.write(buf, 0, n);
                                rem -= n;
                            }
                            out.flush();
                            String statusLine = ViaVpn.readLine(in);
                            if (statusLine == null) {
                                if (cancel != null) cancel.detach(ssl);
                                try { ssl.close(); } catch (Exception ignored) { }
                                ssl = null;
                                if (sent > 0) break;
                                throw new IllegalStateException("пустой ответ");
                            }
                            String[] parts = statusLine.split(" ");
                            int code = parts.length > 1 ? Integer.parseInt(parts[1]) : 0;
                            Map<String, String> hdr = ViaVpn.readHeadersAndDrain(in);
                            if (code < 200 || code >= 300) {
                                if (cancel == null || !cancel.isCancelled())
                                    android.util.Log.w("DanyaVPN", "скорость вверх поток " + idx + ": HTTP " + code);
                                break;
                            }
                            long b1 = System.nanoTime();
                            sent += curLen;
                            okBytes[idx] = sent;
                            okStart[idx] = st0;
                            okEnd[idx] = b1;
                            long totalNow = liveSent.addAndGet(curLen);
                            realBytesAcc.addAndGet(curLen);
                            synchronized (adjLock) {
                                syncLoopback(false, realBytesAcc.get(), rxStart, txStart, appliedExcess);
                            }
                            if (listener != null) {
                                long tStart = firstStartNs.get();
                                long elMs = tStart > 0 ? (b1 - tStart) / 1_000_000L : 0;
                                double curUp = (tStart > 0 && b1 > tStart)
                                        ? totalNow * 8.0 / ((b1 - tStart) / 1e9) / 1e6 : -1;
                                float p = Math.min(0.98f, Math.max((float) totalNow / (float) totalMax, elMs / (float) upLimitMs));
                                listener.onUpdate(2, knownDown, curUp, 0.60f + p * 0.40f);
                            }
                            double bSec = Math.max(0.05, (b1 - b0) / 1e9);
                            burst = Math.max(minBurst, Math.min(maxBurst, (long) (curLen / bSec * 0.55)));
                            if ("close".equalsIgnoreCase(hdr.get("connection"))) {
                                if (cancel != null) cancel.detach(ssl);
                                try { ssl.close(); } catch (Exception ignored) { }
                                ssl = null;
                                if (sent >= 512 * 1024L && (b1 - st0) / 1_000_000L >= 1200L) break;
                            }
                        }
                    } catch (Exception e) {
                        if (cancel == null || !cancel.isCancelled())
                            android.util.Log.w("DanyaVPN", "скорость вверх поток " + idx + ": " + e);
                    } finally {
                        if (ssl != null) {
                            if (cancel != null) cancel.detach(ssl);
                            try { ssl.close(); } catch (Exception ignored) { }
                        }
                    }
                }, "danya-up-" + i);
                workers[i].start();
            }
            for (Thread w : workers) {
                try { w.join(20_000); } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
            }
            if (cancel != null && cancel.isCancelled()) return -1;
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
            double result = totalBytes <= 0 || minStart == Long.MAX_VALUE || sec <= 0 ? -1 : totalBytes * 8.0 / sec / 1e6;
            if (listener != null && result > 0) listener.onUpdate(2, knownDown, result, 1f);
            return result;
        } finally {
            synchronized (adjLock) {
                syncLoopback(download, realBytesAcc.get(), rxStart, txStart, appliedExcess);
            }
        }
    }
}
