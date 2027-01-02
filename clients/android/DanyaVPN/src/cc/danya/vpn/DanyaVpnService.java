package cc.danya.vpn;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.content.pm.PackageManager;
import android.net.TrafficStats;
import android.net.VpnService;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.ParcelFileDescriptor;
import android.os.Process;
import android.service.quicksettings.TileService;
import android.content.ComponentName;
import android.util.Log;

import java.io.File;
import java.io.InputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.util.concurrent.CopyOnWriteArrayList;

/** VPN: виртуальный адаптер Android + ядро Xray (libv2ray). */
public final class DanyaVpnService extends VpnService {
    static final int MTU = 1500;
    static final String ACTION_START = "cc.danya.vpn.START", ACTION_STOP = "cc.danya.vpn.STOP",
            ACTION_RECONFIGURE = "cc.danya.vpn.RECONFIGURE";
    private static final String TAG = "DanyaVPN";
    private static final String CHANNEL = "vpn";

    enum State { OFF, CONNECTING, ON, ERROR }

    // Состояние для экрана и плитки
    static volatile State state = State.OFF;
    static volatile boolean killSwitchBlocking;
    static volatile String message = "";

    /** Единая политика: пока VPN включён, подключается или держит Kill Switch, прямой выход мимо туннеля запрещён. */
    static synchronized boolean mustUseVpn() {
        return state == State.ON || state == State.CONNECTING || killSwitchBlocking;
    }
    static volatile long since = 0;
    /** Начало пользовательского сеанса (сохраняется при смене маршрутизации, сбрасывается при остановке/смене сервера). */
    static volatile long userSessionSince = 0;
    static volatile boolean reconfiguring;
    static volatile int networkChangeSeq;
    static volatile int pingMs = -1;
    static volatile String serverHost = "";
    /** Ссылка сервера, к которому реально подключены (выбранный может отличаться). */
    static volatile String serverLink = "";
    private final FailoverPolicy policy=new FailoverPolicy();
    private void resetPlan() {
        policy.reset();
    }
    private static long rx0, tx0;
    private static long carrySessionRx, carrySessionTx;
    private static volatile long loopbackRxExcess, loopbackTxExcess;
    /** Сколько из текущей ноги туннеля уже записано в «трафик за месяц». */
    private static long savedBytes;

    /** Дописать накопленное текущей ноги в месячный счётчик (без двойного подсчёта при реконфигурации). */
    static synchronized void flushTraffic(Context c) {
        long s = currentLegBytes();
        if (s > savedBytes) { new Prefs(c).addMonthBytes(s - savedBytes); savedBytes = s; }
    }

    /** Ещё не записанная часть текущей ноги — для экрана «за месяц». */
    static long unsavedBytes() { return Math.max(0, currentLegBytes() - savedBytes); }
    static final CopyOnWriteArrayList<Runnable> listeners = new CopyOnWriteArrayList<>();

    private volatile ParcelFileDescriptor tun;
    /** Ядро живёт в отдельном процессе (CoreHost) — при остановке процесс завершается вместе с соединениями. */
    private volatile CoreClient core;
    private static volatile CoreClient liveCore;
    private static final java.util.concurrent.ExecutorService lifecycle =
            java.util.concurrent.Executors.newSingleThreadExecutor(r -> new Thread(r, "danya-lifecycle"));
    // Команды и состояние экрана меняются в главном потоке. Ожидание ядра — в lifecycle.
    private volatile int generation;
    private boolean wanted;
    private boolean destroyed;
    private static final java.util.concurrent.ExecutorService probes =
            java.util.concurrent.Executors.newSingleThreadExecutor(r -> new Thread(r, "danya-https-check"));
    private static DanyaVpnService activeService;
    private volatile int healthGeneration;
    private boolean healthPending;
    private boolean networkChanging;

    enum Health { NONE, CHECKING, OK, FAILED }
    static volatile Health health = Health.NONE;
    static volatile boolean healthRechecking;
    static long checkedAt;
    static long checkMs = -1;
    static String healthDetail = "";

    // No disk writes and no extra network requests.
    private static volatile long lastSuccess;
    private static volatile String lastSuccessLink="";
    private static void rememberSuccess() {
        lastSuccessLink=serverLink;
        lastSuccess=checkedAt;
    }
    static long lastVerified(String link) {
        return !link.isEmpty() && link.equals(lastSuccessLink) ? lastSuccess : 0;
    }
    static String healthTitle() {
        switch (health) {
            case OK: return "Трафик через VPN идёт";
            case FAILED:
                if ("Физическая сеть недоступна".equals(healthDetail)) return "Нет сети";
                return "Нет ответа через VPN";
            default: return "Проверяю связь…";
        }
    }

    static void checkNow() {
        DanyaVpnService service = activeService;
        if (service != null) service.checkHealth(false);
    }

    /** Синхронная проверка задержки (вызывать из фонового потока до теста скорости). */
    static void checkNowSync() {
        checkNowSync(false);
    }

    /**
     * Синхронная проверка задержки.
     * Если silent == true и соединение уже подтверждено (Health.OK), статус не сбрасывается в CHECKING —
     * показывается только тихий флаг healthRechecking. Реальная ошибка по-прежнему переводит в Health.FAILED.
     */
    static void checkNowSync(boolean silent) {
        DanyaVpnService service = activeService;
        if (service == null) return;
        CoreClient session = liveCore;
        if (!isActiveCore(session) || service.networkChanging) return;
        final int[] tokenHolder = {-1};
        java.util.concurrent.CountDownLatch prep = new java.util.concurrent.CountDownLatch(1);
        service.main.post(() -> {
            try {
                if (isActiveCore(session) && !service.networkChanging && !service.healthPending) {
                    service.healthPending = true;
                    tokenHolder[0] = service.healthGeneration;
                    if (silent && health == Health.OK) {
                        healthRechecking = true;
                    } else {
                        healthRechecking = false;
                        health = Health.CHECKING;
                        checkMs = -1;
                        checkedAt = 0;
                        service.publishState();
                    }
                }
            } finally {
                prep.countDown();
            }
        });
        try { prep.await(2, java.util.concurrent.TimeUnit.SECONDS); }
        catch (InterruptedException e) { Thread.currentThread().interrupt(); return; }
        int token = tokenHolder[0];
        if (token < 0) return;
        ViaVpn.HealthResult result = ViaVpn.checkWarmHealth();
        java.util.concurrent.CountDownLatch done = new java.util.concurrent.CountDownLatch(1);
        service.main.post(() -> {
            try {
                if (!service.isCurrentProbe(session, token)) return;
                service.healthPending = false;
                healthRechecking = false;
                reconfiguring = false;
                checkMs = result.ms;
                checkedAt = System.currentTimeMillis();
                healthDetail = result.detail;
                health = result.ms > 0 ? Health.OK : Health.FAILED;
                if(result.ms>0)rememberSuccess();
                if (result.ms > 0) service.policy.healthy();
                service.publishState();
            } finally {
                done.countDown();
            }
        });
        try { done.await(2, java.util.concurrent.TimeUnit.SECONDS); }
        catch (InterruptedException e) { Thread.currentThread().interrupt(); }
    }

    static CoreClient activeUpdateCore() {
        CoreClient active = liveCore;
        if (!isActiveCore(active)) return null;
        try {
            return Updater.isTrustedUpdateChannel(XrayConfig.Link.parse(serverLink))
                    && isActiveCore(active) ? active : null;
        } catch (IllegalArgumentException e) {
            return null;
        }
    }

    static boolean isActiveCore(CoreClient active) {
        return active != null && active == liveCore && state == State.ON && active.alive();
    }

    private final Handler main = new Handler(Looper.getMainLooper());

    static void start(Context c) {
        Intent i = new Intent(c, DanyaVpnService.class).setAction(ACTION_START);
        if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i); else c.startService(i);
    }

    static void stop(Context c) {
        new Prefs(c).wasOn(false);
        c.startService(new Intent(c, DanyaVpnService.class).setAction(ACTION_STOP));
    }

    static void restartIfRunning(Context c) {
        if (state == State.ON || state == State.CONNECTING || killSwitchBlocking) {
            c.startService(new Intent(c, DanyaVpnService.class).setAction("cc.danya.vpn.RESTART"));
        }
    }

    /** Переконфигурация маршрутизации без сброса пользовательского таймера и счётчика сеанса. */
    static void reconfigureIfRunning(Context c) {
        if (state == State.ON || state == State.CONNECTING) {
            c.startService(new Intent(c, DanyaVpnService.class).setAction(ACTION_RECONFIGURE));
        }
    }

    static long rawUidRxDelta() {
        if (state != State.ON) return 0;
        long v = TrafficStats.getUidRxBytes(Process.myUid());
        return v < 0 ? 0 : Math.max(0, v - rx0);
    }

    static long rawUidTxDelta() {
        if (state != State.ON) return 0;
        long v = TrafficStats.getUidTxBytes(Process.myUid());
        return v < 0 ? 0 : Math.max(0, v - tx0);
    }

    /** Компенсирует дублирование loopback-трафика (127.0.0.1:SPD_PORT) того же UID во время теста скорости. */
    static synchronized void adjustLoopbackAfterSpeed(boolean download, long realBytes, long uidRxDelta, long uidTxDelta) {
        if (state != State.ON || realBytes <= 0) return;
        if (download) {
            if (uidTxDelta >= (long) (realBytes * 0.7)) {
                loopbackRxExcess += Math.min(realBytes, Math.max(0, uidRxDelta - realBytes));
                loopbackTxExcess += Math.min(realBytes, Math.max(0, uidTxDelta));
            }
        } else {
            if (uidRxDelta >= (long) (realBytes * 0.7)) {
                loopbackTxExcess += Math.min(realBytes, Math.max(0, uidTxDelta - realBytes));
                loopbackRxExcess += Math.min(realBytes, Math.max(0, uidRxDelta));
            }
        }
    }

    static synchronized void addLoopbackExcess(long rxInc, long txInc) {
        if (state != State.ON) return;
        if (rxInc > 0) loopbackRxExcess += rxInc;
        if (txInc > 0) loopbackTxExcess += txInc;
    }

    private static long currentLegRx() {
        if (state != State.ON) return 0;
        return Math.max(0, rawUidRxDelta() - loopbackRxExcess);
    }

    private static long currentLegTx() {
        if (state != State.ON) return 0;
        return Math.max(0, rawUidTxDelta() - loopbackTxExcess);
    }

    private static long currentLegBytes() {
        return currentLegRx() + currentLegTx();
    }

    static long sessionRxBytes() {
        if (state == State.ON || reconfiguring) return carrySessionRx + currentLegRx();
        return 0;
    }

    static long sessionTxBytes() {
        if (state == State.ON || reconfiguring) return carrySessionTx + currentLegTx();
        return 0;
    }

    /** Байты за пользовательский сеанс (сохраняются при смене маршрутизации, без дублирования loopback). */
    static long sessionBytes() {
        return sessionRxBytes() + sessionTxBytes();
    }

    private void set(State s, String msg) {
        // Publish the replacement state before clearing the previous error guard.
        synchronized (DanyaVpnService.class) {
            state = s;
            if (s == State.CONNECTING || s == State.OFF) killSwitchBlocking = false;
        }
        message = msg == null ? "" : msg;
        publishState();
    }

    private void publishState() {
        main.post(() -> {
            for (Runnable r : listeners) r.run();
            try { TileService.requestListeningState(this, new ComponentName(this, VpnTile.class)); } catch (Exception ignored) { }
        });
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent == null ? null : intent.getAction();
        // START_STICKY redelivery is null. An explicit system always-on start can have no action.
        if (!wanted && !ACTION_START.equals(action) && !ACTION_STOP.equals(action)
                && !ACTION_RECONFIGURE.equals(action) && !"cc.danya.vpn.RESTART".equals(action)) {
            Prefs p = new Prefs(this);
            boolean systemAlwaysOn = Build.VERSION.SDK_INT >= 29 && isAlwaysOn();
            if ((intent == null && !p.wasOn() && !systemAlwaysOn)
                    || p.link().isEmpty() || VpnService.prepare(this) != null) {
                stopSelf(startId);
                return START_NOT_STICKY;
            }
        }
        if (ACTION_STOP.equals(action)) {
            new Prefs(this).wasOn(false);
            requestStop(State.OFF, "");
            return START_NOT_STICKY;
        }
        if ("cc.danya.vpn.RESTART".equals(action) && !wanted) return START_NOT_STICKY;
        if (ACTION_RECONFIGURE.equals(action)) {
            if (!wanted) return START_NOT_STICKY;
            requestStart(true);
            return START_STICKY;
        }
        if (!wanted || state == State.ERROR || "cc.danya.vpn.RESTART".equals(action)) { resetPlan(); requestStart(false); }
        return START_STICKY;
    }

    private int invalidateSession() {
        return invalidateSession(false);
    }

    private int invalidateSession(boolean keepUserSession) {
        int token = ++generation;
        main.removeCallbacks(watchdog);
        main.removeCallbacks(updateCheck);
        main.removeCallbacks(netRestart);
        main.removeCallbacks(netRestartRetry);
        main.removeCallbacks(networkLostGrace);
        if (state == State.ON) flushTraffic(this);
        if (keepUserSession) {
            carrySessionRx += currentLegRx();
            carrySessionTx += currentLegTx();
            if (userSessionSince <= 0) userSessionSince = since;
            reconfiguring = true;
        } else {
            carrySessionRx = 0;
            carrySessionTx = 0;
            userSessionSince = 0;
            reconfiguring = false;
        }
        liveCore = null;
        if (activeService == this) activeService = null;
        networkChanging = false;
        resetHealth(Health.NONE);
        pingMs = -1;
        since = 0;
        loopbackRxExcess = 0;
        loopbackTxExcess = 0;
        CoreClient current = core;
        if (current != null) current.cancelStart();
        return token;
    }

    private void requestStart() {
        requestStart(false,true);
    }

    private void requestStart(boolean reconfigure) {
        requestStart(reconfigure,false);
    }

    private void requestStart(boolean reconfigure,boolean restoring) {
        wanted = true;
        int token = invalidateSession(reconfigure);
        String msg = restoring ? "Восстанавливаем…" : reconfigure ? "Применяем настройки…" : "Подключаюсь…";
        set(State.CONNECTING, msg);
        showNotification(msg);
        watchNetwork();
        lifecycle.execute(() -> {
            if (token != generation) return;
            stopCoreProcessOnly();
            if (token == generation) startVpn(token);
        });
    }

    private void startVpn(int token) {
        Prefs p = new Prefs(this);
        ParcelFileDescriptor oldTun = tun;
        ParcelFileDescriptor newTun = null;
        try {
            if (p.link().isEmpty()) throw new IllegalStateException("Нет сервера: скопируйте ссылку и нажмите «+ Добавить сервер»");
            java.util.List<XrayConfig.Link> links;
                links = p.links();
            if (links.isEmpty() && p.link().isEmpty()) throw new IllegalStateException("Выберите сервер вручную");
            if (links.isEmpty()) throw new IllegalStateException("Ссылка сервера испорчена — добавьте сервер заново");
            XrayConfig.Link link = links.get(0);
            String profileName = p.selectedName();
            File assets = prepareGeoFiles();
            if (token != generation) return;

            XrayConfig.Profile prof = XrayConfig.Profile.parse(readAsset(p.profileAsset()));
            boolean rfActive = GeoStore.isRunetfreedomActive(new File(getFilesDir(), "xray"));
            try { prof.applyOverlay(readAsset("routing-overlay.json"), p.mode(), rfActive); } catch (Exception ignored) { }
            try {
                File userOverlay = new File(getFilesDir(), "routing-overlay.user.json");
                if (userOverlay.isFile() && userOverlay.length() <= 256 * 1024) {
                    byte[] bytes = java.nio.file.Files.readAllBytes(userOverlay.toPath());
                    prof.applyOverlay(new String(bytes, java.nio.charset.StandardCharsets.UTF_8), p.mode(), rfActive);
                }
            } catch (Exception ignored) { }
            String config = XrayConfig.build(links, prof);

            Builder b = new Builder()
                    .setSession("DanyaVPN")
                    .setMtu(MTU)
                    .addAddress("172.20.77.2", 30)
                    .addRoute("0.0.0.0", 0)
                    // IPv6 в туннель не берём: Android сам блокирует IPv6 для приложений (без allowFamily),
                    // и они сразу переходят на IPv4. Если взять IPv6 в туннель и там отбрасывать — соединение
                    // успевает «открыться», а потом рвётся (Instagram и др. не работали).
                    .addDnsServer("1.1.1.1")
                    .addDnsServer("8.8.8.8")
                    // Само приложение (ядро Xray) ходит в сеть мимо туннеля — иначе петля
                    .addDisallowedApplication(getPackageName());
            for (String pkg : p.excludedApps()) {
                try {
                    b.addDisallowedApplication(pkg);
                } catch (PackageManager.NameNotFoundException ignored) {
                    // Приложение могли удалить после настройки исключения.
                }
            }
            // Xray does not bind to a physical Network. Let Android track its default,
            // including while this process only sees the VPN itself.
            if (Build.VERSION.SDK_INT >= 29) b.setMetered(false);
            Intent open = new Intent(this, MainActivity.class);
            b.setConfigureIntent(PendingIntent.getActivity(this, 0, open, PendingIntent.FLAG_IMMUTABLE));
            newTun = b.establish();
            if (newTun == null) throw new IllegalStateException("Нет разрешения на VPN — откройте DanyaVPN и разрешите");
            if (oldTun != null && oldTun != newTun) {
                try { oldTun.close(); } catch (Exception ignored) { }
            }
            oldTun = null;
            tun = newTun;

            CoreClient next = new CoreClient(this, () -> main.post(() -> {
                if (token == generation && state == State.ON) {
                    if (!restartAfterFailure("ядро остановилось")) {
                        holdErrorState("Ядро остановилось. Повторите подключение.");
                    }
                }
            }));
            core = next;
            if (token != generation) {
                try { next.stop(); } catch (Exception ignored) { }
                core = null;
                if (!wanted || destroyed) {
                    try { newTun.close(); } catch (Exception ignored) { }
                    tun = null;
                }
                return;
            }
            next.start(config, assets.getAbsolutePath(), newTun);
            main.post(() -> connected(token, next, link, profileName, p));
        } catch (Throwable e) {
            final String errMsg = e.getMessage() == null ? e.toString() : e.getMessage();
            final boolean keepTun = p.killSwitch() && wanted && tun != null;
            if (keepTun) stopCoreProcessOnly();
            else stopCore();
            if (token != generation) return;
            Log.e(TAG, "start failed", e);
            main.post(() -> {
                if (token == generation) {
                    if (keepTun) holdErrorState(errMsg);
                    else requestStop(State.ERROR, errMsg);
                }
            });
        }
    }

    private void connected(int token, CoreClient next, XrayConfig.Link link, String name, Prefs p) {
        if (token != generation) return;
        if (!next.alive()) {
            if (!restartAfterFailure("ядро остановилось при запуске")) {
                holdErrorState("Ядро остановилось. Повторите подключение.");
            }
            return;
        }
        serverHost = name;
        serverLink = link.raw;
        liveCore = next;
        activeService = this;
        killSwitchBlocking = false;
        int uid = Process.myUid();
        rx0 = TrafficStats.getUidRxBytes(uid);
        tx0 = TrafficStats.getUidTxBytes(uid);
        loopbackRxExcess = 0;
        loopbackTxExcess = 0;
        savedBytes = 0;
        long now = System.currentTimeMillis();
        since = now;
        if (userSessionSince <= 0) userSessionSince = now;
        set(State.ON, "");
        p.wasOn(true);
        AutoStart.markConnected(this);
        main.postDelayed(updateCheck, 60_000);
        showNotification("Включён · " + serverHost + " · " + Prefs.modeTitle(p.mode()));
        updateUnderlyingNetwork(getSystemService(android.net.ConnectivityManager.class));
        ping(link, token);
        checkHealth(false);
        if (getSystemService(android.os.PowerManager.class).isInteractive()) {
            main.postDelayed(watchdog, WATCH_MS);
        }
    }

    /** Один TCP-замер после подключения. */
    private void ping(XrayConfig.Link link, int token) {
        new Thread(() -> {
            long start = System.nanoTime();
            int result;
            try (Socket socket = new Socket()) {
                socket.connect(new InetSocketAddress(link.host, link.port), 4000);
                result = (int) ((System.nanoTime() - start) / 1_000_000);
            } catch (Exception e) {
                result = -1;
            }
            final int measured = result;
            main.post(() -> {
                if (token != generation) return;
                pingMs = measured;
                for (Runnable r : listeners) r.run();
            });
        }, "danya-ping").start();
    }

    // ---- Сторож: канал до сервера иногда «зависает» (прямые сайты при этом работают). ----
    // Экономия батареи: при выключенном экране сторож ничего не отправляет в сеть, только «спит».
    // Включили экран — сразу одна проверка (см. screenOn).
    private static final long WATCH_MS = 90000;
    private void recoverCurrent(boolean ok) {
        long now=android.os.SystemClock.elapsedRealtime();
        if(ok){policy.healthy();return;}
        if(!wanted || networkChanging || underlyingNetwork==null || Probe.speeding)return;
        android.os.PowerManager pm=getSystemService(android.os.PowerManager.class);
        if(!pm.isInteractive())return;
        if(!policy.failed(now)){
            if(policy.failures==1 && !pm.isPowerSaveMode()){
                main.removeCallbacks(watchdog);
                main.postDelayed(watchdog,15000);
            }
            return;
        }
        if(restartAfterFailure("повторная проверка не прошла"))policy.restarted(now);
    }
    private final Runnable watchdog = new Runnable() {
        @Override public void run() {
            if (state != State.ON) return;
            if (!getSystemService(android.os.PowerManager.class).isInteractive()) return;
            flushTraffic(DanyaVpnService.this);
            updateUnderlyingNetwork(getSystemService(android.net.ConnectivityManager.class));
            if (!Probe.speeding) checkHealth(true);
            main.postDelayed(this, getSystemService(android.os.PowerManager.class).isPowerSaveMode()?180000:WATCH_MS);
        }
    };

    private void resetHealth(Health next) {
        healthGeneration++;
        healthPending = false;
        healthRechecking = false;
        checkedAt = 0;
        checkMs = -1;
        healthDetail = "";
        health = next;
    }

    private boolean isCurrentProbe(CoreClient session, int token) {
        return token == healthGeneration && isActiveCore(session);
    }

    private void checkHealth(boolean periodic) {
        if (periodic && Probe.speeding) return;
        CoreClient session = liveCore;
        if (!isActiveCore(session) || healthPending || networkChanging) return;
        int token = healthGeneration;
        healthPending = true;
        if (!periodic || health == Health.NONE || health == Health.CHECKING) {
            healthRechecking = false;
            health = Health.CHECKING;
            checkMs = -1;
            checkedAt = 0;
        } else {
            healthRechecking = true;
        }
        publishState();
        probes.execute(() -> {
            if (!isCurrentProbe(session, token)) return;
            ViaVpn.HealthResult result = ViaVpn.checkWarmHealth();
            main.post(() -> {
                if (!isCurrentProbe(session, token)) return;
                healthPending = false;
                healthRechecking = false;
                reconfiguring = false;
                checkMs = result.ms;
                checkedAt = System.currentTimeMillis();
                healthDetail = result.detail;
                health = result.ms > 0 ? Health.OK : Health.FAILED;
                if(result.ms>0)rememberSuccess();
                publishState();
                recoverCurrent(result.ms>0);
            });
        });
    }

    private void markNetworkChanging(boolean available) {
        policy.networkChanged();
        if (state != State.ON) return;
        networkChanging = true;
        if (!available) {
            resetHealth(Health.FAILED);
            healthDetail = "Физическая сеть недоступна";
            checkedAt = System.currentTimeMillis();
            publishState();
        } else if (health != Health.OK) {
            resetHealth(Health.CHECKING);
            publishState();
        } else {
            healthGeneration++;
            healthPending = false;
            healthRechecking = false;
        }
    }

    private android.net.ConnectivityManager.NetworkCallback netCb;
    private android.net.ConnectivityManager.NetworkCallback physicalCb;
    private boolean refreshQueued;
    private static final long HANDOFF_MS = 350;
    // Main-thread observation only. These identities never control the VPN route.
    private final java.util.Set<android.net.Network> physicalNetworks = new java.util.LinkedHashSet<>();
    private final Runnable refreshNetwork = () -> {
        refreshQueued = false;
        if (wanted) updateUnderlyingNetwork(getSystemService(android.net.ConnectivityManager.class));
    };

    private void scheduleNetworkRefresh() {
        if (refreshQueued) return;
        refreshQueued = true;
        main.postDelayed(refreshNetwork, 200);
    }
    private volatile android.net.Network underlyingNetwork;
    private final Runnable networkLostGrace = () -> {
        if (state == State.ON && underlyingNetwork == null) {
            markNetworkChanging(false);
        }
    };
    private boolean networkObserved;

    private final Runnable updateCheck = new Runnable() {
        @Override public void run() {
            if (state != State.ON) return;
            if (System.currentTimeMillis() - new Prefs(DanyaVpnService.this).lastUpdateCheck() > 20 * 3600_000L)
                Updater.checkAsync(DanyaVpnService.this, false);
            main.postDelayed(this, 6 * 3600_000L); // заглядываем раз в 6 часов, качаем не чаще раза в сутки
        }
    };

    private android.content.BroadcastReceiver screenOn;

    private void watchNetwork() {
        if (screenOn == null) {
            screenOn = new android.content.BroadcastReceiver() {
                @Override public void onReceive(Context c, Intent i) {
                    if (state != State.ON) return;
                    main.removeCallbacks(watchdog);
                    if (Intent.ACTION_SCREEN_OFF.equals(i.getAction())) {
                        flushTraffic(DanyaVpnService.this);
                    } else {
                        main.postDelayed(watchdog, 3000);
                    }
                }
            };
            android.content.IntentFilter filter = new android.content.IntentFilter(Intent.ACTION_SCREEN_ON);
            filter.addAction(Intent.ACTION_SCREEN_OFF);
            registerReceiver(screenOn, filter);
        }
        if (netCb != null || physicalCb != null) return;
        android.net.ConnectivityManager cm = getSystemService(android.net.ConnectivityManager.class);
        updateUnderlyingNetwork(cm);
        networkObserved = true;
        netCb = new android.net.ConnectivityManager.NetworkCallback() {
            // Always read the current default on the main thread. A queued callback can be stale.
            private void refresh() {
                main.post(() -> {
                    if (netCb != this) return;
                    updateUnderlyingNetwork(cm);
                    scheduleNetworkRefresh();
                });
            }
            @Override public void onAvailable(android.net.Network network) { refresh(); }
            @Override public void onCapabilitiesChanged(android.net.Network network, android.net.NetworkCapabilities caps) {
                refresh();
            }
            @Override public void onLost(android.net.Network network) {
                main.post(() -> {
                    if (netCb != this || !network.equals(underlyingNetwork)) return;
                    if (!network.equals(cm.getActiveNetwork())) updateUnderlyingNetwork(cm);
                    scheduleNetworkRefresh();
                });
            }
        };
        try {
            cm.registerDefaultNetworkCallback(netCb);
        } catch (Exception e) {
            netCb = null;
        }
        // У смены сети по умолчанию и готовности физического интерфейса разные сроки.
        // Перепроверяем сеть по умолчанию после событий Wi-Fi или мобильного интерфейса.
        physicalCb = new android.net.ConnectivityManager.NetworkCallback() {
            @Override public void onAvailable(android.net.Network network) { observe(network, true); }
            @Override public void onLost(android.net.Network network) { observe(network, false); }
            @Override public void onCapabilitiesChanged(android.net.Network network, android.net.NetworkCapabilities caps) {
                observe(network, true);
            }
            private void observe(android.net.Network network, boolean available) {
                main.post(() -> {
                    if (physicalCb != this) return;
                    if (available) physicalNetworks.add(network);
                    else physicalNetworks.remove(network);
                    scheduleNetworkRefresh();
                });
            }
        };
        try {
            cm.registerNetworkCallback(new android.net.NetworkRequest.Builder()
                    .addCapability(android.net.NetworkCapabilities.NET_CAPABILITY_INTERNET)
                    .addCapability(android.net.NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                    .build(), physicalCb);
        } catch (Exception e) {
            physicalCb = null;
        }
    }

    private static boolean internet(android.net.NetworkCapabilities c) {
        return c != null && !c.hasTransport(android.net.NetworkCapabilities.TRANSPORT_VPN)
                && c.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_INTERNET);
    }

    private android.net.Network bestPhysicalNetwork(android.net.ConnectivityManager cm) {
        android.net.Network active = cm.getActiveNetwork();
        android.net.NetworkCapabilities top = active == null ? null : cm.getNetworkCapabilities(active);
        if (internet(top)) return active;
        // Prefer a validated link. Preserve the observed link on ties, never force Wi-Fi.
        android.net.Network choice = choosePhysical(cm, physicalNetworks, top);
        if (choice != null) return choice;
        return choosePhysical(cm, java.util.Arrays.asList(cm.getAllNetworks()), top);
    }

    private android.net.Network choosePhysical(android.net.ConnectivityManager cm,
                                              Iterable<android.net.Network> networks, android.net.NetworkCapabilities top) {
        android.net.Network best = null;
        int score = -1;
        for (android.net.Network n : networks) {
            android.net.NetworkCapabilities c = cm.getNetworkCapabilities(n);
            if (!internet(c) || !c.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_NOT_VPN)) continue;
            boolean reported = top != null && (
                    (top.hasTransport(android.net.NetworkCapabilities.TRANSPORT_WIFI)
                        && c.hasTransport(android.net.NetworkCapabilities.TRANSPORT_WIFI))
                    || (top.hasTransport(android.net.NetworkCapabilities.TRANSPORT_CELLULAR)
                        && c.hasTransport(android.net.NetworkCapabilities.TRANSPORT_CELLULAR)));
            int rank = (c.hasCapability(android.net.NetworkCapabilities.NET_CAPABILITY_VALIDATED) ? 4 : 0)
                    + (reported ? 2 : 0)
                    + (n.equals(underlyingNetwork) ? 1 : 0);
            if (rank > score) { best = n; score = rank; }
        }
        return best;
    }

    private void updateUnderlyingNetwork(android.net.ConnectivityManager cm) {
        android.net.Network network = bestPhysicalNetwork(cm);
        if (java.util.Objects.equals(underlyingNetwork, network)) return;
        underlyingNetwork = network;
        main.removeCallbacks(networkLostGrace);
        main.removeCallbacks(netRestart);
        main.removeCallbacks(netRestartRetry);
        if (networkObserved && network != null) networkChangeSeq++;
        if (networkObserved) {
            if (network != null) {
                markNetworkChanging(true);
            } else if (state == State.ON) {
                networkChanging = true;
                healthGeneration++;
                healthPending = false;
                healthRechecking = false;
                main.postDelayed(networkLostGrace, 2500);
            }
        }
        // null follows the system default. An empty array would report no connection.
        if (tun != null) setUnderlyingNetworks(null);
        if (network != null && networkObserved && wanted && state == State.ON)
            main.postDelayed(netRestart, HANDOFF_MS);
    }

    private final Runnable netRestart = () -> runNetRestartCheck(0);
    private final Runnable netRestartRetry = () -> runNetRestartCheck(1);

    // Switching transports alone is not a failure. Restart only after two failed checks.
    private void runNetRestartCheck(int attempt) {
        if (!wanted || underlyingNetwork == null || state != State.ON) return;
        android.net.Network expected = underlyingNetwork;
        updateUnderlyingNetwork(getSystemService(android.net.ConnectivityManager.class));
        if (!expected.equals(underlyingNetwork)) return;
        CoreClient session = liveCore;
        if (!isActiveCore(session)) {
            networkChanging = false;
            return; // the existing process-death handler owns recovery
        }
        int token = healthGeneration;
        probes.execute(() -> {
            if (!isCurrentProbe(session, token)) return;
            ViaVpn.HealthResult result = ViaVpn.checkHealth(url -> {
                if (!isCurrentProbe(session, token)) throw new java.util.concurrent.CancellationException();
                return ViaVpn.status(url);
            });
            main.post(() -> {
                if (!wanted || underlyingNetwork == null || !isCurrentProbe(session, token)) return;
                if (result.ms > 0) {
                    networkChanging = false;
                    reconfiguring = false;
                    policy.healthy();
                    checkMs = result.ms;
                    checkedAt = System.currentTimeMillis();
                    healthDetail = result.detail;
                    health = Health.OK;
                    rememberSuccess();
                    publishState();
                    Log.i(TAG, "смена сети без обрыва: канал живой (" + result.ms + " мс, попытка " + (attempt + 1) + ")");
                } else if (attempt == 0) {
                    Log.i(TAG, "смена сети: первая проверка не прошла (" + result.detail + "), повтор через 2 с");
                    main.removeCallbacks(netRestartRetry);
                    main.postDelayed(netRestartRetry, 2000);
                } else {
                    Log.i(TAG, "перезапуск ядра: после смены сети канал не отвечает (" + result.detail + ")");
                    requestStart();
                }
            });
        });
    }

    private void unwatchNetwork() {
        if (screenOn != null) {
            try { unregisterReceiver(screenOn); } catch (Exception ignored) { }
            screenOn = null;
        }
        main.removeCallbacks(refreshNetwork);
        refreshQueued = false;
        physicalNetworks.clear();
        main.removeCallbacks(netRestart);
        main.removeCallbacks(netRestartRetry);
        main.removeCallbacks(networkLostGrace);
        android.net.ConnectivityManager cm = getSystemService(android.net.ConnectivityManager.class);
        if (netCb != null) {
            try { cm.unregisterNetworkCallback(netCb); } catch (Exception ignored) { }
            netCb = null;
        }
        if (physicalCb != null) {
            try { cm.unregisterNetworkCallback(physicalCb); } catch (Exception ignored) { }
            physicalCb = null;
        }
        underlyingNetwork = null;
        networkObserved = false;
    }

    /** Аварийные перезапуски: не больше четырёх в час и одного в минуту. */
    private final java.util.ArrayDeque<Long> autoRestarts = new java.util.ArrayDeque<>();

    private boolean restartAfterFailure(String why) {
        long now = android.os.SystemClock.elapsedRealtime();
        while (!autoRestarts.isEmpty() && now - autoRestarts.peekFirst() > 3600_000) autoRestarts.pollFirst();
        if (!wanted || autoRestarts.size() >= 4
                || (!autoRestarts.isEmpty() && now - autoRestarts.peekLast() < 60_000)) {
            Log.w(TAG, "перезапуск пропущен (" + why + ")");
            return false;
        }
        autoRestarts.addLast(now);
        Log.i(TAG, "перезапуск ядра: " + why);
        requestStart();
        return true;
    }

    private void stopCoreProcessOnly() {
        CoreClient current = core;
        core = null;
        try { if (current != null) current.stop(); } catch (Exception ignored) { }
    }

    private void stopCore() {
        stopCoreProcessOnly();
        try { if (tun != null) tun.close(); } catch (Exception ignored) { }
        tun = null;
    }

    private void holdErrorState(String reason) {
        reconfiguring = false;
        if (new Prefs(this).killSwitch() && tun != null) {
            liveCore = null;
            if (activeService == this) activeService = null;
            main.removeCallbacks(watchdog);
            main.removeCallbacks(updateCheck);
            main.removeCallbacks(netRestart);
            main.removeCallbacks(netRestartRetry);
            main.removeCallbacks(networkLostGrace);
            resetHealth(Health.FAILED);
            killSwitchBlocking = true;
            set(State.ERROR, reason + " Kill Switch блокирует трафик — переподключите или выключите VPN.");
            showNotification("Kill Switch активен · " + reason);
            lifecycle.execute(this::stopCoreProcessOnly);
            return;
        }
        requestStop(State.ERROR, reason);
    }

    private void requestStop(State next, String reason) {
        resetPlan();
        wanted = false;
        killSwitchBlocking = false;
        int token = invalidateSession();
        unwatchNetwork();
        set(next, reason);
        lifecycle.execute(() -> {
            stopCore();
            main.post(() -> {
                if (destroyed || token != generation) return;
                stopForeground(STOP_FOREGROUND_REMOVE);
                stopSelf();
            });
        });
    }

    @Override public void onRevoke() {
        new Prefs(this).wasOn(false);
        main.post(() -> {
            if (!destroyed) requestStop(State.OFF, "");
        });
    }

    @Override public void onDestroy() {
        destroyed = true;
        invalidateSession();
        unwatchNetwork();
        if (wanted) {
            wanted = false;
            set(State.OFF, "");
            lifecycle.execute(this::stopCore);
        }
        super.onDestroy();
    }

    private String readAsset(String name) throws Exception {
        try (InputStream in = getAssets().open(name);
             java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream()) {
            byte[] buf = new byte[8192];
            int r;
            while ((r = in.read(buf)) != -1) out.write(buf, 0, r);
            return out.toString(java.nio.charset.StandardCharsets.UTF_8.name());
        }
    }

    /** Выбирает один проверенный комплект для всего сеанса Xray. */
    private File prepareGeoFiles() throws Exception {
        File root = new File(getFilesDir(), "xray");
        long apkVersion = getPackageManager().getPackageInfo(getPackageName(), 0).lastUpdateTime;
        return GeoStore.prepare(root, apkVersion, new Prefs(this).geoVersion(), getAssets()::open);
    }

    private void showNotification(String text) {
        NotificationManager nm = getSystemService(NotificationManager.class);
        if (nm.getNotificationChannel(CHANNEL) == null)
            nm.createNotificationChannel(new NotificationChannel(CHANNEL, "VPN", NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class), PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this, 1, new Intent(this, DanyaVpnService.class).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE);
        Notification n = new Notification.Builder(this, CHANNEL)
                .setSmallIcon(R.drawable.ic_shield)
                .setContentTitle("DanyaVPN")
                .setContentText(text)
                .setContentIntent(open)
                .setOngoing(true)
                .addAction(new Notification.Action.Builder(null, "Выключить", stop).build())
                .build();
        if (Build.VERSION.SDK_INT >= 34) startForeground(1, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        else startForeground(1, n);
    }
}
