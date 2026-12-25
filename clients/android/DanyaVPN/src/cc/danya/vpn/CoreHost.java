package cc.danya.vpn;

import android.app.Service;
import android.content.Intent;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.IBinder;
import android.os.Message;
import android.os.Messenger;
import android.os.ParcelFileDescriptor;
import android.os.Process;
import android.os.RemoteException;
import android.util.Log;

import libv2ray.CoreCallbackHandler;
import libv2ray.CoreController;
import libv2ray.Libv2ray;

/**
 * Ядро Xray в отдельном процессе «:core».
 * Зачем: Xray держит XHTTP-соединения в общей памяти процесса и не закрывает их при остановке ядра —
 * каждое переподключение оставляло 3 «вечных» соединения к серверу (они ещё и пингуются каждые 45 с).
 * Теперь при остановке процесс завершается целиком, и ОС закрывает все его соединения.
 */
public final class CoreHost extends Service {
    static final int MSG_START = 1, MSG_MEASURE = 2, MSG_STOP = 3;
    private static final String TAG = "DanyaVPN";

    private CoreController core;
    private ParcelFileDescriptor tun;
    private HandlerThread thread;
    private Messenger messenger;

    @Override public void onCreate() {
        super.onCreate();
        thread = new HandlerThread("danya-core");
        thread.start();
        messenger = new Messenger(new Handler(thread.getLooper()) {
            @Override public void handleMessage(Message m) { handle(m); }
        });
    }

    @Override public IBinder onBind(Intent i) { return messenger.getBinder(); }

    private void handle(Message m) {
        Bundle in = m.getData();
        Bundle out = new Bundle();
        switch (m.what) {
            case MSG_START:
                try {
                    stopCore();
                    Libv2ray.initCoreEnv(in.getString("assets"), "");
                    tun = in.getParcelable("tun");
                    if (tun == null) throw new IllegalStateException("нет tun");
                    core = Libv2ray.newCoreController(new CoreCallbackHandler() {
                        @Override public long onEmitStatus(long code, String s) { Log.i(TAG, "core: " + s); return 0; }
                        @Override public long shutdown() { return 0; }
                        @Override public long startup() { return 0; }
                    });
                    core.startLoop(in.getString("config"), tun.getFd());
                    out.putBoolean("ok", true);
                } catch (Throwable e) {
                    Log.e(TAG, "core start failed", e);
                    stopCore();
                    out.putBoolean("ok", false);
                    out.putString("err", e.getMessage() == null ? e.toString() : e.getMessage());
                }
                break;
            case MSG_MEASURE:
                long ms = -1;
                try { if (core != null) ms = core.measureDelay(in.getString("url")); } catch (Throwable ignored) { }
                out.putLong("ms", ms);
                break;
            case MSG_STOP:
                stopCore();
                out.putBoolean("ok", true);
                reply(m, out);
                // Завершить процесс: вместе с ним ОС закроет все соединения ядра
                Log.i(TAG, "core: процесс ядра завершается");
                Process.killProcess(Process.myPid());
                return;
        }
        reply(m, out);
    }

    private static void reply(Message m, Bundle data) {
        if (m.replyTo == null) return;
        Message r = Message.obtain(null, m.what);
        r.arg1 = m.arg1;
        r.setData(data);
        try { m.replyTo.send(r); } catch (RemoteException ignored) { }
    }

    private void stopCore() {
        try { if (core != null) core.stopLoop(); } catch (Throwable ignored) { }
        core = null;
        try { if (tun != null) tun.close(); } catch (Exception ignored) { }
        tun = null;
    }

    @Override public boolean onUnbind(Intent i) {
        // Основной процесс отвязался (выключили VPN или он сам упал) — ядро без хозяина не оставляем
        stopCore();
        Process.killProcess(Process.myPid());
        return false;
    }
}
