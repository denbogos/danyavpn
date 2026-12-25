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

    /** Скорость через VPN: [вниз, вверх] в Мбит/с; -1 — не получилось. Качает ≤ 8 с и ≤ 25 МБ. */
    static double[] speed() {
        double down = -1, up = -1;
        try { down = transfer(true); } catch (Exception e) { android.util.Log.w("DanyaVPN", "скорость вниз: " + e); }
        try { up = transfer(false); } catch (Exception e) { android.util.Log.w("DanyaVPN", "скорость вверх: " + e); }
        return new double[]{down, up};
    }

    private static double transfer(boolean download) throws Exception {
        final long limitMs = 8000;
        final byte[] buf = new byte[1 << 16];
        if (download) {
            try (ViaVpn.Resp r = ViaVpn.request("GET", "https://speed.cloudflare.com/__down?bytes=25000000", null, -1, null, 10000)) {
                if (r.code != 200) throw new IllegalStateException("ответ " + r.code);
                long bytes = 0, t0 = System.nanoTime();
                int n;
                while ((n = r.body.read(buf)) > 0) {
                    bytes += n;
                    if ((System.nanoTime() - t0) / 1_000_000 > limitMs) break;
                }
                double sec = (System.nanoTime() - t0) / 1e9;
                return sec <= 0 ? -1 : bytes * 8 / sec / 1e6;
            }
        }
        // Вверх: 6 МБ (или сколько успеем за 8 с)
        final long size = 6_000_000;
        final long[] sent = {0};
        final long[] t0 = {0};
        ViaVpn.Resp r = null;
        try {
            r = ViaVpn.request("POST", "https://speed.cloudflare.com/__up", null, size, o -> {
                t0[0] = System.nanoTime();
                while (sent[0] < size) {
                    int n = (int) Math.min(buf.length, size - sent[0]);
                    o.write(buf, 0, n);
                    sent[0] += n;
                    if ((System.nanoTime() - t0[0]) / 1_000_000 > limitMs) break;
                }
            }, 15000);
        } catch (Exception ignored) {
            // прервали отправку по времени — ответ не важен, считаем по отправленному
        } finally {
            if (r != null) r.close();
        }
        double sec = (System.nanoTime() - t0[0]) / 1e9;
        return t0[0] == 0 || sec <= 0 ? -1 : sent[0] * 8 / sec / 1e6;
    }
}
