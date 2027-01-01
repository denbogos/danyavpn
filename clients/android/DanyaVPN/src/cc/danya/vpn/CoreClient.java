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
import android.os.ParcelFileDescriptor;

import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;

/** Связь основного процесса с ядром в процессе «:core» (CoreHost). Все вызовы — блокирующие, не из главного потока. */
final class CoreClient {
    private final Context ctx;
    private final Runnable onUnexpectedDeath;
    private volatile Messenger remote;
    private volatile IBinder binder;
    private volatile boolean stopping;
    private final java.util.concurrent.atomic.AtomicBoolean lost = new java.util.concurrent.atomic.AtomicBoolean();

    // Android may report the same death through the service connection and Binder.
    private void signalLoss() {
        if (stopping || !lost.compareAndSet(false, true)) return;
        remote = null;
        bindingReady.countDown();
        cancelStart();
        releasePending();
        if (!stopping && onUnexpectedDeath != null) onUnexpectedDeath.run();
    }
    private volatile boolean startCancelled;
    private final CountDownLatch connected = new CountDownLatch(1);
    private volatile CountDownLatch startReply;
    private boolean bound;
    private final CountDownLatch bindingReady = new CountDownLatch(1);
    private ServiceConnection conn;
    private final HandlerThread replies = new HandlerThread("danya-core-reply");
    private final Messenger replyTo;
    private final AtomicInteger ids = new AtomicInteger();
    private final ConcurrentHashMap<Integer, Object[]> pending = new ConcurrentHashMap<>();

    CoreClient(Context c, Runnable onUnexpectedDeath) {
        ctx = c.getApplicationContext();
        this.onUnexpectedDeath = onUnexpectedDeath;
        replies.start();
        replyTo = new Messenger(new Handler(replies.getLooper()) {
            @Override public void handleMessage(Message m) {
                Object[] slot = pending.remove(m.arg1);
                if (slot == null) return;
                slot[1] = m.getData();
                ((CountDownLatch) slot[0]).countDown();
            }
        });
    }

    /** Поднять процесс ядра и запустить ядро. Бросает исключение с понятным текстом при ошибке. */
    void start(String config, String assets, ParcelFileDescriptor tun) throws Exception {
        requireStart();
        conn = new ServiceConnection() {
            @Override public void onServiceConnected(ComponentName n, IBinder b) {
                if (stopping || lost.get()) return;
                binder = b;
                remote = new Messenger(b);
                try {
                    b.linkToDeath(CoreClient.this::signalLoss, 0);
                } catch (android.os.RemoteException dead) { signalLoss(); return; }
                bindingReady.countDown();
                connected.countDown();
            }
            @Override public void onServiceDisconnected(ComponentName n) { signalLoss(); }
            @Override public void onBindingDied(ComponentName n) { signalLoss(); }
            @Override public void onNullBinding(ComponentName n) {
                bindingReady.countDown();
                cancelStart();
            }
        };
        bound = ctx.bindService(new Intent(ctx, CoreHost.class), conn, Context.BIND_AUTO_CREATE | Context.BIND_IMPORTANT);
        if (!bound)
            throw new IllegalStateException("Не удалось запустить ядро");
        if (!connected.await(10, TimeUnit.SECONDS)) throw new IllegalStateException("Ядро не ответило");
        requireStart();
        Bundle b = new Bundle();
        b.putString("config", config);
        b.putString("assets", assets);
        b.putParcelable("tun", tun);
        Bundle r = call(CoreHost.MSG_START, b, 20_000);
        requireStart();
        if (r == null) throw new IllegalStateException("Ядро не ответило");
        if (!r.getBoolean("ok")) throw new IllegalStateException(r.getString("err", "Ядро не запустилось"));
    }

    void cancelStart() {
        startCancelled = true;
        connected.countDown();
        CountDownLatch waiting = startReply;
        if (waiting != null) waiting.countDown();
    }

    private void requireStart() {
        if (startCancelled) throw new java.util.concurrent.CancellationException();
    }

    private void releasePending() {
        for (Object[] slot : pending.values()) ((CountDownLatch) slot[0]).countDown();
    }

    /** Задержка запроса через VPN, мс; -1 — нет связи. */
    long measure(String url) {
        Bundle b = new Bundle();
        b.putString("url", url);
        Bundle r = call(CoreHost.MSG_MEASURE, b, 15_000);
        long ms = r == null ? -1 : r.getLong("ms", -1);
        return ms > 0 ? ms : -1;
    }

    /** Остановить ядро и дождаться завершения его процесса (так закрываются все его соединения). */
    void stop() {
        cancelStart();
        // Быстрая отмена может прийти между bindService и onServiceConnected.
        // Даём начатой привязке завершиться, чтобы отправить MSG_STOP этому процессу.
        if (bound && binder == null) {
            try { bindingReady.await(1500, TimeUnit.MILLISECONDS); }
            catch (InterruptedException e) { Thread.currentThread().interrupt(); }
        }
        stopping = true;
        try {
            IBinder b = binder;
            CountDownLatch dead = new CountDownLatch(1);
            if (b != null) {
                try { b.linkToDeath(dead::countDown, 0); } catch (Exception e) { dead.countDown(); }
            } else dead.countDown();
            call(CoreHost.MSG_STOP, new Bundle(), 3000);
            if (bound) {
                try { ctx.unbindService(conn); } catch (Exception ignored) { }
                bound = false;
                conn = null;
            }
            try { dead.await(3, TimeUnit.SECONDS); }
            catch (InterruptedException e) { Thread.currentThread().interrupt(); }
        } finally {
            remote = null;
            binder = null;
            releasePending();
            replies.quitSafely();
        }
    }

    boolean alive() { return !lost.get() && remote != null; }

    private Bundle call(int what, Bundle data, long timeoutMs) {
        Messenger m = remote;
        if (m == null || (stopping && what != CoreHost.MSG_STOP)) return null;
        int id = ids.incrementAndGet();
        CountDownLatch done = new CountDownLatch(1);
        Object[] slot = {done, null};
        pending.put(id, slot);
        Message msg = Message.obtain(null, what);
        msg.arg1 = id;
        msg.setData(data);
        msg.replyTo = replyTo;
        try {
            if (what == CoreHost.MSG_START) {
                startReply = done;
                if (startCancelled) return null;
            }
            if (stopping && what != CoreHost.MSG_STOP) return null;
            m.send(msg);
            if (!done.await(timeoutMs, TimeUnit.MILLISECONDS)) return null;
            return (Bundle) slot[1];
        } catch (Exception e) {
            return null;
        } finally {
            if (what == CoreHost.MSG_START) startReply = null;
            pending.remove(id);
        }
    }
}
