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
    static final String ACTION_START = "cc.danya.vpn.START", ACTION_STOP = "cc.danya.vpn.STOP";
    private static final String TAG = "DanyaVPN";
    private static final String CHANNEL = "vpn";

    enum State { OFF, CONNECTING, ON, ERROR }

    // Состояние для экрана и плитки
    static volatile State state = State.OFF;
    static volatile String message = "";
    static volatile long since = 0;
    static volatile int pingMs = -1;
    static volatile String serverHost = "";
    /** Ссылка сервера, к которому реально подключены (выбранный может отличаться). */
    static volatile String serverLink = "";
    static volatile boolean autoConnected = false;
    static volatile java.util.List<String> activeAutoNames = java.util.Collections.emptyList();
    static volatile java.util.List<String> activeAutoLinks = java.util.Collections.emptyList();
    private static long rx0, tx0;
    /** Сколько из текущего сеанса уже записано в «трафик за месяц». */
    private static long savedBytes;

    /** Дописать накопленное в месячный счётчик (чтобы не терять при обновлении или убийстве процесса). */
    static synchronized void flushTraffic(Context c) {
        long s = sessionBytes();
        if (s > savedBytes) { new Prefs(c).addMonthBytes(s - savedBytes); savedBytes = s; }
    }

    /** Ещё не записанная часть сеанса — для экрана «за месяц». */
    static long unsavedBytes() { return Math.max(0, sessionBytes() - savedBytes); }
    static final CopyOnWriteArrayList<Runnable> listeners = new CopyOnWriteArrayList<>();

    private ParcelFileDescriptor tun;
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
    static long checkedAt;
    static long checkMs = -1;
    static String healthDetail = "";

    static String healthTitle() {
        switch (health) {
            case OK: return "Трафик через VPN идёт";
            case FAILED: return "Нет ответа через VPN";
            default: return "Проверяю связь…";
        }
    }

    static void checkNow() {
        DanyaVpnService service = activeService;
        if (service != null) service.checkHealth(false);
    }

    /** Синхронная проверка задержки (вызывать из фонового потока до теста скорости). */
    static void checkNowSync() {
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
                    health = Health.CHECKING;
                    checkMs = -1;
                    checkedAt = 0;
                    service.publishState();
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
                checkMs = result.ms;
                checkedAt = System.currentTimeMillis();
                healthDetail = result.detail;
                health = result.ms > 0 ? Health.OK : Health.FAILED;
                if (result.ms > 0) service.watchFails = 0;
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
        c.startService(new Intent(c, DanyaVpnService.class).setAction(ACTION_STOP));
    }

    static void restartIfRunning(Context c) {
        if (state == State.ON || state == State.CONNECTING) {
            c.startService(new Intent(c, DanyaVpnService.class).setAction("cc.danya.vpn.RESTART"));
        }
    }

    /** Байты за сеанс (всё, что прошло через ядро). */
    static long sessionBytes() {
        if (state != State.ON) return 0;
        int uid = Process.myUid();
        return Math.max(0, TrafficStats.getUidRxBytes(uid) - rx0) + Math.max(0, TrafficStats.getUidTxBytes(uid) - tx0);
    }

    private void set(State s, String msg) {
        state = s;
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
        String action = intent == null ? ACTION_START : intent.getAction();
        if (ACTION_STOP.equals(action)) {
            new Prefs(this).wasOn(false);
            requestStop(State.OFF, "");
            return START_NOT_STICKY;
        }
        if ("cc.danya.vpn.RESTART".equals(action) && !wanted) return START_NOT_STICKY;
        if (!wanted || "cc.danya.vpn.RESTART".equals(action)) requestStart();
        return START_STICKY;
    }

    private int invalidateSession() {
        int token = ++generation;
        main.removeCallbacks(watchdog);
        main.removeCallbacks(updateCheck);
        main.removeCallbacks(netRestart);
        if (state == State.ON) flushTraffic(this);
        liveCore = null;
        if (activeService == this) activeService = null;
        networkChanging = false;
        resetHealth(Health.NONE);
        pingMs = -1;
        since = 0;
        autoConnected = false;
        activeAutoNames = java.util.Collections.emptyList();
        activeAutoLinks = java.util.Collections.emptyList();
        CoreClient current = core;
        if (current != null) current.cancelStart();
        return token;
    }

    private void requestStart() {
        wanted = true;
        int token = invalidateSession();
        set(State.CONNECTING, "Подключаюсь…");
        showNotification("Подключаюсь…");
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
            java.util.List<String> autoNames = new java.util.ArrayList<>();
            java.util.List<String> autoLinks = new java.util.ArrayList<>();
            if (p.isAuto()) {
                links = new java.util.ArrayList<>();
                for (Prefs.Server srv : p.autoTopCandidates(3)) {
                    try {
                        links.add(XrayConfig.Link.parse(srv.link));
                        autoNames.add(srv.name);
                        autoLinks.add(srv.link);
                    } catch (Exception ignored) { }
                }
            } else {
                links = p.links();
            }
            if (links.isEmpty()) throw new IllegalStateException("Ссылка сервера испорчена — добавьте сервер заново");
            final boolean isAutoMany = p.isAuto() && links.size() > 1;
            final java.util.List<String> fAutoNames = java.util.Collections.unmodifiableList(autoNames);
            final java.util.List<String> fAutoLinks = java.util.Collections.unmodifiableList(autoLinks);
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
            android.net.Network network = underlyingNetwork;
            if (network != null) b.setUnderlyingNetworks(new android.net.Network[]{network});
            if (Build.VERSION.SDK_INT >= 29) b.setMetered(false);
            Intent open = new Intent(this, MainActivity.class);
            b.setConfigureIntent(PendingIntent.getActivity(this, 0, open, PendingIntent.FLAG_IMMUTABLE));
            newTun = b.establish();
            if (newTun == null) throw new IllegalStateException("Нет разрешения на VPN — откройте DanyaVPN и разрешите");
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
                if (oldTun == null || oldTun != newTun) {
                    try { newTun.close(); } catch (Exception ignored) { }
                    tun = oldTun;
                }
                return;
            }
            next.start(config, assets.getAbsolutePath(), newTun);
            if (oldTun != null && oldTun != newTun) {
                try { oldTun.close(); } catch (Exception ignored) { }
            }
            main.post(() -> connected(token, next, link, profileName, p, isAutoMany, fAutoNames, fAutoLinks));
        } catch (Throwable e) {
            if (newTun != null && newTun != oldTun) {
                try { newTun.close(); } catch (Exception ignored) { }
                tun = oldTun;
            }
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

    private void connected(int token, CoreClient next, XrayConfig.Link link, String name, Prefs p,
                           boolean isAutoMany, java.util.List<String> autoNames, java.util.List<String> autoLinks) {
        if (token != generation) return;
        if (!next.alive()) {
            if (!restartAfterFailure("ядро остановилось при запуске")) {
                holdErrorState("Ядро остановилось. Повторите подключение.");
            }
            return;
        }
        serverHost = name;
        autoConnected = isAutoMany;
        activeAutoNames = autoNames;
        activeAutoLinks = autoLinks;
        serverLink = isAutoMany ? Prefs.AUTO_LINK : link.raw;
        liveCore = next;
        activeService = this;
        int uid = Process.myUid();
        rx0 = TrafficStats.getUidRxBytes(uid);
        tx0 = TrafficStats.getUidTxBytes(uid);
        savedBytes = 0;
        since = System.currentTimeMillis();
        set(State.ON, "");
        p.wasOn(true);
        main.postDelayed(updateCheck, 60_000);
        showNotification("Включён · " + serverHost + " · " + Prefs.modeTitle(p.mode()));
        ping(link, token);
        watchFails = 0;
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
    private static final long WATCH_MS = 90 * 1000, MIN_RESTART_GAP_MS = 5 * 60 * 1000;
    private int watchFails;
    private long lastAutoRestart;
    private final Runnable watchdog = new Runnable() {
        @Override public void run() {
            if (state != State.ON) return;
            if (!getSystemService(android.os.PowerManager.class).isInteractive()) return;
            flushTraffic(DanyaVpnService.this);
            if (!Probe.speeding) checkHealth(true);
            main.postDelayed(this, WATCH_MS);
        }
    };

    private void resetHealth(Health next) {
        healthGeneration++;
        healthPending = false;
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
            health = Health.CHECKING;
            checkMs = -1;
            checkedAt = 0;
        }
        publishState();
        probes.execute(() -> {
            if (!isCurrentProbe(session, token)) return;
            ViaVpn.HealthResult result = ViaVpn.checkWarmHealth();
            main.post(() -> {
                if (!isCurrentProbe(session, token)) return;
                healthPending = false;
                checkMs = result.ms;
                checkedAt = System.currentTimeMillis();
                healthDetail = result.detail;
                health = result.ms > 0 ? Health.OK : Health.FAILED;
                publishState();
                if (result.ms > 0) watchFails = 0;
                else if (periodic && ++watchFails >= 2
                        && android.os.SystemClock.elapsedRealtime() - lastAutoRestart > MIN_RESTART_GAP_MS
                        && restartAfterFailure("канал не отвечал")) {
                    lastAutoRestart = android.os.SystemClock.elapsedRealtime();
                }
            });
        });
    }

    private void markNetworkChanging(boolean available) {
        if (state != State.ON) return;
        networkChanging = true;
        resetHealth(available ? Health.CHECKING : Health.FAILED);
        if (!available) {
            healthDetail = "Физическая сеть недоступна";
            checkedAt = System.currentTimeMillis();
        }
        publishState();
    }

    private android.net.ConnectivityManager.NetworkCallback netCb;
    private android.net.ConnectivityManager.NetworkCallback physicalCb;
    private final Runnable refreshNetwork = () -> {
        if (wanted) updateUnderlyingNetwork(getSystemService(android.net.ConnectivityManager.class));
    };

    private void scheduleNetworkRefresh() {
        main.removeCallbacks(refreshNetwork);
        main.postDelayed(refreshNetwork, 1500);
    }
    private volatile android.net.Network underlyingNetwork;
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
            @Override public void onAvailable(android.net.Network network) {
                main.post(() -> { if (netCb == this) updateUnderlyingNetwork(cm); });
            }

            @Override public void onCapabilitiesChanged(android.net.Network network, android.net.NetworkCapabilities caps) {
                if (caps.hasTransport(android.net.NetworkCapabilities.TRANSPORT_VPN)) return;
                main.post(() -> {
                    if (netCb != this) return;
                    applyUnderlyingNetwork(network);
                    scheduleNetworkRefresh();
                });
            }

            @Override public void onLost(android.net.Network network) {
                main.post(() -> {
                    if (netCb != this) return;
                    if (!network.equals(underlyingNetwork)) return;
                    underlyingNetwork = null;
                    markNetworkChanging(false);
                    main.removeCallbacks(netRestart);
                    setUnderlyingNetworks(new android.net.Network[0]);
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
            @Override public void onAvailable(android.net.Network network) { refresh(); }
            @Override public void onLost(android.net.Network network) { refresh(); }
            @Override public void onCapabilitiesChanged(android.net.Network network, android.net.NetworkCapabilities caps) {
                refresh();
            }

            private void refresh() {
                main.post(() -> { if (physicalCb == this) scheduleNetworkRefresh(); });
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

    private void updateUnderlyingNetwork(android.net.ConnectivityManager cm) {
        android.net.Network network = cm.getActiveNetwork();
        android.net.NetworkCapabilities caps = network == null ? null : cm.getNetworkCapabilities(network);
        if (network != null && (caps == null
                || caps.hasTransport(android.net.NetworkCapabilities.TRANSPORT_VPN))) return;
        applyUnderlyingNetwork(network);
    }

    private void applyUnderlyingNetwork(android.net.Network network) {
        if (java.util.Objects.equals(underlyingNetwork, network)) return;
        underlyingNetwork = network;
        if (networkObserved) markNetworkChanging(network != null);
        main.removeCallbacks(netRestart);
        setUnderlyingNetworks(network == null ? new android.net.Network[0] : new android.net.Network[]{network});
        if (network != null) {
            if (networkObserved && wanted) main.postDelayed(netRestart, 1800);
        }
    }

    // После смены сети (Wi-Fi ↔ 4G) сначала мягко проверяем, живой ли текущий туннель.
    // Если связь есть — не рвём активные соединения перезапуском :core; если нет — переподключаем.
    private final Runnable netRestart = () -> {
        if (!wanted || underlyingNetwork == null) return;
        CoreClient session = liveCore;
        if (state != State.ON || !isActiveCore(session)) {
            Log.i(TAG, "перезапуск ядра: сменилась сеть");
            requestStart();
            return;
        }
        int token = healthGeneration;
        probes.execute(() -> {
            if (!isCurrentProbe(session, token)) return;
            ViaVpn.HealthResult result = ViaVpn.checkWarmHealth();
            main.post(() -> {
                if (!wanted || underlyingNetwork == null || !isCurrentProbe(session, token)) return;
                if (result.ms > 0) {
                    networkChanging = false;
                    watchFails = 0;
                    checkMs = result.ms;
                    checkedAt = System.currentTimeMillis();
                    healthDetail = result.detail;
                    health = Health.OK;
                    publishState();
                    Log.i(TAG, "смена сети без обрыва: канал живой (" + result.ms + " мс)");
                } else {
                    Log.i(TAG, "перезапуск ядра: после смены сети канал не отвечает");
                    requestStart();
                }
            });
        });
    };

    private void unwatchNetwork() {
        if (screenOn != null) {
            try { unregisterReceiver(screenOn); } catch (Exception ignored) { }
            screenOn = null;
        }
        main.removeCallbacks(refreshNetwork);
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
        if (new Prefs(this).killSwitch() && tun != null) {
            liveCore = null;
            if (activeService == this) activeService = null;
            main.removeCallbacks(watchdog);
            main.removeCallbacks(updateCheck);
            main.removeCallbacks(netRestart);
            resetHealth(Health.FAILED);
            set(State.ERROR, reason + " Kill Switch блокирует трафик — переподключите или выключите VPN.");
            showNotification("Kill Switch активен · " + reason);
            lifecycle.execute(this::stopCoreProcessOnly);
            return;
        }
        requestStop(State.ERROR, reason);
    }

    private void requestStop(State next, String reason) {
        wanted = false;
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
