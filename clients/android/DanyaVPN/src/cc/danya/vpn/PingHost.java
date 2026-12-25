package cc.danya.vpn;

import android.app.Service;
import android.content.Intent;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.IBinder;
import android.os.Message;
import android.os.Messenger;
import android.os.Process;
import android.os.RemoteException;
import android.os.SystemClock;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLongArray;

import libv2ray.Libv2ray;

/**
 * Замер задержки серверов без включения VPN — в отдельном процессе «:ping».
 * После замера процесс завершается: временные ядра Xray не оставляют за собой соединений.
 */
public final class PingHost extends Service {
    static final int MSG_PING = 1, MSG_PROGRESS = 2;
    private static final long BATCH_TIMEOUT_MS = TimeUnit.SECONDS.toMillis(150);
    private Messenger messenger;

    @Override public void onCreate() {
        super.onCreate();
        HandlerThread t = new HandlerThread("danya-ping");
        t.start();
        messenger = new Messenger(new Handler(t.getLooper()) {
            @Override public void handleMessage(Message m) { if (m.what == MSG_PING) ping(m); }
        });
    }

    @Override public IBinder onBind(Intent i) { return messenger.getBinder(); }

    private void ping(Message m) {
        Bundle in = m.getData();
        String[] configs = in.getStringArray("configs");
        String assets = in.getString("assets");
        long[] res = new long[configs == null ? 0 : configs.length];
        try { Libv2ray.initCoreEnv(assets, ""); } catch (Throwable ignored) { }
        long deadline = SystemClock.elapsedRealtime() + BATCH_TIMEOUT_MS;
        ExecutorService pool = Executors.newFixedThreadPool(4);
        AtomicInteger done = new AtomicInteger();
        AtomicLongArray measured = new AtomicLongArray(res.length);
        for (int i = 0; i < res.length; i++) {
            final int k = i;
            pool.submit(() -> {
                long delay = PingMeasure.measure(url -> Libv2ray.measureOutboundDelay(configs[k], url),
                        ViaVpn.PRIMARY, ViaVpn.FALLBACK, () -> SystemClock.elapsedRealtime() < deadline);
                if (delay == 0) return;
                measured.set(k, delay);
                if (m.replyTo != null) {
                    try { m.replyTo.send(Message.obtain(null, MSG_PROGRESS, done.incrementAndGet(), res.length)); }
                    catch (RemoteException ignored) { }
                }
            });
        }
        pool.shutdown();
        try {
            pool.awaitTermination(Math.max(0, deadline - SystemClock.elapsedRealtime()), TimeUnit.MILLISECONDS);
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
        } finally {
            pool.shutdownNow();
        }
        for (int i = 0; i < res.length; i++) res[i] = measured.get(i);
        Bundle out = new Bundle();
        out.putLongArray("ms", res);
        if (m.replyTo != null) {
            Message r = Message.obtain(null, MSG_PING);
            r.setData(out);
            try { m.replyTo.send(r); } catch (RemoteException ignored) { }
        }
        Process.killProcess(Process.myPid());
    }

    @Override public boolean onUnbind(Intent i) {
        Process.killProcess(Process.myPid());
        return false;
    }
}
