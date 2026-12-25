package cc.danya.vpn;

import android.Manifest;
import android.animation.ValueAnimator;
import android.app.Activity;
import android.app.AlertDialog;
import android.app.Dialog;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.res.ColorStateList;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.content.res.Configuration;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RadialGradient;
import android.graphics.RectF;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.net.VpnService;
import android.net.ConnectivityManager;
import android.net.NetworkCapabilities;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.provider.Settings;
import android.text.Editable;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.view.animation.LinearInterpolator;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;
import android.widget.BaseAdapter;
import android.widget.CheckBox;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.PopupMenu;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;
import android.widget.Toast;

import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Date;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

/**
 * Главный экран. Вёрстка кодом, без XML. Дизайн: AMOLED-чёрный или светлый фон с мягкими цветными
 * пятнами и полупрозрачные «стеклянные» карточки. Пятна рисуются один раз — живого размытия нет,
 * поэтому батарея не тратится. Шрифт Manrope (assets/manrope.ttf). Значки — один комплект контурных
 * иконок, нарисованных линиями (класс Ico), без эмодзи.
 */
public final class MainActivity extends Activity {
    private static final int REQ_VPN = 1, REQ_QR = 3, REQ_FILE = 4;
    static final String ACTION_UPDATE = "cc.danya.vpn.UPDATE";

    private Prefs prefs;
    private boolean dark;
    private int cText, cMuted, cDim, cGlass, cGlassBorder, cAccent, cAccentBg, cAccentBorder, cOk, cWarn, cErr, cSheet, cLine;
    private Typeface fRegular, fMedium, fBold, fBlack;

    private Backdrop backdrop;
    private PowerButton power;
    private TextView status, sub, sub2, splitPill, ruAppsSub, statText, updateBanner, checkLine, trafficLine, modeDesc, pingProgress;
    private View ruChip;
    private TextView pingVpnHint;
    private LinearLayout statLine, actions, results, serverBox, modeRow, searchRow;
    private TextView pingBtnText;
    private TextView speedSummary;
    private boolean speedDetailsOpen;
    private Ico pingBtnIco;
    private EditText search;
    private ScrollView scroll;
    private static int scrollY; // положение прокрутки сохраняется при пересоздании экрана
    private static String query = "";
    private static boolean searchOpen;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final Runnable refresh = this::render;
    /** Раз в секунду обновляем только время в сети и трафик — список не трогаем. */
    private final Runnable tick = new Runnable() {
        @Override public void run() { renderTick(); ui.postDelayed(this, 1000); }
    };

    // Результаты замеров (живут, пока открыт процесс)
    private static String lastCheck = "";
    private static int lastCheckKind; // 0 — обычный, 1 — хорошо, 2 — предупреждение, 3 — ошибка
    /** Ход и итог теста скорости («Измерено в 12:51 · HOSTKEY-Мобайл») — отдельно от проверки связи. */
    private static String speedNote = "";
    private static int speedNoteKind;
    private static double speedDown = -1, speedUp = -1;
    private static boolean pinging, speeding, showLinkMetrics;
    private static int pingCount, pingDone;
    private static volatile boolean pingCancelled;
    /** Краткий итог последней проверки задержки — остаётся после её окончания. */
    private static String lastPingResult = "";
    private static boolean pingSawOtherVpn;
    /**
     * Замеры, по которым сортируется список. Во время проверки и сразу после неё порядок не меняется
     * под пальцем: новые результаты видны, а пересортировка — только по нажатию «Упорядочить».
     */
    private static Map<String, Long> sortSnapshot;
    private static boolean routeMore;
    private TextView modeMore;
    private Ico modeMoreIco;
    private View modeMoreWrap;

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        if (getActionBar() != null) getActionBar().hide();
        prefs = new Prefs(this);
        build();
        handleIntent(getIntent());
        if (prefs.link().isEmpty() && importConfirmation == null) offerClipboardImport();
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 2);
    }

    @Override protected void onNewIntent(Intent i) { super.onNewIntent(i); handleIntent(i); fillServers(); render(); }

    /**
     * adb: --es link "vless://…" [--es name "Имя"] — добавить и выбрать; --es add "…" — только добавить;
     * --es sub "https://…" — добавить подписку; --ez checkUpdates true — проверить обновления.
     */
    private void handleIntent(Intent i) {
        if (i == null) return;
        if (ACTION_UPDATE.equals(i.getAction())) { ui.post(this::installUpdate); return; }
        if (Updater.ACTION_INSTALL_STATUS.equals(i.getAction())) {
            int st = i.getIntExtra(android.content.pm.PackageInstaller.EXTRA_STATUS, -999);
            if (st == android.content.pm.PackageInstaller.STATUS_PENDING_USER_ACTION) {
                Intent confirm = i.getParcelableExtra(Intent.EXTRA_INTENT);
                if (confirm != null) startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
            } else if (st != android.content.pm.PackageInstaller.STATUS_SUCCESS) {
                String msg = i.getStringExtra(android.content.pm.PackageInstaller.EXTRA_STATUS_MESSAGE);
                Toast.makeText(this, "Обновление не установлено" + (msg == null ? "" : ": " + msg), Toast.LENGTH_LONG).show();
            }
            return;
        }
        if (i.getBooleanExtra("checkUpdates", false)) Updater.checkAsync(this, true);
        String name = i.getStringExtra("name");
        String link = i.getStringExtra("link");
        String add = i.getStringExtra("add");
        String subscription = i.getStringExtra("sub");
        if (link != null) confirmExternalLink(link, name, true);
        else if (add != null) confirmExternalLink(add, name, false);
        else if (subscription != null) {
            try {
                android.net.Uri uri = android.net.Uri.parse(subscription);
                String host = uri.getHost();
                if (!Subscriptions.looksLikeSub(subscription) || host == null || host.isEmpty()) {
                    throw new IllegalArgumentException();
                }
                confirmImport("Добавить подписку?", host, () -> addSubAsync(subscription));
            } catch (IllegalArgumentException e) {
                Toast.makeText(this, "Некорректная ссылка подписки", Toast.LENGTH_LONG).show();
            }
        }
    }

    private AlertDialog importConfirmation;

    private void confirmExternalLink(String text, String name, boolean select) {
        try {
            XrayConfig.Link link = XrayConfig.Link.parse(text);
            String server = link.host + ":" + link.port;
            String title = select ? "Добавить и выбрать сервер?" : "Добавить сервер?";
            String message = server + "\nАктивный VPN может переподключиться.";
            confirmImport(title, message, () -> saveLink(link.raw, name, select, true));
        } catch (IllegalArgumentException e) {
            Toast.makeText(this, "Некорректная ссылка сервера", Toast.LENGTH_LONG).show();
        }
    }

    private void confirmImport(String title, String message, Runnable apply) {
        if (importConfirmation != null || isFinishing()) return;
        importConfirmation = new AlertDialog.Builder(this)
                .setTitle(title).setMessage(message)
                .setNegativeButton("Отмена", null)
                .setPositiveButton("Подтвердить", (dialog, which) -> apply.run())
                .create();
        importConfirmation.setOnDismissListener(dialog -> importConfirmation = null);
        importConfirmation.show();
    }

    @Override protected void onResume() {
        super.onResume();
        DanyaVpnService.listeners.add(refresh);
        if (backdrop != null) backdrop.setRunning(true);
        if (power != null) power.setVisible(true);
        // Вернулись на экран — можно упорядочить по свежим замерам (это не «под пальцем»)
        if (!pinging && sortSnapshot != null) { sortSnapshot = null; lastPingResult = lastPingResult.replace(" · нажмите, чтобы упорядочить", ""); fillServers(); }
        render();
        ui.post(tick);
        Subscriptions.refreshStaleAsync(this, this::fillServers);
    }

    /** В фоне — никаких обновлений интерфейса и анимаций; VPN при этом работает в своём процессе. */
    @Override protected void onPause() {
        super.onPause();
        DanyaVpnService.listeners.remove(refresh);
        if (backdrop != null) backdrop.setRunning(false);
        if (power != null) power.setVisible(false);
        ui.removeCallbacks(tick);
        if (scroll != null) scrollY = scroll.getScrollY();
    }

    @Override public void onConfigurationChanged(Configuration c) {
        super.onConfigurationChanged(c);
        if (scroll != null) scrollY = scroll.getScrollY();
        build();
    }

    // ==================== Оформление ====================

    private int dp(float v) { return Math.round(v * getResources().getDisplayMetrics().density); }

    private void palette() {
        String t = prefs.theme();
        boolean sysDark = (getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES;
        dark = t.equals("dark") || (t.equals("auto") && sysDark);
        // Оригинальная палитра (тёмный слейт + хвойный/синий/фиолетовый + свежая мята #3DE4AF) в оптике жидкого стекла
        cText = dark ? 0xFFEDF2F7 : 0xFF141923;
        cMuted = dark ? 0xFFA2AEBD : 0xFF5A6575;
        cDim = dark ? 0xFF6F7C8C : 0xFF8892A0;
        cGlass = dark ? 0xC7171E29 : 0xD9FFFFFF;
        cGlassBorder = dark ? 0x29FFFFFF : 0xEBFFFFFF;
        cLine = dark ? 0x1FFFFFFF : 0x1A141923;
        cOk = dark ? 0xFF3DE4AF : 0xFF0F9A6A;
        cWarn = dark ? 0xFFF2B33D : 0xFFB7791F;
        cErr = dark ? 0xFFFF7A7A : 0xFFC53030;
        cAccent = cOk;
        cAccentBg = dark ? 0x243DE4AF : 0x1A0F9A6A;
        cAccentBorder = dark ? 0x703DE4AF : 0x570F9A6A;
        // Нижняя панель почти непрозрачная: главный экран сквозь неё не читается
        cSheet = dark ? 0xFF141A24 : 0xFFF5F7FA;
        if (fRegular == null) {
            fRegular = font(400); fMedium = font(500); fBold = font(600); fBlack = font(700);
        }
    }

    /** Inter с нужной толщиной (вариативный шрифт); если не вышло — системный. */
    private Typeface font(int weight) {
        try {
            return new Typeface.Builder(getAssets(), "inter.ttf")
                    .setFontVariationSettings("'wght' " + weight).build();
        } catch (Throwable e) {
            return Typeface.create("sans-serif", weight >= 600 ? Typeface.BOLD : Typeface.NORMAL);
        }
    }

    private GradientDrawable glass(float radius) {
        int[] cols = dark
                ? new int[]{0xD1222C3B, 0xC7171E29, 0xD6151C27}
                : new int[]{0xE6FFFFFF, 0xB8FFFFFF, 0xD4F4F8FC};
        GradientDrawable g = new GradientDrawable(GradientDrawable.Orientation.TL_BR, cols);
        g.setCornerRadius(dp(radius));
        g.setStroke(dp(1), cGlassBorder);
        return g;
    }

    private GradientDrawable accent(float radius) {
        int[] cols = dark
                ? new int[]{0x2E3DE4AF, 0x1A216C5C}
                : new int[]{0x220F9A6A, 0x140F9A6A};
        GradientDrawable g = new GradientDrawable(GradientDrawable.Orientation.TL_BR, cols);
        g.setCornerRadius(dp(radius));
        g.setStroke(dp(1), cAccentBorder);
        return g;
    }

    private TextView text(String s, float sp, int color, Typeface tf) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        t.setTypeface(tf);
        t.setIncludeFontPadding(false);
        return t;
    }

    /**
     * Текст, где бывают флаги-эмодзи (🇳🇱): глиф эмодзи выше строки Manrope, и без отступов шрифта
     * его верх и низ обрезаются — получаются «обрезанные фрагменты». Здесь отступы шрифта включены.
     */
    private TextView emojiText(String s, float sp, int color, Typeface tf) {
        TextView t = text(s, sp, color, tf);
        t.setIncludeFontPadding(true);
        return t;
    }

    private LinearLayout.LayoutParams lp(int w, int h, int top) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(w, h);
        p.topMargin = dp(top);
        return p;
    }

    private View hgap(int w) { View g = new View(this); g.setLayoutParams(new LinearLayout.LayoutParams(dp(w), 1)); return g; }

    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT, WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;

    // ==================== Экран ====================

    private void build() {
        palette();
        Window w = getWindow();
        w.setStatusBarColor(Color.TRANSPARENT);
        w.setNavigationBarColor(dark ? 0xFF0A0D13 : 0xFFEEF1F6);
        if (Build.VERSION.SDK_INT >= 29) w.setStatusBarContrastEnforced(false);
        if (Build.VERSION.SDK_INT >= 28) {
            WindowManager.LayoutParams wlp = w.getAttributes();
            wlp.layoutInDisplayCutoutMode = Build.VERSION.SDK_INT >= 30
                    ? WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
                    : WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
            w.setAttributes(wlp);
        }
        if (Build.VERSION.SDK_INT >= 30) {
            w.setDecorFitsSystemWindows(false);
            WindowInsetsController ic = w.getInsetsController();
            if (ic != null) {
                int mask = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS
                        | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
                ic.setSystemBarsAppearance(dark ? 0 : mask, mask);
            }
        } else {
            w.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                    | (dark ? 0 : View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR | View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR));
        }

        FrameLayout frame = new FrameLayout(this);
        if (backdrop != null) backdrop.setRunning(false);
        backdrop = new Backdrop(this, dark);
        frame.addView(backdrop);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        int top = 0;
        int id = getResources().getIdentifier("status_bar_height", "dimen", "android");
        if (id > 0) top = getResources().getDimensionPixelSize(id);
        if (Build.VERSION.SDK_INT >= 23 && getWindow().getDecorView().getRootWindowInsets() != null)
            top = Math.max(top, getWindow().getDecorView().getRootWindowInsets().getStableInsetTop());
        root.setPadding(dp(18), top + dp(10), dp(18), dp(24));

        // Заголовок: знак, DanyaVPN, [＋] [настройки]
        LinearLayout bar = new LinearLayout(this);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        bar.addView(new Ico(this, "logo", cAccent, 2.8f), new LinearLayout.LayoutParams(dp(26), dp(26)));
        TextView title = text("DanyaVPN", 24, cText, fBlack);
        title.setLetterSpacing(-0.01f);
        title.setPadding(dp(9), 0, 0, 0);
        bar.addView(title, new LinearLayout.LayoutParams(0, WRAP, 1));
        bar.addView(iconButton("plus", "Добавить сервер", true, v -> addSheet()));
        bar.addView(hgap(8));
        bar.addView(iconButton("gear", "Настройки", true, v -> showSettingsSheet()));
        root.addView(bar);

        // Плашка «Есть обновление»
        updateBanner = text("", 14, cText, fMedium);
        updateBanner.setPadding(dp(16), dp(13), dp(16), dp(13));
        updateBanner.setBackground(accent(18));
        updateBanner.setOnClickListener(v -> installUpdate());
        root.addView(updateBanner, lp(MATCH, WRAP, 12));

        // Панель подключения: кнопка по центру, статус, Split-DNS бейдж, проверки, результаты
        LinearLayout hero = new LinearLayout(this);
        hero.setOrientation(LinearLayout.VERTICAL);
        hero.setGravity(Gravity.CENTER_HORIZONTAL);
        hero.setBackground(glass(24));
        hero.setPadding(dp(16), dp(10), dp(16), dp(14));
        if (power != null) power.setVisible(false);
        power = new PowerButton(this);
        power.setOnClickListener(v -> toggle());
        hero.addView(power, new LinearLayout.LayoutParams(dp(116), dp(116)));
        status = text("", 20, cText, fBold);
        status.setLetterSpacing(-0.02f);
        status.setGravity(Gravity.CENTER);
        hero.addView(status, lp(MATCH, WRAP, 2));
        sub = emojiText("", 13.5f, cMuted, fRegular);
        sub.setGravity(Gravity.CENTER);
        hero.addView(sub, lp(MATCH, WRAP, 3));
        sub2 = emojiText("", 13.5f, cMuted, fRegular);
        sub2.setGravity(Gravity.CENTER);
        hero.addView(sub2, lp(MATCH, WRAP, 0));
        splitPill = text("", 11.5f, cOk, fMedium);
        splitPill.setPadding(dp(11), dp(4), dp(11), dp(4));
        splitPill.setBackground(accent(99));
        splitPill.setGravity(Gravity.CENTER);
        hero.addView(splitPill, lp(WRAP, WRAP, 8));
        // «Связь через VPN проверена» — сразу под статусом, с галочкой в кружке
        statLine = new LinearLayout(this);
        statLine.setGravity(Gravity.CENTER);
        statLine.addView(new Ico(this, "okc", cOk, 2f), new LinearLayout.LayoutParams(dp(18), dp(18)));
        statText = text("", 12.5f, cOk, fBold);
        statText.setPadding(dp(6), 0, 0, 0);
        statLine.addView(statText);
        hero.addView(statLine, lp(MATCH, WRAP, 4));
        actions = new LinearLayout(this);
        hero.addView(actions, lp(MATCH, WRAP, 9));
        results = new LinearLayout(this);
        speedSummary = text("", 13, cMuted, fMedium);
        speedSummary.setGravity(Gravity.CENTER);
        speedSummary.setMinimumHeight(dp(48));
        speedSummary.setOnClickListener(v -> { speedDetailsOpen = !speedDetailsOpen; render(); });
        results.addView(speedSummary, new LinearLayout.LayoutParams(MATCH, WRAP));
        hero.addView(results, lp(MATCH, WRAP, 10));
        checkLine = emojiText("", 12.5f, cMuted, fMedium);
        checkLine.setGravity(Gravity.CENTER);
        hero.addView(checkLine, lp(MATCH, WRAP, 6));
        root.addView(hero, lp(MATCH, WRAP, 12));

        // Маршрут — сразу под подключением, компактно; справа от заголовка чип «Без VPN»
        LinearLayout modeHead = new LinearLayout(this);
        modeHead.setGravity(Gravity.CENTER_VERTICAL);
        modeHead.addView(sectionTitle("Что идёт через VPN"), new LinearLayout.LayoutParams(0, WRAP, 1));
        LinearLayout rc = new LinearLayout(this);
        rc.setGravity(Gravity.CENTER_VERTICAL);
        GradientDrawable chipBg = glass(99);
        chipBg.setStroke(dp(1), cAccentBorder);
        rc.setBackground(chipBg);
        rc.setMinimumHeight(dp(36));
        rc.setPadding(dp(10), dp(6), dp(8), dp(6));
        TextView rcFlag = emojiText("🇷🇺", 14, cText, Typeface.DEFAULT);
        rcFlag.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        rc.addView(rcFlag);
        ruAppsSub = text("", 12.5f, cText, fBold);
        ruAppsSub.setPadding(dp(6), 0, 0, 0);
        rc.addView(ruAppsSub);
        Ico rcChev = new Ico(this, "chevR", cAccent, 2f);
        LinearLayout.LayoutParams rcp = new LinearLayout.LayoutParams(dp(14), dp(14));
        rcp.leftMargin = dp(3);
        rc.addView(rcChev, rcp);
        rc.setOnClickListener(v -> showExcludedApps());
        ruChip = rc;
        modeHead.addView(rc);
        root.addView(modeHead, lp(MATCH, WRAP, 14));

        modeRow = new LinearLayout(this);
        modeRow.setBackground(glass(16));
        modeRow.setPadding(dp(3), dp(3), dp(3), dp(3));
        root.addView(modeRow, lp(MATCH, WRAP, 8));

        LinearLayout modeDescRow = new LinearLayout(this);
        modeDescRow.setGravity(Gravity.CENTER_VERTICAL);
        modeDesc = text("", 12.5f, cMuted, fRegular);
        modeDesc.setPadding(dp(4), 0, dp(4), 0);
        modeDesc.setLineSpacing(0, 1.15f);
        modeDescRow.addView(modeDesc, new LinearLayout.LayoutParams(0, WRAP, 1));
        FrameLayout mw = new FrameLayout(this);
        modeMoreIco = new Ico(this, "info", cMuted, 2f);
        mw.addView(modeMoreIco, new FrameLayout.LayoutParams(dp(18), dp(18), Gravity.CENTER));
        mw.setOnClickListener(v -> { routeMore = !routeMore; render(); });
        modeMoreWrap = mw;
        modeDescRow.addView(mw, new LinearLayout.LayoutParams(dp(36), dp(36)));
        root.addView(modeDescRow, lp(MATCH, WRAP, 6));

        modeMore = text("", 12.5f, cMuted, fRegular);
        modeMore.setPadding(dp(4), dp(4), dp(4), 0);
        modeMore.setLineSpacing(0, 1.15f);
        root.addView(modeMore, lp(MATCH, WRAP, 0));

        // Серверы: заголовок, поиск, проверка задержки
        LinearLayout sh = new LinearLayout(this);
        sh.setGravity(Gravity.CENTER_VERTICAL);
        TextView st = text("Серверы", 18, cText, fBlack);
        sh.addView(st, new LinearLayout.LayoutParams(0, WRAP, 1));
        sh.addView(iconButton("search", "Поиск сервера", false, v -> toggleSearch()));
        sh.addView(hgap(4));
        LinearLayout pb = new LinearLayout(this);
        pb.setGravity(Gravity.CENTER);
        pb.setPadding(dp(12), 0, dp(14), 0);
        pb.setBackground(glass(14));
        pb.setMinimumHeight(dp(44));
        pb.setMinimumWidth(dp(88));
        pingBtnIco = new Ico(this, "gauge", cText, 2f);
        pb.addView(pingBtnIco, new LinearLayout.LayoutParams(dp(18), dp(18)));
        pingBtnText = text("", 13.5f, cText, fBold);
        pingBtnText.setPadding(dp(7), 0, 0, 0);
        pb.addView(pingBtnText);
        pb.setOnClickListener(v -> { if (pinging) { pingCancelled = true; Probe.cancelPing(); } else pingAll(); });
        sh.addView(pb, new LinearLayout.LayoutParams(WRAP, dp(44)));
        root.addView(sh, lp(MATCH, WRAP, 10));
        pingProgress = text("", 12, cAccent, fMedium);
        pingProgress.setPadding(dp(4), dp(2), dp(4), dp(2));
        pingProgress.setOnClickListener(v -> { if (!pinging && sortSnapshot != null) { sortSnapshot = null; lastPingResult = ""; render(); fillServers(); } });
        root.addView(pingProgress, lp(MATCH, WRAP, 2));
        pingVpnHint = text("Проверка может идти через другой VPN", 12, cWarn, fMedium);
        pingVpnHint.setPadding(dp(4), 0, dp(4), dp(2));
        root.addView(pingVpnHint, lp(MATCH, WRAP, 2));

        searchRow = new LinearLayout(this);
        searchRow.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout field = new LinearLayout(this);
        field.setGravity(Gravity.CENTER_VERTICAL);
        field.setBackground(glass(14));
        field.setPadding(dp(12), 0, dp(4), 0);
        field.addView(new Ico(this, "search", cDim, 2f), new LinearLayout.LayoutParams(dp(18), dp(18)));
        search = new EditText(this);
        search.setHint("Название или страна");
        search.setHintTextColor(cDim);
        search.setTextColor(cText);
        search.setTextSize(15);
        search.setTypeface(fMedium);
        search.setBackground(null);
        search.setSingleLine(true);
        search.setPadding(dp(8), 0, dp(4), 0);
        search.setText(query);
        search.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int a, int b, int c) { }
            public void onTextChanged(CharSequence s, int a, int b, int c) { }
            public void afterTextChanged(Editable e) { query = e.toString().trim(); fillServers(); }
        });
        field.addView(search, new LinearLayout.LayoutParams(0, dp(46), 1));
        searchRow.addView(field, new LinearLayout.LayoutParams(0, dp(48), 1));
        searchRow.addView(hgap(8));
        searchRow.addView(chip("sort", "По задержке", prefs.sortByPing(), v -> { prefs.sortByPing(!prefs.sortByPing()); sortSnapshot = null; build(); }));
        root.addView(searchRow, lp(MATCH, WRAP, 8));

        serverBox = new LinearLayout(this);
        serverBox.setOrientation(LinearLayout.VERTICAL);
        root.addView(serverBox, lp(MATCH, WRAP, 10));

        trafficLine = text("", 12.5f, cDim, fRegular);
        trafficLine.setGravity(Gravity.CENTER);
        root.addView(trafficLine, lp(MATCH, WRAP, 20));

        scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.addView(root);
        frame.addView(scroll);
        // Мягкий градиент под статус-бар: полностью прозрачен вверху экрана (scroll=0),
        // плавно проявляется при прокрутке, чтобы карточки не конфликтовали с часами.
        int[] scrimCols = dark
                ? new int[]{0xE00A0D13, 0x730A0D13, 0x000A0D13}
                : new int[]{0xEBEEF1F6, 0x80EEF1F6, 0x00EEF1F6};
        View scrim = new View(this);
        scrim.setBackground(new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM, scrimCols));
        scrim.setAlpha(0f);
        int scrimFade = dp(20);
        FrameLayout.LayoutParams scrimLp = new FrameLayout.LayoutParams(MATCH, top > 0 ? top + scrimFade : 0, Gravity.TOP);
        frame.addView(scrim, scrimLp);
        // Отступ сверху применяется в одном месте — к корневому столбцу. Считается по факту: на одних телефонах
        // окно рисуется под строкой состояния, на других (например, vivo) начинается уже под ней — тогда
        // перекрытия нет и подложка не нужна. Иначе получалась двойная чёрная полоса.
        final int[] sbH = {top, 0}; // [строка состояния сверху, панель навигации снизу]
        Runnable fit = () -> {
            int[] loc = new int[2];
            frame.getLocationOnScreen(loc);
            int overlap = Math.max(0, sbH[0] - loc[1]); // сколько окна заходит под строку состояния
            int wantH = overlap > 0 ? overlap + scrimFade : 0;
            if (scrimLp.height != wantH) { scrimLp.height = wantH; scrim.setLayoutParams(scrimLp); }
            if (root.getPaddingTop() != overlap + dp(10) || root.getPaddingBottom() != dp(24) + sbH[1])
                root.setPadding(dp(18), overlap + dp(10), dp(18), dp(24) + sbH[1]);        };
        final float fadeDist = Math.max(1f, dp(24));
        Runnable syncScrim = () -> scrim.setAlpha(Math.min(1f, Math.max(0f, scroll.getScrollY() / fadeDist)));
        scroll.setOnScrollChangeListener((v, sx, sy, osx, osy) -> syncScrim.run());
        // Реальная высота строки состояния из ресурсов системы (vivo, например, сообщает в отступах 313 px
        // при настоящих 132 px — получалась широкая чёрная полоса).
        int resId = getResources().getIdentifier("status_bar_height", "dimen", "android");
        final int sbRes = resId > 0 ? getResources().getDimensionPixelSize(resId) : 0;
        frame.setOnApplyWindowInsetsListener((v, in) -> {
            int t = Build.VERSION.SDK_INT >= 30
                    ? in.getInsets(android.view.WindowInsets.Type.statusBars()).top
                    : in.getSystemWindowInsetTop();
            int cut = Build.VERSION.SDK_INT >= 28 && in.getDisplayCutout() != null ? in.getDisplayCutout().getSafeInsetTop() : 0;
            int real = Math.max(sbRes, cut); // строка состояния не ниже выреза камеры
            if (real > 0 && t > real) t = real;
            sbH[0] = t;
            sbH[1] = Build.VERSION.SDK_INT >= 30 ? in.getInsets(android.view.WindowInsets.Type.navigationBars()).bottom : in.getSystemWindowInsetBottom();
            v.post(fit);
            return in;
        });
        frame.addOnLayoutChangeListener((v, l, t2, r, b2, ol, ot, or, ob) -> v.post(fit));
        setContentView(frame);
        searchRow.setVisibility(searchOpen ? View.VISIBLE : View.GONE);
        fillServers();
        render();
        scroll.post(() -> { scroll.scrollTo(0, scrollY); syncScrim.run(); });
    }

    /** Кнопка-значок. Видимая часть 44 dp, поле нажатия — не меньше 48 dp. */
    private View iconButton(String icon, String desc, boolean framed, View.OnClickListener l) {
        FrameLayout f = new FrameLayout(this);
        f.setMinimumWidth(dp(48));
        f.setMinimumHeight(dp(48));
        Ico ic = new Ico(this, icon, cText, 2f);
        FrameLayout.LayoutParams ip = new FrameLayout.LayoutParams(dp(44), dp(44), Gravity.CENTER);
        if (framed) ic.setBackground(glass(14));
        ic.setPadding(dp(12), dp(12), dp(12), dp(12));
        f.addView(ic, ip);
        f.setContentDescription(desc);
        f.setOnClickListener(l);
        f.setLayoutParams(new LinearLayout.LayoutParams(dp(48), dp(48)));
        return f;
    }

    private View chip(String icon, String label, boolean on, View.OnClickListener l) {
        LinearLayout c = new LinearLayout(this);
        c.setGravity(Gravity.CENTER);
        c.setPadding(dp(12), 0, dp(14), 0);
        c.setBackground(on ? accent(14) : glass(14));
        c.addView(new Ico(this, icon, on ? cAccent : cText, 2f), new LinearLayout.LayoutParams(dp(17), dp(17)));
        TextView t = text(label, 13.5f, on ? cAccent : cText, fBold);
        t.setPadding(dp(6), 0, 0, 0);
        c.addView(t);
        c.setContentDescription(label + (on ? ", включено" : ", выключено"));
        c.setOnClickListener(l);
        c.setLayoutParams(new LinearLayout.LayoutParams(WRAP, dp(48)));
        return c;
    }

    private TextView sectionTitle(String s) {
        TextView t = text(s, 15, cText, fBold);
        t.setPadding(dp(4), 0, dp(4), 0);
        return t;
    }

    /** Кнопка с контурным значком и подписью. */
    private LinearLayout pill(String icon, String s, View.OnClickListener l) {
        LinearLayout p = new LinearLayout(this);
        p.setGravity(Gravity.CENTER);
        p.setPadding(dp(6), dp(12), dp(6), dp(12));
        p.setMinimumHeight(dp(48));
        p.setBackground(glass(16));
        p.addView(new Ico(this, icon, cText, 2f), new LinearLayout.LayoutParams(dp(18), dp(18)));
        TextView t = text(s, 14, cText, fBold);
        t.setPadding(dp(6), 0, 0, 0);
        t.setMaxLines(2);
        t.setGravity(Gravity.CENTER);
        p.addView(t);
        p.setOnClickListener(l);
        return p;
    }

    private void toggleSearch() {
        searchOpen = !searchOpen;
        searchRow.setVisibility(searchOpen ? View.VISIBLE : View.GONE);
        InputMethodManager im = getSystemService(InputMethodManager.class);
        if (searchOpen) {
            search.requestFocus();
            im.showSoftInput(search, InputMethodManager.SHOW_IMPLICIT);
        } else {
            im.hideSoftInputFromWindow(search.getWindowToken(), 0);
            if (!query.isEmpty()) { query = ""; search.setText(""); }
        }
    }

    @Override public void onBackPressed() {
        if (searchOpen) { toggleSearch(); return; }
        super.onBackPressed();
    }

    // ==================== Состояние ====================

    private void render() {
        if (power == null) return;
        DanyaVpnService.State st = DanyaVpnService.state;
        boolean on = st == DanyaVpnService.State.ON, wait = st == DanyaVpnService.State.CONNECTING;
        power.syncAnimation();
        power.invalidate();
        power.setContentDescription(on ? "Выключить VPN" : wait ? "Отменить подключение" : "Включить VPN");
        if (splitPill != null) {
            boolean split = !"full".equals(prefs.mode());
            splitPill.setVisibility(on ? View.VISIBLE : View.GONE);
            splitPill.setText(split ? "● Split-DNS · РФ напрямую" : "● Весь трафик и DNS в VPN");
        }
        if (ruAppsSub != null) {
            int exCount = prefs.excludedApps().size();
            ruAppsSub.setText(exCount == 0 ? "Без VPN" : "Без VPN · " + exCount);
            if (ruChip != null) ruChip.setContentDescription(exCount == 0
                    ? "Приложения без VPN: выбрать приложения для обхода"
                    : "Приложения без VPN: " + plural(exCount, "приложение", "приложения", "приложений") + " напрямую");
        }
        switch (st) {
            case ON: status.setText(DanyaVpnService.healthTitle()); break;
            case CONNECTING: status.setText("Подключаемся…"); break;
            case ERROR: status.setText("Не подключено"); break;
            default: status.setText("Отключено");
        }
        status.setTextColor(on && DanyaVpnService.health == DanyaVpnService.Health.FAILED ? cErr : cText);
        renderTick();
        // Выключено: инструкция и выбранный сервер — разными строками (при Авто — показываем Топ-3)
        boolean showAutoSub = !on && !wait && st != DanyaVpnService.State.ERROR && prefs.isAuto();
        String name = prefs.selectedName();
        boolean showSel = !on && !wait && st != DanyaVpnService.State.ERROR && !prefs.link().isEmpty();
        if (showAutoSub) {
            sub2.setText(autoReserveSummary("Авто: "));
        } else {
            sub2.setText(showSel ? "Выбран: " + name : "");
        }
        sub2.setVisibility(showSel || showAutoSub ? View.VISIBLE : View.GONE);

        // Кнопки — только при включённом VPN: проверка связи и скорость
        String key = on ? "on" : "off";
        if (!key.equals(actions.getTag())) {
            actions.setTag(key);
            actions.removeAllViews();
            if (on) {
                View a = pill("link", "Проверить связь", v -> runCheck()), b = pill("gauge", "Скорость", v -> runSpeed());
                actions.addView(a, new LinearLayout.LayoutParams(0, WRAP, 1));
                actions.addView(hgap(8));
                actions.addView(b, new LinearLayout.LayoutParams(0, WRAP, 1));
                // После разметки выравниваем высоту: если текст перенёсся, вторая кнопка становится такой же
                actions.addOnLayoutChangeListener((v, l, t, r, bt, ol, ot, or, ob) -> {
                    int hh = Math.max(a.getHeight(), b.getHeight());
                    if (hh > 0 && (a.getMinimumHeight() != hh || b.getMinimumHeight() != hh) && a.getHeight() != b.getHeight()) {
                        a.setMinimumHeight(hh); b.setMinimumHeight(hh);
                        actions.post(actions::requestLayout);
                    }
                });
            }
        }
        actions.setVisibility(on ? View.VISIBLE : View.GONE);
        if (!on) showLinkMetrics = false;

        boolean hasSpeed = on && !speeding && (speedDown >= 0 || speedUp >= 0);
        long checkMs = DanyaVpnService.checkMs;
        results.setVisibility(hasSpeed ? View.VISIBLE : View.GONE);
        if (hasSpeed) {
            String down = speedDown >= 0 ? String.format(Locale.US, "%.0f", speedDown) : "—";
            String up = speedUp >= 0 ? String.format(Locale.US, "%.0f", speedUp) : "—";
            speedSummary.setText("Скорость ↓ " + down + " · ↑ " + up + NB + "Мбит/с  " + (speedDetailsOpen ? "▴" : "▾"));
            speedSummary.setContentDescription("Загрузка " + down + ", отдача " + up + " Мбит/с. " +
                    (speedDetailsOpen ? "Скрыть подробности" : "Показать подробности"));
        }
        // Итог проверки: успех — под статусом; ход измерений, время замера и ошибки — под показателями
        boolean good = on && DanyaVpnService.health == DanyaVpnService.Health.OK;
        String testedAt = on && DanyaVpnService.checkedAt > 0
                ? new SimpleDateFormat("HH:mm", Locale.US).format(new Date(DanyaVpnService.checkedAt)) : "";
        String ping = showLinkMetrics && checkMs > 0 ? " · " + checkMs + NB + "мс" : "";
        statText.setText(good ? (ping.isEmpty() ? "Связь проверена в " + testedAt : "Отклик через VPN" + ping + " · " + testedAt) : "");
        // Пока подключено, место под строку проверки держим всегда — кнопки под пальцем не сдвигаются
        statLine.setVisibility(good ? View.VISIBLE : on ? View.INVISIBLE : View.GONE);
        // Под показателями: ход/ошибка проверки связи, иначе — ход или время замера скорости (проверка связи его не стирает)
        boolean failed = on && DanyaVpnService.health == DanyaVpnService.Health.FAILED;
        String diagnostic = failed ? DanyaVpnService.healthDetail + " · " + testedAt : "";
        boolean showSpeedNote = on && (speeding || speedNoteKind == 3 || (hasSpeed && speedDetailsOpen));
        String note = !lastCheck.isEmpty() ? lastCheck : !diagnostic.isEmpty() ? diagnostic : showSpeedNote ? speedNote : "";
        checkLine.setText(note);
        checkLine.setTextColor((!lastCheck.isEmpty() ? lastCheckKind == 3 : failed || speedNoteKind == 3) ? cErr : cMuted);
        checkLine.setVisibility(note.isEmpty() ? View.GONE : View.VISIBLE);

        // Маршрут: сегменты и пояснение под выбранным
        if (modeRow.getChildCount() == 0) {
            for (int i = 0; i < 3; i++) {
                final String k = Prefs.MODES[i][0];
                TextView c = text(i == 0 ? "Только ИИ" : i == 1 ? "Кроме РФ" : "Всё", 14, cText, fBold);
                c.setGravity(Gravity.CENTER);
                c.setMaxLines(2);
                c.setPadding(dp(4), dp(12), dp(4), dp(12));
                c.setMinHeight(dp(44));
                c.setOnClickListener(v -> setMode(k));
                LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, MATCH, 1);
                if (i > 0) p.leftMargin = dp(3);
                modeRow.addView(c, p);
            }
        }
        for (int i = 0; i < 3; i++) {
            boolean sel = Prefs.MODES[i][0].equals(prefs.mode());
            TextView c = (TextView) modeRow.getChildAt(i);
            c.setBackground(sel ? accent(13) : null);
            c.setTextColor(sel ? cAccent : cMuted);
            c.setSelected(sel);
        }
        modeDesc.setText(routeText(prefs.mode()));
        if (modeMoreIco != null) modeMoreIco.setColor(routeMore ? cAccent : cMuted);
        if (modeMoreWrap != null) modeMoreWrap.setContentDescription(routeMore ? "Скрыть подробности режима" : "Подробнее о режиме");
        modeMore.setText(routeMore ? routeDetails(prefs.mode()) : "");
        modeMore.setVisibility(routeMore ? View.VISIBLE : View.GONE);

        pingBtnText.setText(pinging ? "Стоп" : "Пинг");
        ((View) pingBtnText.getParent()).setContentDescription(pinging ? "Остановить проверку задержки" : "Проверить задержку серверов");
        pingBtnIco.set(pinging ? "x" : "gauge");
        String pp = pinging ? pingProgressText(pingDone, pingCount) : lastPingResult;
        pingProgress.setText(pp);
        pingProgress.setTextColor(pinging ? cAccent : cMuted);
        pingProgress.setVisibility(pp.isEmpty() ? View.GONE : View.VISIBLE);
        pingVpnHint.setVisibility(pingSawOtherVpn && !pp.isEmpty() ? View.VISIBLE : View.GONE);

        // Обновление
        String pend = prefs.pendingUpdate();
        if (!pend.isEmpty() && pend.equals(myVersion())) {
            prefs.pendingUpdate("");
            new java.io.File(getCacheDir(), "update.apk").delete();
            pend = "";
        }
        updateBanner.setVisibility(pend.isEmpty() ? View.GONE : View.VISIBLE);
        updateBanner.setText("Есть обновление " + pend + " — нажмите, чтобы установить");
        String ur = Updater.takeResult();
        if (ur != null) {
            showCheck(ur, ur.startsWith("Не удалось") || ur.startsWith("Обновления проверяются") ? 3 : 0);
        }
        // Метка «Подключён» зависит от состояния VPN — перерисовываем список при его смене
        if (!key.equals(serverBox.getTag())) { serverBox.setTag(key); fillServers(); }
    }

    /** Лёгкое обновление раз в секунду: строка «сервер · в сети» и трафик. */
    private void renderTick() {
        if (sub == null) return;
        DanyaVpnService.State st = DanyaVpnService.state;
        boolean on = st == DanyaVpnService.State.ON;
        if (st == DanyaVpnService.State.ERROR) {
            sub.setTextColor(cErr);
            sub.setText(DanyaVpnService.message);
        } else if (on) {
            sub.setTextColor(cMuted);
            long s = (System.currentTimeMillis() - DanyaVpnService.since) / 1000;
            String up = s >= 3600 ? String.format(Locale.US, "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String.format(Locale.US, "%02d:%02d", s / 60, s % 60);
            String srv = DanyaVpnService.autoConnected
                    ? "Авто · Быстрейший"
                    : DanyaVpnService.serverHost;
            sub.setText((srv == null || srv.isEmpty() ? "" : srv + " · ") + "в сети " + up);
            if (DanyaVpnService.autoConnected && !DanyaVpnService.activeAutoNames.isEmpty()) {
                sub2.setText(autoReserveSummary("Резерв Топ-3: "));
                sub2.setVisibility(View.VISIBLE);
            }
        } else if (st == DanyaVpnService.State.CONNECTING) {
            sub.setTextColor(cMuted);
            sub.setText(prefs.selectedName());
        } else {
            sub.setTextColor(cMuted);
            sub.setText(prefs.link().isEmpty() ? "Нет сервера — нажмите ＋ вверху" : "Нажмите, чтобы включить VPN");
        }
        long month = prefs.monthBytes() + DanyaVpnService.unsavedBytes();
        trafficLine.setText("Трафик за месяц: " + size(month) + (on ? "  ·  сеанс: " + size(DanyaVpnService.sessionBytes()) : ""));
    }

    /** Короткое пояснение к маршруту. */
    private static String routeText(String mode) {
        switch (mode) {
            case "ai": return "ИИ-сервисы и заблокированное — через VPN. Остальное — напрямую.";
            case "full": return "Весь интернет — через VPN.";
            default: return "Российские сайты — напрямую. Остальные — через VPN.";
        }
    }

    /** Подробности — по фактическим правилам профилей (generated/happ-mode-*.json), без лишних обещаний. */
    private static String routeDetails(String mode) {
        switch (mode) {
            case "ai": return "Через VPN: ChatGPT, Claude, Gemini и другие ИИ-сервисы, Telegram, Instagram и Facebook, X, Discord, "
                    + "LinkedIn, Signal и часть заблокированных сайтов — по списку доменов. Всё остальное — напрямую. "
                    + "Сайт, которого нет в списке, пойдёт напрямую, даже если он заблокирован.";
            case "full": return "Через VPN идёт всё, включая российские сайты. Напрямую — только домашняя сеть и адрес самого сервера.";
            default: return "Напрямую идут сайты в зонах .ru, .su, .рф и российские сервисы (банки, Госуслуги, MAX, Яндекс, VK, Ozon, Wildberries, Avito, 2GIS) с локальным Split-DNS через Яндекс DoH. ИИ и остальной мир — через VPN и 1.1.1.1.";
        }
    }

    /** Неразрывный пробел: число и единица всегда вместе («57 мс», «2,9 ТБ»). */
    static final String NB = " ";

    /** Показатель как на ПК: значок над значением, единица тем же шрифтом. */
    private LinearLayout stat(String icon, String value, String desc) {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setGravity(Gravity.CENTER_HORIZONTAL);
        l.addView(new Ico(this, icon, cAccent, 2f), new LinearLayout.LayoutParams(dp(20), dp(20)));
        TextView v = emojiText(value, 16, cText, fBlack);
        v.setGravity(Gravity.CENTER);
        // Одна строка без обрезки: если «137 Мбит/с» не помещается (крупный системный шрифт) — шрифт чуть уменьшается
        v.setSingleLine(true);
        v.setAutoSizeTextTypeUniformWithConfiguration(11, 16, 1, android.util.TypedValue.COMPLEX_UNIT_SP);
        l.addView(v, lp(MATCH, WRAP, 6));
        l.setContentDescription(desc + ": " + value);
        l.setLayoutParams(new LinearLayout.LayoutParams(0, WRAP, 1));
        return l;
    }

    /** Короткий вертикальный разделитель между показателями. */
    private View vline() {
        View v = new View(this);
        v.setBackgroundColor(cLine);
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(Math.max(1, dp(0.8f)), dp(34));
        p.gravity = Gravity.CENTER_VERTICAL;
        v.setLayoutParams(p);
        return v;
    }

    private int msColor(long ms) { return ms < 0 ? cErr : ms < 300 ? cOk : ms < 800 ? cWarn : cErr; }

    static String size(long b) {
        if (b >= 1L << 40) return String.format("%.1f ТБ", b / (double) (1L << 40));
        if (b >= 1L << 30) return String.format("%.1f ГБ", b / (double) (1L << 30));
        if (b >= 1L << 20) return String.format("%d МБ", b >> 20);
        if (b >= 1L << 10) return String.format("%d КБ", b >> 10);
        return b + " Б";
    }

    private void showCheck(String s, int kind) {
        lastCheck = s;
        lastCheckKind = kind;
        render();
    }

    // ==================== Серверы ====================

    /** Флаг в начале названия (🇳🇱) отдельно, остальное — имя. */
    private static String[] splitFlag(String name) {
        String n = name == null ? "" : name.trim();
        if (n.length() >= 4 && Character.isSurrogate(n.charAt(0))) {
            int c1 = n.codePointAt(0), c2 = n.codePointAt(2);
            if (c1 >= 0x1F1E6 && c1 <= 0x1F1FF && c2 >= 0x1F1E6 && c2 <= 0x1F1FF)
                return new String[]{n.substring(0, 4), n.substring(4).trim()};
        }
        return new String[]{"🌐", n};
    }

    /** Код страны по флагу: 🇳🇱 → NL. */
    private static String flagCode(String flag) {
        if (flag == null || flag.length() < 4 || !Character.isSurrogate(flag.charAt(0))) return "";
        int a = flag.codePointAt(0) - 0x1F1E6, b = flag.codePointAt(2) - 0x1F1E6;
        if (a < 0 || a > 25 || b < 0 || b > 25) return "";
        return "" + (char) ('A' + a) + (char) ('A' + b);
    }

    private static final String[] COUNTRIES = {
            "NL Нидерланды Голландия Netherlands", "DE Германия Germany", "FI Финляндия Finland", "SE Швеция Sweden",
            "FR Франция France", "GB Великобритания Англия United Kingdom", "US США Америка United States", "IE Ирландия Ireland",
            "PL Польша Poland", "TR Турция Turkey", "KZ Казахстан Kazakhstan", "LV Латвия Latvia", "LT Литва Lithuania",
            "EE Эстония Estonia", "AT Австрия Austria", "CH Швейцария Switzerland", "IT Италия Italy", "ES Испания Spain",
            "JP Япония Japan", "SG Сингапур Singapore", "HK Гонконг Hong Kong", "CA Канада Canada", "AE ОАЭ Эмираты UAE",
            "RU Россия Russia", "CZ Чехия Czechia", "NO Норвегия Norway", "DK Дания Denmark", "BE Бельгия Belgium",
            "RO Румыния Romania", "BG Болгария Bulgaria", "HU Венгрия Hungary", "MD Молдова Moldova", "GE Грузия Georgia",
            "AM Армения Armenia", "RS Сербия Serbia", "PT Португалия Portugal", "IS Исландия Iceland", "KR Корея Korea",
            "IN Индия India", "BR Бразилия Brazil", "AU Австралия Australia", "UA Украина Ukraine", "BY Беларусь Belarus",
            "IL Израиль Israel", "CY Кипр Cyprus", "GR Греция Greece", "LU Люксембург Luxembourg", "AZ Азербайджан Azerbaijan",
            "UZ Узбекистан Uzbekistan", "KG Киргизия Kyrgyzstan", "TW Тайвань Taiwan", "MX Мексика Mexico", "AR Аргентина Argentina",
    };

    private static String country(String code) {
        if (code.isEmpty()) return "";
        for (String c : COUNTRIES) if (c.startsWith(code + " ")) return c;
        return code;
    }

    private String describe(String link) {
        try { return XrayConfig.Link.parse(link).describe(); } catch (Exception e) { return "ссылка испорчена"; }
    }

    private boolean matches(Prefs.Server s, String groupTitle) {
        if (query.isEmpty()) return true;
        String q = query.toLowerCase(Locale.ROOT);
        String[] f = splitFlag(s.name);
        String hay = (s.name + " " + groupTitle + " " + country(flagCode(f[0])) + " " + describe(s.link)).toLowerCase(Locale.ROOT);
        return hay.contains(q);
    }

    /** Порядок строк в группе: избранные сверху; по задержке — только если пользователь включил сортировку. */
    private List<Prefs.Server> ordered(List<Prefs.Server> list, Map<String, Long> current, Set<String> favs) {
        List<Prefs.Server> r = new ArrayList<>(list);
        final boolean byPing = prefs.sortByPing();
        final Map<String, Long> pings = sortSnapshot != null ? sortSnapshot : current; // порядок не меняется под пальцем
        Collections.sort(r, (a, b) -> {
            int fa = favs.contains(a.link) ? 0 : 1, fb = favs.contains(b.link) ? 0 : 1;
            if (fa != fb) return fa - fb;
            if (!byPing) return 0;
            return Long.compare(rank(pings.get(a.link)), rank(pings.get(b.link)));
        });
        return r;
    }

    private static long rank(Long ms) { return ms == null ? Long.MAX_VALUE - 1 : ms < 0 ? Long.MAX_VALUE : ms; }

    /** Группы серверов: «DanyaVPN» (наши) и по одной на подписку. Каждая — карточка-спойлер. */
    private void fillServers() {
        if (serverBox == null) return;
        serverBox.removeAllViews();
        Map<String, Long> pings = prefs.pings();
        Set<String> favs = prefs.favorites();
        String cur = prefs.link();
        boolean autoSel = prefs.isAuto();
        boolean subSel = prefs.subSelected();
        boolean searching = !query.isEmpty();
        List<Prefs.Server> own = prefs.servers();
        java.util.Map<String, View> cards = new java.util.HashMap<>(); // id группы → карточка (порядок — groupOrder)
        if (!own.isEmpty()) {
            boolean selHere = !subSel && !autoSel;
            List<Prefs.Server> shown = new ArrayList<>();
            for (Prefs.Server s : ordered(own, pings, favs)) if (matches(s, "DanyaVPN")) shown.add(s);
            if (!searching || !shown.isEmpty()) {
                LinearLayout card = groupCard();
                if (!searching && own.size() == 1 && shown.size() == 1) {
                    Prefs.Server s = shown.get(0);
                    LinearLayout line = new LinearLayout(this);
                    line.setGravity(Gravity.CENTER_VERTICAL);
                    View row = serverRow(s, selHere && s.link.equals(cur), pings.get(s.link), favs.contains(s.link));
                    row.setOnClickListener(v -> selectOwn(0));
                    row.setOnLongClickListener(v -> { serverMenu(v, 0); return true; });
                    line.addView(row, new LinearLayout.LayoutParams(0, WRAP, 1));
                    line.addView(iconButton("dots", "Действия с группой DanyaVPN", false, v -> groupSheet("own")));
                    card.addView(line);
                } else {
                    boolean col = !searching && prefs.collapsed("own");
                    card.addView(groupHeader("own", "DanyaVPN", plural(own.size(), "сервер", "сервера", "серверов"),
                            pingSummary("own", own, pings), col, v -> toggleGroup("own"), v -> groupSheet("own")));
                    if (!col) card.addView(divider());
                    if (!col) for (Prefs.Server s : shown) {
                        final int idx = own.indexOf(s);
                        View row = serverRow(s, selHere && s.link.equals(cur), pings.get(s.link), favs.contains(s.link));
                        row.setOnClickListener(v -> selectOwn(idx));
                        row.setOnLongClickListener(v -> { serverMenu(v, idx); return true; });
                        card.addView(row);
                    }
                }
                cards.put("own", card);
            }
        }
        for (Prefs.Sub sb : prefs.subs()) {
            boolean selHere = false;
            if (subSel && !autoSel) for (Prefs.Server s : sb.servers) if (s.link.equals(cur)) selHere = true;
            // «LiteVPN | Подписка: 6 Месяцев» → заголовок «LiteVPN», остальное — во вторую строку
            String title = sb.name, extra = "";
            int bar = title.indexOf('|');
            if (bar > 0) { extra = title.substring(bar + 1).trim(); title = title.substring(0, bar).trim(); }
            // «51 сервер · до 22.02.2027», ниже отдельной строкой «Осталось 2,9 ТБ»
            StringBuilder subline = new StringBuilder(plural(sb.servers.size(), "сервер", "сервера", "серверов"));
            String left = "";
            if (!sb.info.isEmpty()) {
                for (String p : sb.info.split(" · ")) {
                    p = p.trim();
                    if (!p.isEmpty() && Character.isDigit(p.charAt(0)) && p.endsWith("Б")) left = "Осталось " + p.replace(' ', ' ');
                    else if (!p.isEmpty()) subline.append(" · ").append(p.replaceFirst("^до ", "до "));
                }
            } else if (!extra.isEmpty()) subline.append(" · ").append(extra);
            if (!left.isEmpty()) subline.append('\n').append(left);
            List<Prefs.Server> shown = new ArrayList<>();
            for (Prefs.Server s : ordered(sb.servers, pings, favs)) if (matches(s, title)) shown.add(s);
            if (searching && shown.isEmpty()) continue;
            LinearLayout card = groupCard();
            boolean col = !searching && prefs.collapsed(sb.id);
            card.addView(groupHeader(sb.id, title, subline.toString(), pingSummary(sb.id, sb.servers, pings), col,
                    v -> toggleGroup(sb.id), v -> groupSheet(sb.id)));
            if (!col) card.addView(divider());
            if (!col) for (Prefs.Server s : shown) {
                View row = serverRow(s, selHere && s.link.equals(cur), pings.get(s.link), favs.contains(s.link));
                row.setOnClickListener(v -> selectLink(s.link));
                row.setOnLongClickListener(v -> { subServerMenu(v, s); return true; });
                card.addView(row);
            }
            cards.put(sb.id, card);
        }
        for (String g : prefs.groupOrder()) {
            View c = cards.get(g);
            if (c != null) serverBox.addView(c, lp(MATCH, WRAP, serverBox.getChildCount() == 0 ? 0 : 10));
        }
        if (serverBox.getChildCount() == 0) {
            if (searching) {
                LinearLayout card = groupCard();
                TextView e = text("Ничего не найдено.\nПроверьте написание или очистите поиск.", 14, cMuted, fRegular);
                e.setGravity(Gravity.CENTER);
                e.setPadding(dp(12), dp(18), dp(12), dp(18));
                card.addView(e);
                serverBox.addView(card);
            } else {
                serverBox.addView(onboardingCard());
            }
        }
    }

    private String autoReserveSummary(String prefix) {
        List<Prefs.Server> top = prefs.autoTopCandidates(3);
        Map<String, Long> pings = prefs.pings();
        if (top.isEmpty()) return prefix + "нет узлов";
        StringBuilder sb = new StringBuilder(prefix);
        int start = prefix.startsWith("Резерв") && top.size() > 1 ? 1 : 0;
        for (int i = start; i < top.size(); i++) {
            if (i > start) sb.append(" · ");
            Prefs.Server srv = top.get(i);
            String[] f = splitFlag(srv.name);
            String nm = f[1].isEmpty() ? srv.name : f[1];
            int bar = nm.lastIndexOf('|');
            if (bar > 0) nm = nm.substring(0, bar).trim();
            Long ms = pings.get(srv.link);
            sb.append(f[0]).append(' ').append(nm);
            if (ms != null && ms > 0) sb.append(' ').append(ms).append(NB).append("мс");
        }
        return sb.toString();
    }

    private View autoModeRow(Map<String, Long> pings, boolean sel) {
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(10), dp(11), dp(12), dp(11));
        row.setMinimumHeight(dp(56));
        if (sel) row.setBackground(accent(16));
        Ico ic = new Ico(this, "bolt", cAccent, 2.2f);
        ic.setPadding(dp(6), dp(6), dp(6), dp(6));
        row.addView(ic, new LinearLayout.LayoutParams(dp(34), dp(34)));
        LinearLayout mid = new LinearLayout(this);
        mid.setOrientation(LinearLayout.VERTICAL);
        mid.setPadding(dp(8), 0, dp(6), 0);
        TextView title = text("Авто (быстрейший · Топ-3)", 15, sel ? cAccent : cText, fBold);
        title.setSingleLine(true);
        title.setEllipsize(TextUtils.TruncateAt.END);
        mid.addView(title);
        String subText = autoReserveSummary("");
        TextView desc = text(subText.isEmpty() ? "Гибрид Топ-3 + Xray leastPing" : subText, 12, cMuted, fRegular);
        desc.setMaxLines(2);
        desc.setEllipsize(TextUtils.TruncateAt.END);
        mid.addView(desc, lp(WRAP, WRAP, 3));
        row.addView(mid, new LinearLayout.LayoutParams(0, WRAP, 1));
        boolean connected = DanyaVpnService.state == DanyaVpnService.State.ON && DanyaVpnService.autoConnected;
        if (connected || sel) {
            TextView b = text(connected ? "Подключён" : "Выбрано", 11.5f, cAccent, fBold);
            b.setPadding(dp(9), dp(4), dp(9), dp(4));
            GradientDrawable bg = new GradientDrawable();
            bg.setCornerRadius(dp(99));
            bg.setStroke(dp(1), cAccentBorder);
            b.setBackground(bg);
            row.addView(b);
        }
        row.setOnClickListener(v -> selectAuto());
        return row;
    }

    private View onboardingCard() {
        LinearLayout card = groupCard();
        card.setPadding(dp(16), dp(22), dp(16), dp(18));
        card.setGravity(Gravity.CENTER_HORIZONTAL);
        TextView title = text("Подключите любой VPN за 10 секунд", 17, cText, fBlack);
        title.setGravity(Gravity.CENTER);
        card.addView(title);
        TextView desc = text("Никаких аккаунтов и привязки к чужим серверам. Добавьте ссылку, подписку или файл.", 13, cMuted, fRegular);
        desc.setGravity(Gravity.CENTER);
        desc.setPadding(dp(6), dp(6), dp(6), dp(14));
        card.addView(desc);
        card.addView(option("clip", "Вставить из буфера", "Ссылка на сервер или подписку", v -> importClipboard()));
        card.addView(option("qr", "Сканировать QR-код", "Наведите камеру на код сервера",
                v -> startActivityForResult(new Intent(this, QrActivity.class), REQ_QR)));
        card.addView(option("file", "Импорт файла (YAML / JSON)", "Clash / Mihomo YAML или Xray JSON",
                v -> openImportFile()));
        TextView fmt = text("VLESS · VMess · Trojan · SS · Clash/Mihomo YAML · Xray JSON", 11.5f, cDim, fRegular);
        fmt.setGravity(Gravity.CENTER);
        fmt.setPadding(dp(6), dp(10), dp(6), dp(2));
        card.addView(fmt);
        return card;
    }

    /** «до 22.02.2027 · 2,9 ТБ» → «до 22.02.2027 · осталось 2,9 ТБ» (в подписке это остаток трафика). */
    private static String infoText(String info) {
        StringBuilder r = new StringBuilder();
        for (String p : info.split(" · ")) {
            if (r.length() > 0) r.append(" · ");
            p = p.replace(' ', ' '); // «2,9 ТБ», «до 22.02.2027» не разрываются
            r.append(!p.isEmpty() && Character.isDigit(p.charAt(0)) && p.endsWith("Б") ? "осталось " + p : p.replaceFirst("^до ", "до "));
        }
        return r.toString();
    }

    private View divider() {
        View d = new View(this);
        d.setBackgroundColor(cGlassBorder);
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(MATCH, Math.max(1, dp(0.7f)));
        p.leftMargin = dp(12); p.rightMargin = dp(12); p.bottomMargin = dp(4);
        d.setLayoutParams(p);
        return d;
    }

    private LinearLayout groupCard() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setBackground(glass(22));
        c.setPadding(dp(6), dp(6), dp(6), dp(6));
        return c;
    }

    /**
     * Шапка группы: кружок с буквой, название, короткие сведения, итог проверки, меню, стрелка.
     * Нажатие на шапку раскрывает группу; меню — отдельная кнопка и группу не раскрывает.
     */
    private View groupHeader(String groupId, String title, String subline, String pingInfo, boolean collapsed,
                             View.OnClickListener toggle, View.OnClickListener menu) {
        LinearLayout h = new LinearLayout(this);
        h.setGravity(Gravity.CENTER_VERTICAL);
        h.setPadding(dp(10), dp(8), 0, dp(8));
        String letter = title.isEmpty() ? "•" : title.substring(0, 1).toUpperCase();
        TextView ic = text(letter, 14, cAccent, fBlack);
        ic.setGravity(Gravity.CENTER);
        GradientDrawable av = new GradientDrawable();
        av.setShape(GradientDrawable.OVAL);
        av.setColor(cAccentBg);
        av.setStroke(dp(1), cAccentBorder);
        ic.setBackground(av);
        ic.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        h.addView(ic, new LinearLayout.LayoutParams(dp(34), dp(34)));
        LinearLayout mid = new LinearLayout(this);
        mid.setOrientation(LinearLayout.VERTICAL);
        mid.setPadding(dp(11), 0, dp(4), 0);
        TextView t = text(title, 16, cText, fBlack);
        t.setSingleLine(true);
        t.setEllipsize(TextUtils.TruncateAt.END);
        mid.addView(t);
        // Сведения по строкам: «51 сервер · до 22.02.2027» / «Осталось 2,9 ТБ» / итог проверки
        TextView s = text(subline, 12.5f, cMuted, fMedium);
        s.setMaxLines(4);
        s.setLineSpacing(dp(2), 1f);
        mid.addView(s, lp(WRAP, WRAP, 3));
        boolean busy = pinging && (groupId.equals(pingingGroup) || "all".equals(pingingGroup));
        String pi = busy ? "Проверяю задержку…" : pingInfo;
        if (pi != null) {
            TextView p = text(pi, 12.5f, busy ? cAccent : cMuted, fMedium);
            p.setMaxLines(3);
            p.setEllipsize(TextUtils.TruncateAt.END);
            mid.addView(p, lp(WRAP, WRAP, 2));
        }
        h.addView(mid, new LinearLayout.LayoutParams(0, WRAP, 1));
        View m = iconButton("dots", "Действия с группой " + title, false, menu);
        h.addView(m);
        Ico chev = new Ico(this, collapsed ? "chevR" : "chevD", cMuted, 2.2f);
        chev.setPadding(dp(14), dp(14), dp(14), dp(14));
        chev.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        h.addView(chev, new LinearLayout.LayoutParams(dp(44), dp(48)));
        h.setOnClickListener(toggle);
        h.setContentDescription(title + ", " + subline.replace('\n', ' ') + (pingInfo != null ? ", " + pingInfo : "") + (collapsed ? ", свёрнуто" : ", раскрыто"));
        return h;
    }

    private List<String> linksOf(List<Prefs.Server> l) {
        List<String> r = new ArrayList<>();
        for (Prefs.Server s : l) r.add(s.link);
        return r;
    }

    /** Что проверяется: «Все группы», «DanyaVPN» или название подписки. */
    private String scopeName(String groupId) {
        if (groupId == null || "all".equals(groupId)) return "Все группы";
        if ("own".equals(groupId)) return "DanyaVPN";
        Prefs.Sub s = findSub(groupId);
        return s != null ? subTitle(s) : "Группа";
    }

    private Prefs.Sub findSub(String id) {
        for (Prefs.Sub s : prefs.subs()) if (s.id.equals(id)) return s;
        return null;
    }

    private static String subTitle(Prefs.Sub s) {
        int bar = s.name.indexOf('|');
        return bar > 0 ? s.name.substring(0, bar).trim() : s.name;
    }

    /**
     * Меню группы — нижняя панель, как «Добавить сервер». Состав зависит от типа группы:
     * у «своих» серверов нет обновления и удаления подписки. Удаление отделено и с подтверждением.
     */
    private void groupSheet(String id) {
        boolean own = id.equals("own");
        Prefs.Sub sub = own ? null : findSub(id);
        if (!own && sub == null) return;
        String title = own ? "DanyaVPN" : subTitle(sub);
        long at = Math.max(prefs.pingedAt(id), prefs.pingedAt("all"));
        String checked = at > 0 ? "Задержка проверена " + ago(at) : "Задержку ещё не проверяли";
        Object[] sh = sheet(title, own ? plural(prefs.servers().size(), "сервер", "сервера", "серверов") + " · " + checked
                : "Подписка обновлена " + ago(sub.updated) + "\n" + checked);
        Dialog d = (Dialog) sh[0];
        LinearLayout box = (LinearLayout) sh[1];
        List<String> links = own ? linksOf(prefs.servers()) : linksOf(sub.servers);
        // Если уже идёт общая проверка — пункт недоступен, с объяснением
        boolean busy = pinging;
        box.addView(sheetItem("gauge", "Проверить группу",
                busy ? ("all".equals(pingingGroup) ? "Идёт проверка всех серверов — дождитесь окончания" : "Уже идёт проверка — дождитесь окончания")
                        : "Задержка " + plural(links.size(), "сервера", "серверов", "серверов") + " этой группы",
                false, !busy, v -> { d.dismiss(); ping(links, id); }));
        if (!own) {
            box.addView(sheetItem("refresh", "Обновить подписку", "Загрузить свежий список серверов", false, true, v -> { d.dismiss(); refreshSub(id); }));
            box.addView(sheetItem("edit", "Переименовать", null, false, true, v -> { d.dismiss(); renameSub(id); }));
        }
        List<String> o = prefs.groupOrder();
        int i = o.indexOf(id);
        if (i > 0) box.addView(sheetItem("up", "Поднять выше", null, false, true, v -> { d.dismiss(); prefs.moveGroup(id, -1); fillServers(); }));
        if (i >= 0 && i < o.size() - 1) box.addView(sheetItem("down", "Опустить ниже", null, false, true, v -> { d.dismiss(); prefs.moveGroup(id, 1); fillServers(); }));
        if (!own) {
            View sep = new View(this);
            sep.setBackgroundColor(cLine);
            LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(MATCH, Math.max(1, dp(0.8f)));
            sp.topMargin = dp(12); sp.leftMargin = dp(8); sp.rightMargin = dp(8);
            box.addView(sep, sp);
            box.addView(sheetItem("trash", "Удалить подписку", null, true, true, v -> { d.dismiss(); deleteSub(id, title); }));
        }
        d.show();
    }

    /** Нижняя панель: ручка, заголовок, подпись. Возвращает {Dialog, LinearLayout}. */
    private Object[] sheet(String title, String info) {
        return sheet(title, info, false);
    }

    private Object[] sheet(String title, String info, boolean closeButton) {
        Dialog d = new Dialog(this);
        d.requestWindowFeature(Window.FEATURE_NO_TITLE);
        d.setCanceledOnTouchOutside(true);
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(16), dp(12), dp(16), dp(18));
        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius(dp(28));
        bg.setColor(cSheet);
        bg.setStroke(dp(1), cGlassBorder);
        box.setBackground(bg);
        View handle = new View(this);
        GradientDrawable hd = new GradientDrawable();
        hd.setCornerRadius(dp(3));
        hd.setColor(cDim);
        handle.setBackground(hd);
        LinearLayout.LayoutParams hp = new LinearLayout.LayoutParams(dp(40), dp(5));
        hp.gravity = Gravity.CENTER_HORIZONTAL;
        box.addView(handle, hp);
        TextView heading = text(title, closeButton ? 21 : 20, cText, fBlack);
        if (closeButton) {
            LinearLayout header = new LinearLayout(this);
            header.setGravity(Gravity.CENTER_VERTICAL);
            header.addView(heading, new LinearLayout.LayoutParams(0, WRAP, 1));
            header.addView(iconButton("x", "Закрыть панель", false, v -> d.dismiss()));
            box.addView(header, lp(MATCH, WRAP, 6));
        } else {
            box.addView(heading, lp(WRAP, WRAP, 14));
        }
        if (info != null) box.addView(text(info, 13, cMuted, fRegular), lp(WRAP, WRAP, 5)); // подпись, не пункт
        // Свайп вниз по панели — закрыть
        final float[] y0 = {0};
        box.setOnTouchListener((v, e) -> {
            if (e.getActionMasked() == MotionEvent.ACTION_DOWN) y0[0] = e.getRawY();
            else if (e.getActionMasked() == MotionEvent.ACTION_UP && e.getRawY() - y0[0] > dp(80)) { d.dismiss(); return true; }
            return true;
        });
        ScrollView sv = new ScrollView(this);
        sv.addView(box);
        d.setContentView(sv);
        Window w = d.getWindow();
        if (w != null) {
            w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            w.setGravity(Gravity.BOTTOM);
            w.setLayout(getResources().getDisplayMetrics().widthPixels - dp(20), WRAP);
            w.getAttributes().y = dp(10);
            w.setDimAmount(0.6f);
        }
        return new Object[]{d, box};
    }

    /** Пункт нижней панели: значок, название, пояснение. danger — спокойный красный. */
    private View sheetItem(String icon, String title, String hint, boolean danger, boolean enabled, View.OnClickListener l) {
        LinearLayout o = new LinearLayout(this);
        o.setGravity(Gravity.CENTER_VERTICAL);
        o.setPadding(dp(10), dp(8), dp(10), dp(8));
        o.setMinimumHeight(dp(56));
        int col = danger ? cErr : cText;
        Ico ic = new Ico(this, icon, danger ? cErr : cAccent, 2f);
        ic.setPadding(dp(11), dp(11), dp(11), dp(11));
        GradientDrawable ib = new GradientDrawable();
        ib.setCornerRadius(dp(13));
        ib.setColor(danger ? (cErr & 0x00FFFFFF) | 0x1F000000 : cAccentBg);
        ic.setBackground(ib);
        o.addView(ic, new LinearLayout.LayoutParams(dp(42), dp(42)));
        LinearLayout t = new LinearLayout(this);
        t.setOrientation(LinearLayout.VERTICAL);
        t.setPadding(dp(12), 0, 0, 0);
        t.addView(text(title, 15.5f, col, fBold));
        if (hint != null) t.addView(text(hint, 12.5f, cMuted, fRegular), lp(WRAP, WRAP, 3));
        o.addView(t, new LinearLayout.LayoutParams(0, WRAP, 1));
        o.setContentDescription(title + (hint == null ? "" : ". " + hint));
        if (enabled) o.setOnClickListener(l); else o.setAlpha(0.5f);
        o.setEnabled(enabled);
        o.setLayoutParams(lp(MATCH, WRAP, 6));
        return o;
    }

    private void refreshSub(String id) {
        Toast.makeText(this, "Обновляю…", Toast.LENGTH_SHORT).show();
        new Thread(() -> {
            String r = Subscriptions.refreshOne(this, id, true);
            ui.post(() -> { Toast.makeText(this, r, Toast.LENGTH_LONG).show(); fillServers(); render(); });
        }, "danya-sub").start();
    }

    private void renameSub(String id) {
        Prefs.Sub s = findSub(id);
        if (s == null) return;
        prompt("Название подписки", s.name, "", n -> {
            List<Prefs.Sub> l = prefs.subs();
            for (Prefs.Sub x : l) if (x.id.equals(id)) x.name = n;
            prefs.saveSubs(l);
            fillServers();
        });
    }

    private void deleteSub(String id, String title) {
        new AlertDialog.Builder(this)
                .setTitle("Удалить подписку «" + title + "»?")
                .setMessage("Пропадут все её серверы. Ссылку подписки можно добавить снова.")
                .setPositiveButton("Удалить", (d, w) -> {
                    boolean wasSel = false;
                    List<Prefs.Sub> l = prefs.subs();
                    for (int k = 0; k < l.size(); k++) if (l.get(k).id.equals(id)) {
                        for (Prefs.Server s : l.get(k).servers) if (prefs.subSelected() && s.link.equals(prefs.link())) wasSel = true;
                        l.remove(k);
                        break;
                    }
                    prefs.saveSubs(l);
                    if (wasSel) prefs.selected(0);
                    fillServers();
                    render();
                    if (wasSel) {
                        if (prefs.link().isEmpty()) DanyaVpnService.stop(this);
                        else DanyaVpnService.restartIfRunning(this);
                    }
                })
                .setNegativeButton("Отмена", null)
                .show();
    }

    private void toggleGroup(String g) {
        if (!query.isEmpty()) return; // при поиске группы раскрыты все
        prefs.collapsed(g, !prefs.collapsed(g));
        fillServers();
    }

    static String plural(int n, String one, String few, String many) {
        int m10 = n % 10, m100 = n % 100;
        String w = m10 == 1 && m100 != 11 ? one : m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14) ? few : many;
        return n + " " + w;
    }

    /**
     * Строка сервера: флаг, название, протокол; справа — «Подключён» (только при реальном подключении)
     * и задержка. Неудачный замер помечается отдельно.
     */
    private View serverRow(Prefs.Server s, boolean sel, Long ms, boolean fav) {
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(10), dp(11), dp(12), dp(11));
        row.setMinimumHeight(dp(56));
        if (sel) row.setBackground(accent(16));
        String[] f = splitFlag(s.name);
        TextView flag = emojiText(f[0], 21, cText, Typeface.DEFAULT);
        flag.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        row.addView(flag, new LinearLayout.LayoutParams(dp(36), WRAP));
        LinearLayout mid = new LinearLayout(this);
        mid.setOrientation(LinearLayout.VERTICAL);
        String d = describe(s.link);
        // «Стокгольм #1 | Vless» — протокол и так написан строкой ниже, в названии он лишний
        String nm = f[1];
        int bar = nm.lastIndexOf('|');
        if (bar > 0 && d.toLowerCase().startsWith(nm.substring(bar + 1).trim().toLowerCase())) nm = nm.substring(0, bar).trim();
        if (nm.isEmpty()) nm = "Сервер";
        LinearLayout nl = new LinearLayout(this);
        nl.setGravity(Gravity.CENTER_VERTICAL);
        if (fav) {
            Ico star = new Ico(this, "star", cWarn, 1.8f);
            LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(dp(14), dp(14));
            sp.rightMargin = dp(5);
            nl.addView(star, sp);
        }
        TextView n = text(nm, 15, cText, fBold);
        n.setSingleLine(true);
        n.setEllipsize(TextUtils.TruncateAt.END);
        nl.addView(n, new LinearLayout.LayoutParams(0, WRAP, 1));
        mid.addView(nl);
        mid.addView(text(d, 12, cMuted, fRegular), lp(WRAP, WRAP, 3));
        row.addView(mid, new LinearLayout.LayoutParams(0, WRAP, 1));
        boolean connected = DanyaVpnService.state == DanyaVpnService.State.ON && s.link.equals(DanyaVpnService.serverLink);
        if (connected) {
            TextView b = text("Подключён", 11.5f, cAccent, fBold);
            b.setPadding(dp(9), dp(4), dp(9), dp(4));
            GradientDrawable bg = new GradientDrawable();
            bg.setCornerRadius(dp(99));
            bg.setStroke(dp(1), cAccentBorder);
            b.setBackground(bg);
            LinearLayout.LayoutParams bp = new LinearLayout.LayoutParams(WRAP, WRAP);
            bp.rightMargin = dp(10);
            row.addView(b, bp);
        }
        String msT = ms == null ? "" : ms < 0 ? "Проверка не прошла" : ms + NB + "мс";
        TextView m = text(msT, ms != null && ms < 0 ? 12f : 13.5f,
                ms == null ? cMuted : ms < 0 ? cDim : msColor(ms), fBold);
        row.addView(m);
        row.setContentDescription(nm + ", " + d + (connected ? ", подключён" : sel ? ", выбран" : "") + (msT.isEmpty() ? "" : ", " + msT));
        return row;
    }

    private static String ago(long t) {
        if (t <= 0) return "—";
        long m = (System.currentTimeMillis() - t) / 60000;
        if (m < 1) return "только что";
        if (m < 60) return m + " мин назад";
        if (m < 48 * 60) return m / 60 + " ч назад";
        return m / 1440 + " дн назад";
    }

    private void selectOwn(int i) {
        if (i < 0 || (!prefs.isAuto() && i == prefs.selected() && !prefs.subSelected())) return;
        prefs.selected(i);
        afterSelect();
    }

    private void selectLink(String link) {
        if (!prefs.isAuto() && link.equals(prefs.link()) && prefs.subSelected()) return;
        prefs.selectLink(link);
        afterSelect();
    }

    private void selectAuto() {
        if (prefs.isAuto()) return;
        prefs.selectAuto();
        afterSelect();
    }

    /** Смена сервера: старые результаты замеров относились к прежнему — сбрасываем. */
    private void afterSelect() {
        speedDown = -1; speedUp = -1; lastCheck = ""; speedNote = "";
        if (scroll != null) scrollY = scroll.getScrollY();
        fillServers();
        render();
        DanyaVpnService.restartIfRunning(this);
    }

    private void copyLink(String link) {
        ClipboardManager cm = getSystemService(ClipboardManager.class);
        cm.setPrimaryClip(android.content.ClipData.newPlainText("DanyaVPN", link));
        Toast.makeText(this, "Ссылка скопирована. Не пересылайте её чужим — это как пароль.", Toast.LENGTH_LONG).show();
    }

    private void toggleFav(String link) {
        prefs.favorite(link, !prefs.favorite(link));
        fillServers();
    }

    /** Долгое нажатие на сервер из подписки: избранное и ссылка. */
    private void subServerMenu(View anchor, Prefs.Server s) {
        PopupMenu m = new PopupMenu(this, anchor);
        boolean fav = prefs.favorite(s.link);
        m.getMenu().add(0, 5, 0, fav ? "Убрать из избранного" : "В избранное");
        m.getMenu().add(0, 4, 1, "Скопировать ссылку");
        m.setOnMenuItemClickListener(it -> {
            if (it.getItemId() == 5) { toggleFav(s.link); return true; }
            if (it.getItemId() == 4) { copyLink(s.link); return true; }
            return false;
        });
        m.show();
    }

    private void serverMenu(View anchor, int i) {
        PopupMenu m = new PopupMenu(this, anchor);
        List<Prefs.Server> cur = prefs.servers();
        boolean fav = i < cur.size() && prefs.favorite(cur.get(i).link);
        m.getMenu().add(0, 5, 0, fav ? "Убрать из избранного" : "В избранное");
        m.getMenu().add(0, 1, 1, "Переименовать");
        if (i > 0) m.getMenu().add(0, 2, 2, "Поднять выше");
        m.getMenu().add(0, 4, 3, "Скопировать ссылку");
        m.getMenu().add(0, 3, 4, "Удалить");
        m.setOnMenuItemClickListener(it -> {
            List<Prefs.Server> list = prefs.servers();
            if (i >= list.size()) return false;
            switch (it.getItemId()) {
                case 5: toggleFav(list.get(i).link); return true;
                case 1: renameServer(i); return true;
                case 2: {
                    int sel = prefs.selected();
                    boolean subSel = prefs.subSelected();
                    Prefs.Server s = list.remove(i);
                    list.add(i - 1, s);
                    if (sel == i) sel = i - 1; else if (sel == i - 1) sel = i;
                    String keep = subSel ? prefs.link() : null;
                    prefs.selected(sel);
                    if (keep != null) prefs.selectLink(keep);
                    prefs.saveServers(list);
                    fillServers();
                    return true;
                }
                case 4: copyLink(list.get(i).link); return true;
                case 3: {
                    String name = list.get(i).name;
                    new AlertDialog.Builder(this)
                            .setTitle("Удалить «" + name + "»?")
                            .setMessage("Ссылку потом можно добавить снова.")
                            .setPositiveButton("Удалить", (d, w) -> {
                                List<Prefs.Server> l2 = prefs.servers();
                                if (i >= l2.size()) return;
                                boolean wasSel = !prefs.subSelected() && prefs.selected() == i;
                                l2.remove(i);
                                int s2 = prefs.selected();
                                if (s2 > i || (wasSel && s2 >= l2.size())) s2 = Math.max(0, s2 - 1);
                                String keep = prefs.subSelected() ? prefs.link() : null;
                                prefs.selected(s2);
                                if (keep != null) prefs.selectLink(keep);
                                prefs.saveServers(l2);
                                fillServers();
                                render();
                                if (wasSel) {
                                    if (prefs.link().isEmpty()) DanyaVpnService.stop(this);
                                    else DanyaVpnService.restartIfRunning(this);
                                }
                            })
                            .setNegativeButton("Отмена", null)
                            .show();
                    return true;
                }
            }
            return false;
        });
        m.show();
    }

    private void renameServer(int i) {
        List<Prefs.Server> list = prefs.servers();
        if (i >= list.size()) return;
        prompt("Название сервера", list.get(i).name, "Например: 🇳🇱 HOSTKEY-Мобайл", n -> {
            List<Prefs.Server> l2 = prefs.servers();
            if (i >= l2.size()) return;
            l2.get(i).name = n;
            prefs.saveServers(l2);
            fillServers();
            if (!prefs.subSelected() && i == prefs.selected()) DanyaVpnService.serverHost = n;
        });
    }

    // ==================== Добавление ====================

    /** Нижняя панель «Добавить сервер»: QR, буфер, подписка. Закрывается кнопкой «Назад», касанием вне и свайпом вниз. */
    private void addSheet() {
        Dialog d = new Dialog(this);
        d.requestWindowFeature(Window.FEATURE_NO_TITLE);
        d.setCanceledOnTouchOutside(true);
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(16), dp(12), dp(16), dp(18));
        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius(dp(28));
        bg.setColor(cSheet);
        bg.setStroke(dp(1), cGlassBorder);
        box.setBackground(bg);
        View handle = new View(this);
        GradientDrawable hd = new GradientDrawable();
        hd.setCornerRadius(dp(3));
        hd.setColor(cDim);
        handle.setBackground(hd);
        LinearLayout.LayoutParams hp = new LinearLayout.LayoutParams(dp(40), dp(5));
        hp.gravity = Gravity.CENTER_HORIZONTAL;
        box.addView(handle, hp);
        box.addView(text("Добавить сервер", 20, cText, fBlack), lp(WRAP, WRAP, 14));
        box.addView(option("qr", "Сканировать QR-код", "Наведите камеру на код сервера", v -> {
            d.dismiss();
            startActivityForResult(new Intent(this, QrActivity.class), REQ_QR);
        }));
        box.addView(option("clip", "Вставить из буфера", "Ссылка на сервер или подписку", v -> {
            d.dismiss();
            importClipboard();
        }));
        box.addView(option("link", "Добавить подписку", "Добавьте ссылку на список серверов", v -> {
            d.dismiss();
            prompt("Ссылка подписки", "", "https://…", this::addSubAsync);
        }));
        box.addView(option("file", "Импорт файла (YAML / JSON)", "Clash / Mihomo YAML или Xray JSON", v -> {
            d.dismiss();
            openImportFile();
        }));
        // Свайп вниз по панели — закрыть
        final float[] y0 = {0};
        box.setOnTouchListener((v, e) -> {
            if (e.getActionMasked() == MotionEvent.ACTION_DOWN) y0[0] = e.getRawY();
            else if (e.getActionMasked() == MotionEvent.ACTION_UP && e.getRawY() - y0[0] > dp(80)) { d.dismiss(); return true; }
            return true;
        });
        d.setContentView(box);
        Window w = d.getWindow();
        if (w != null) {
            w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            w.setGravity(Gravity.BOTTOM);
            w.setLayout(getResources().getDisplayMetrics().widthPixels - dp(20), WRAP);
            w.getAttributes().y = dp(10);
            w.setDimAmount(0.6f);
        }
        d.show();
    }

    private View option(String icon, String title, String hint, View.OnClickListener l) {
        LinearLayout o = new LinearLayout(this);
        o.setGravity(Gravity.CENTER_VERTICAL);
        o.setPadding(dp(12), dp(13), dp(12), dp(13));
        GradientDrawable ob = new GradientDrawable();
        ob.setCornerRadius(dp(18));
        ob.setColor(dark ? 0xFF1E2126 : 0xFFFFFFFF);
        ob.setStroke(dp(1), cGlassBorder);
        o.setBackground(ob);
        Ico ic = new Ico(this, icon, cAccent, 2f);
        ic.setPadding(dp(12), dp(12), dp(12), dp(12));
        ic.setBackground(accent(13));
        o.addView(ic, new LinearLayout.LayoutParams(dp(46), dp(46)));
        LinearLayout t = new LinearLayout(this);
        t.setOrientation(LinearLayout.VERTICAL);
        t.setPadding(dp(12), 0, 0, 0);
        t.addView(text(title, 15.5f, cText, fBold));
        TextView h = text(hint, 13, cMuted, fRegular);
        t.addView(h, lp(WRAP, WRAP, 4));
        o.addView(t, new LinearLayout.LayoutParams(0, WRAP, 1));
        o.setOnClickListener(l);
        o.setContentDescription(title + ". " + hint);
        o.setLayoutParams(lp(MATCH, WRAP, 10));
        return o;
    }

    interface Done { void got(String s); }

    private void prompt(String title, String value, String hint, Done done) {
        EditText e = new EditText(this);
        e.setText(value);
        e.setHint(hint);
        e.setSingleLine(true);
        e.setSelectAllOnFocus(true);
        FrameLayout box = new FrameLayout(this);
        box.setPadding(dp(20), dp(8), dp(20), 0);
        box.addView(e);
        AlertDialog dlg = new AlertDialog.Builder(this)
                .setTitle(title)
                .setView(box)
                .setPositiveButton("Готово", (d, w) -> {
                    String n = e.getText().toString().trim();
                    if (!n.isEmpty()) done.got(n);
                })
                .setNegativeButton("Отмена", null)
                .create();
        // Клавиатура открывается сразу и не перекрывает поле
        if (dlg.getWindow() != null) dlg.getWindow().setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_STATE_VISIBLE
                | android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        dlg.show();
        e.requestFocus();
    }

    private void openImportFile() {
        Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        intent.addCategory(Intent.CATEGORY_OPENABLE);
        intent.setType("*/*");
        try {
            startActivityForResult(intent, REQ_FILE);
        } catch (Exception e) {
            Toast.makeText(this, "Не удалось открыть выбор файла", Toast.LENGTH_LONG).show();
        }
    }

    @Override protected void onActivityResult(int req, int res, Intent data) {
        if (req == REQ_VPN && res == RESULT_OK) DanyaVpnService.start(this);
        else if (req == REQ_VPN) Toast.makeText(this, "Без разрешения VPN не включить", Toast.LENGTH_LONG).show();
        else if (req == REQ_QR && res == RESULT_OK && data != null) addText(data.getStringExtra(QrActivity.EXTRA_TEXT));
        else if (req == REQ_FILE && res == RESULT_OK && data != null && data.getData() != null) {
            Uri uri = data.getData();
            try (java.io.InputStream in = getContentResolver().openInputStream(uri);
                 java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream()) {
                if (in == null) { Toast.makeText(this, "Не удалось открыть файл", Toast.LENGTH_LONG).show(); return; }
                byte[] buf = new byte[8192];
                int total = 0, n;
                final int maxBytes = 512 * 1024;
                while ((n = in.read(buf)) != -1) {
                    total += n;
                    if (total > maxBytes) { Toast.makeText(this, "Файл слишком большой (максимум 512 КБ)", Toast.LENGTH_LONG).show(); return; }
                    out.write(buf, 0, n);
                }
                String text = out.toString(java.nio.charset.StandardCharsets.UTF_8.name());
                if (!addText(text)) Toast.makeText(this, "Файл не содержит поддерживаемых узлов VPN", Toast.LENGTH_LONG).show();
            } catch (Exception e) {
                Toast.makeText(this, "Ошибка чтения файла", Toast.LENGTH_LONG).show();
            }
        }
    }

    private void importClipboard() {
        ClipboardManager cm = getSystemService(ClipboardManager.class);
        CharSequence s = cm.hasPrimaryClip() && cm.getPrimaryClip().getItemCount() > 0 ? cm.getPrimaryClip().getItemAt(0).getText() : null;
        if (s == null || !addText(s.toString()))
            Toast.makeText(this, "В буфере нет ссылки на сервер или подписку", Toast.LENGTH_LONG).show();
    }

    /** Текст из буфера или QR: подписка, одна ссылка или несколько (по строке). */
    private boolean addText(String s) {
        if (s == null) return false;
        s = s.trim();
        if (Subscriptions.looksLikeSub(s)) { addSubAsync(s); return true; }
        List<XrayConfig.Link> links = XrayConfig.Link.parseAll(s);
        if (links.isEmpty()) links = ClashParser.parse(s);
        if (links.isEmpty()) {
            // Иногда в QR/буфере весь список в base64
            try { links = XrayConfig.Link.parseAll(XrayConfig.Link.b64(s)); } catch (Exception ignored) { }
        }
        if (links.isEmpty()) return false;
        boolean first = prefs.link().isEmpty();
        for (int i = 0; i < links.size(); i++) saveLink(links.get(i).raw, null, first && i == 0, links.size() == 1);
        if (links.size() > 1) Toast.makeText(this, "Добавлено серверов: " + links.size(), Toast.LENGTH_SHORT).show();
        return true;
    }

    private void addSubAsync(String url) {
        Toast.makeText(this, "Загружаю подписку…", Toast.LENGTH_SHORT).show();
        new Thread(() -> {
            String r = Subscriptions.add(this, url);
            ui.post(() -> {
                Toast.makeText(this, r, Toast.LENGTH_LONG).show();
                if (prefs.link().isEmpty()) prefs.selected(0);
                fillServers();
                render();
            });
        }, "danya-sub").start();
    }

    private void offerClipboardImport() {
        try {
            ClipboardManager cm = getSystemService(ClipboardManager.class);
            if (cm.hasPrimaryClip() && cm.getPrimaryClip().getItemCount() > 0) {
                CharSequence s = cm.getPrimaryClip().getItemAt(0).getText();
                if (s != null && !XrayConfig.Link.parseAll(s.toString()).isEmpty()) {
                    confirmExternalLink(s.toString(), null, true);
                }
            }
        } catch (Exception ignored) { }
    }

    /** Добавить свой сервер из ссылки; select — сразу выбрать (и переподключить, если VPN включён). */
    private boolean saveLink(String text, String name, boolean select, boolean toast) {
        try {
            XrayConfig.Link l = XrayConfig.Link.parse(text);
            int before = prefs.servers().size();
            int idx = prefs.addServer(l, name);
            boolean added = prefs.servers().size() > before;
            String n = prefs.servers().get(idx).name;
            boolean isCur = !prefs.subSelected() && idx == prefs.selected();
            if (select && !isCur) {
                prefs.selected(idx);
                DanyaVpnService.restartIfRunning(this);
            } else if (isCur && !added) {
                DanyaVpnService.restartIfRunning(this); // ссылку выбранного обновили
            }
            if (toast) Toast.makeText(this, (added ? "Сервер добавлен: " : "Сервер обновлён: ") + n, Toast.LENGTH_SHORT).show();
            fillServers();
            return true;
        } catch (Exception e) {
            return false;
        }
    }

    // ==================== Действия ====================

    private void toggle() {
        DanyaVpnService.State st = DanyaVpnService.state;
        if (st == DanyaVpnService.State.ON || st == DanyaVpnService.State.CONNECTING) {
            DanyaVpnService.stop(this);
            return;
        }
        speedDown = -1; speedUp = -1; lastCheck = ""; speedNote = "";
        Intent ask = VpnService.prepare(this);
        if (ask != null) startActivityForResult(ask, REQ_VPN);
        else DanyaVpnService.start(this);
    }

    private void runCheck() {
        showLinkMetrics = true;
        lastCheck = "";
        DanyaVpnService.checkNow();
    }

    private void speedNote(String s, int kind) { speedNote = s; speedNoteKind = kind; render(); }

    private void runSpeed() {
        if (speeding) return;
        speeding = true;
        speedDetailsOpen = false;
        speedDown = -1; speedUp = -1;
        speedNote("Меряю скорость… (до 20 секунд)", 0);
        new Thread(() -> {
            double[] r = Probe.speed();
            ui.post(() -> {
                speeding = false;
                speedDown = r[0]; speedUp = r[1];
                // Ошибка теста скорости — не отключение VPN
                if (r[0] < 0 && r[1] < 0) speedNote("Скорость измерить не удалось. Подключение при этом не разорвано", 3);
                else speedNote("Измерено в " + new SimpleDateFormat("HH:mm", Locale.US).format(new Date()) + " · " + DanyaVpnService.serverHost, 0);
            });
        }, "danya-speed").start();
    }

    private String pingProgressText(int done, int total) {
        return "Пинг " + done + "/" + total + " · " + scopeName(pingingGroup);
    }

    /** Проверка задержки всех серверов: временное ядро в отдельном процессе. */
    private void pingAll() {
        List<String> links = new ArrayList<>();
        for (Prefs.Server s : prefs.servers()) links.add(s.link);
        for (Prefs.Sub sb : prefs.subs()) for (Prefs.Server s : sb.servers) links.add(s.link);
        ping(links, "all");
    }

    /** Группа, которую сейчас проверяем ("own", id подписки, "all"). */
    private static String pingingGroup;

    /**
     * Итог проверки группы: «Ответили 45/51 · минимум 26 мс». Проверка — пробный запрос через сервер,
     * поэтому «ответили», а не «доступно»; самый быстрый лучшим не называется.
     */
    private String pingSummary(String groupId, List<Prefs.Server> list, Map<String, Long> pings) {
        if (list.size() == 1) return null;
        int known = 0, ok = 0;
        long best = Long.MAX_VALUE;
        for (Prefs.Server s : list) {
            Long v = pings.get(s.link);
            if (v == null) continue;
            known++;
            if (v > 0) { ok++; if (v < best) best = v; }
        }
        if (known == 0) return null;
        // Время проверки — в меню группы, чтобы шапка не росла
        if (ok == 0) return "Проверка не прошла · 0/" + known;
        return "Ответили " + ok + "/" + list.size() + " · минимум" + NB + best + NB + "мс";
    }

    /**
     * Проверка задержки через временное ядро. Порядок строк меняется только после окончания проверки.
     */
    private void ping(List<String> links, String groupId) {
        if (pinging) {
            Toast.makeText(this, "all".equals(pingingGroup) ? "Уже идёт проверка всех серверов — дождитесь её окончания" : "Уже идёт проверка — дождитесь её окончания", Toast.LENGTH_SHORT).show();
            return;
        }
        if (links.isEmpty()) { Toast.makeText(this, "Сначала добавьте сервер", Toast.LENGTH_SHORT).show(); return; }
        pinging = true;
        pingingGroup = groupId;
        pingCount = links.size();
        pingDone = 0;
        pingCancelled = false;
        lastPingResult = "";
        pingSawOtherVpn = otherVpnActiveAtPingStart();
        // Запоминаем текущий порядок: пока идёт проверка и после неё строки не прыгают
        sortSnapshot = new java.util.HashMap<>(prefs.pings());
        if (scroll != null) scrollY = scroll.getScrollY();
        render();
        fillServers();
        Probe.onProgress = (d, t) -> ui.post(() -> {
            if (!pinging) return;
            pingDone = d;
            pingProgress.setText(pingProgressText(d, t)); // только строка прогресса, без перерисовки списка
        });
        new Thread(() -> {
            Map<String, Long> r = Probe.pingAll(this, links);
            Probe.onProgress = null;
            int ok = 0;
            int measured = 0;
            for (String link : links) {
                Long value = r.get(link);
                if (value == null) continue;
                measured++;
                if (value > 0) ok++;
            }
            final int okF = ok;
            final int measuredF = measured;
            final int doneF = pingDone;
            final boolean full = !pingCancelled;
            ui.post(() -> {
                pinging = false;
                long finishedAt = System.currentTimeMillis();
                if (full && measuredF == links.size()) prefs.pingedAt(groupId, finishedAt);
                pingingGroup = null;
                // Итог именно этой операции и с указанием, что проверялось
                // Остановленная проверка ничего не сохраняет — не выдаём старые замеры за её итог
                lastPingResult = full
                        ? PingReport.completed(scopeName(groupId), okF, measuredF, links.size(),
                                android.text.format.DateFormat.getTimeFormat(this).format(new Date(finishedAt)), prefs.sortByPing())
                        : scopeName(groupId) + ": проверка остановлена на " + doneF + " из " + links.size() + ", результаты не сохранены";
                if (!prefs.sortByPing()) sortSnapshot = null;
                if (full && prefs.isAuto() && DanyaVpnService.state == DanyaVpnService.State.ON) {
                    List<String> nextLinks = new ArrayList<>();
                    for (Prefs.Server srv : prefs.autoTopCandidates(3)) nextLinks.add(srv.link);
                    if (!nextLinks.equals(DanyaVpnService.activeAutoLinks)) {
                        DanyaVpnService.restartIfRunning(this);
                    }
                }
                render();
                fillServers();
            });
        }, "danya-pingall").start();
    }

    private boolean otherVpnActiveAtPingStart() {
        if (DanyaVpnService.state != DanyaVpnService.State.OFF) return false;
        ConnectivityManager manager = getSystemService(ConnectivityManager.class);
        if (manager == null) return false;
        android.net.Network active = manager.getActiveNetwork();
        NetworkCapabilities capabilities = active == null ? null : manager.getNetworkCapabilities(active);
        return capabilities != null && capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN);
    }

    private void setMode(String key) {
        if (key.equals(prefs.mode())) return;
        prefs.mode(key);
        render();
        DanyaVpnService.restartIfRunning(this);
    }

    private static final String[] RU_APP_PREFIXES = {
            // Банки, НСПК, СБП, Мир
            "ru.sberbank", "com.idamob.tinkoff", "com.tbank", "ru.alfabank", "ru.vtb24", "ru.vtb",
            "ru.gazprombank", "ru.raiffeisen", "ru.sovcomcard", "ru.psb", "ru.rshb", "com.openbank",
            "ru.mkb", "ru.ozon.bank", "ru.nspk.", "ru.bspb", "ru.pochtabank", "ru.rosbank",
            // Госуслуги, Москва, транспорт, налоги
            "ru.rostel", "ru.mos.", "ru.nalog.", "ru.rzd.", "ru.emias", "ru.gosuslugi",
            // MAX, VK, OK, Mail
            "ru.oneme.app", "com.vkontakte.", "com.vk.", "ru.ok.", "ru.mail.",
            // Яндекс
            "ru.yandex.", "com.yandex.",
            // Маркетплейсы, доставка, объявления
            "ru.ozon.", "com.wildberries.", "com.avito.", "ru.cdek.", "com.octopod.russianpost",
            "ru.lamoda.", "ru.dns.", "ru.mvideo.", "ru.eldorado.", "ru.citilink.",
            "ru.samokat.", "ru.vkusvill.", "ru.pyaterochka.", "ru.magnit.", "ru.instamart.", "ru.sbermarket.",
            // Навигация, телеком, сервисы РФ и Фотоотчёт
            "ru.dublgis.", "ru.mts.", "ru.megafon.", "ru.beeline.", "ru.tele2.", "ru.t2.",
            "ru.rt.", "ru.yota.", "ru.kinopoisk", "ru.ivi.", "ru.more.play", "ru.rutube.",
            "com.zen.", "ru.hh.", "ru.auto.", "ru.cian.", "ru.domclick.", "ru.danya.photo_report"
    };

    private static boolean isRussianApp(String pkg) {
        if (pkg == null) return false;
        String low = pkg.toLowerCase(Locale.ROOT);
        for (String prefix : RU_APP_PREFIXES) {
            if (low.startsWith(prefix)) return true;
        }
        return false;
    }

    private static final class AppEntry {
        final String pkg;
        final String name;
        final String nameLower;
        final String pkgLower;
        final boolean isRu;
        final ResolveInfo info;
        Drawable icon;

        AppEntry(ResolveInfo info, String name) {
            this.info = info;
            this.pkg = info.activityInfo.packageName;
            this.name = name;
            this.nameLower = name.toLowerCase(Locale.ROOT);
            this.pkgLower = pkg.toLowerCase(Locale.ROOT);
            this.isRu = isRussianApp(pkg);
        }
    }

    private static final class AppRowHolder {
        final android.widget.ImageView icon;
        final TextView label;
        final TextView pkgView;
        final CheckBox check;

        AppRowHolder(android.widget.ImageView icon, TextView label, TextView pkgView, CheckBox check) {
            this.icon = icon;
            this.label = label;
            this.pkgView = pkgView;
            this.check = check;
        }
    }

    private void showExcludedApps() {
        PackageManager pm = getPackageManager();
        Intent launcher = new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
        Map<String, ResolveInfo> packages = new java.util.LinkedHashMap<>();
        for (ResolveInfo app : pm.queryIntentActivities(launcher, 0)) {
            String pkg = app.activityInfo.packageName;
            if (!getPackageName().equals(pkg)) packages.putIfAbsent(pkg, app);
        }
        List<AppEntry> apps = new ArrayList<>(packages.size());
        int ruTotalCount = 0;
        for (ResolveInfo ri : packages.values()) {
            AppEntry entry = new AppEntry(ri, ri.loadLabel(pm).toString());
            if (entry.isRu) ruTotalCount++;
            apps.add(entry);
        }
        java.text.Collator names = java.text.Collator.getInstance();
        apps.sort((a, b) -> names.compare(a.name, b.name));
        List<AppEntry> visible = new ArrayList<>(apps);
        Set<String> original = prefs.excludedApps();
        Set<String> selected = new HashSet<>(original);
        final int[] filterMode = {ruTotalCount > 0 ? 0 : 2}; // 0=РФ, 1=Выбранные, 2=Все
        final String[] searchQuery = {""};

        Dialog dialog = new Dialog(this);
        dialog.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout screen = new LinearLayout(this);
        screen.setOrientation(LinearLayout.VERTICAL);
        screen.setPadding(dp(16), dp(12), dp(16), dp(14));
        int screenBg = dark ? 0xFF0A0D13 : cSheet;
        screen.setBackgroundColor(screenBg);

        LinearLayout header = new LinearLayout(this);
        header.setGravity(Gravity.CENTER_VERTICAL);
        TextView back = text("‹", 32, cText, fBold);
        back.setGravity(Gravity.CENTER);
        back.setContentDescription("Назад");
        back.setOnClickListener(v -> dialog.dismiss());
        header.addView(back, new LinearLayout.LayoutParams(dp(48), dp(48)));
        header.addView(text("Приложения без VPN", 20, cText, fBold));
        screen.addView(header, new LinearLayout.LayoutParams(MATCH, WRAP));

        TextView subtitle = text("Выбранные приложения работают напрямую мимо туннеля.", 13.5f, cMuted, fRegular);
        subtitle.setPadding(dp(4), dp(4), dp(4), dp(10));
        screen.addView(subtitle, new LinearLayout.LayoutParams(MATCH, WRAP));

        // 1-тап кнопка для всех установленных российских приложений
        final int ruTotal = ruTotalCount;
        TextView oneTapRu = text(
                ruTotal > 0 ? "Выбрать все российские приложения (" + ruTotal + ")" : "Российские приложения не найдены",
                14, cOk, fBold);
        oneTapRu.setGravity(Gravity.CENTER);
        oneTapRu.setPadding(dp(12), dp(12), dp(12), dp(12));
        oneTapRu.setBackground(accent(14));
        oneTapRu.setEnabled(ruTotal > 0);
        if (ruTotal == 0) oneTapRu.setAlpha(0.5f);
        screen.addView(oneTapRu, new LinearLayout.LayoutParams(MATCH, WRAP));

        // Фильтры: РФ / Выбранные / Все
        LinearLayout chipsRow = new LinearLayout(this);
        chipsRow.setOrientation(LinearLayout.HORIZONTAL);
        TextView chipRu = text("РФ (" + ruTotal + ")", 13, cText, fMedium);
        TextView chipSel = text("Выбранные", 13, cMuted, fMedium);
        TextView chipAll = text("Все (" + apps.size() + ")", 13, cMuted, fMedium);
        TextView[] chips = {chipRu, chipSel, chipAll};
        for (int i = 0; i < chips.length; i++) {
            chips[i].setGravity(Gravity.CENTER);
            chips[i].setPadding(dp(6), dp(9), dp(6), dp(9));
            LinearLayout.LayoutParams cp = new LinearLayout.LayoutParams(0, WRAP, 1);
            if (i > 0) cp.leftMargin = dp(6);
            chipsRow.addView(chips[i], cp);
        }
        screen.addView(chipsRow, lp(MATCH, WRAP, 10));

        EditText searchField = new EditText(this);
        searchField.setSingleLine(true);
        searchField.setHint("Найти приложение");
        searchField.setTextColor(cText);
        searchField.setHintTextColor(cMuted);
        searchField.setTypeface(fRegular);
        searchField.setTextSize(14.5f);
        searchField.setBackground(glass(14));
        searchField.setPadding(dp(14), 0, dp(14), 0);
        screen.addView(searchField, lp(MATCH, dp(46), 10));

        TextView count = text("", 13.5f, cMuted, fMedium);
        ListView list = new ListView(this);
        list.setBackground(glass(16));
        list.setDivider(new ColorDrawable(cLine));
        list.setDividerHeight(dp(1));

        final Runnable[] applyFilterRef = {null};
        Runnable updateCount = () -> {
            int installed = 0;
            for (String pkg : selected) if (packages.containsKey(pkg)) installed++;
            count.setText("Выбрано в обход VPN: " + installed);
            chipSel.setText("Выбранные (" + installed + ")");
            for (int i = 0; i < chips.length; i++) {
                boolean active = filterMode[0] == i;
                chips[i].setBackground(active ? accent(11) : glass(11));
                chips[i].setTextColor(active ? cOk : cMuted);
                chips[i].setTypeface(active ? fBold : fMedium);
            }
        };

        BaseAdapter adapter = new BaseAdapter() {
            @Override public int getCount() { return visible.size(); }
            @Override public AppEntry getItem(int position) { return visible.get(position); }
            @Override public long getItemId(int position) { return position; }
            @Override public boolean isEnabled(int position) { return false; }
            @Override public View getView(int position, View recycled, ViewGroup parent) {
                AppEntry app = getItem(position);
                LinearLayout row;
                AppRowHolder holder;
                if (recycled == null) {
                    row = new LinearLayout(MainActivity.this);
                    row.setGravity(Gravity.CENTER_VERTICAL);
                    row.setPadding(dp(12), dp(6), dp(8), dp(6));
                    row.setMinimumHeight(dp(58));
                    android.widget.ImageView icon = new android.widget.ImageView(MainActivity.this);
                    row.addView(icon, new LinearLayout.LayoutParams(dp(34), dp(34)));
                    LinearLayout txtCol = new LinearLayout(MainActivity.this);
                    txtCol.setOrientation(LinearLayout.VERTICAL);
                    txtCol.setPadding(dp(12), 0, dp(4), 0);
                    TextView label = text("", 15, cText, fMedium);
                    label.setSingleLine(true);
                    label.setEllipsize(TextUtils.TruncateAt.END);
                    txtCol.addView(label);
                    TextView pkgView = text("", 11, cDim, fRegular);
                    pkgView.setSingleLine(true);
                    pkgView.setEllipsize(TextUtils.TruncateAt.END);
                    txtCol.addView(pkgView, lp(MATCH, WRAP, 2));
                    row.addView(txtCol, new LinearLayout.LayoutParams(0, WRAP, 1));
                    CheckBox check = new CheckBox(MainActivity.this);
                    check.setButtonTintList(new ColorStateList(
                            new int[][]{new int[]{android.R.attr.state_checked}, new int[]{}},
                            new int[]{cAccent, cMuted}));
                    row.addView(check, new LinearLayout.LayoutParams(dp(48), dp(48)));
                    holder = new AppRowHolder(icon, label, pkgView, check);
                    row.setTag(holder);
                    row.setOnClickListener(v -> holder.check.toggle());
                } else {
                    row = (LinearLayout) recycled;
                    holder = (AppRowHolder) row.getTag();
                }
                if (app.icon == null) app.icon = app.info.loadIcon(pm);
                holder.icon.setImageDrawable(app.icon);
                holder.label.setText(app.name);
                holder.pkgView.setText(app.isRu ? app.pkg + " · РФ" : app.pkg);
                holder.check.setContentDescription(app.name);
                holder.check.setOnCheckedChangeListener(null);
                holder.check.setChecked(selected.contains(app.pkg));
                holder.check.setOnCheckedChangeListener((button, checked) -> {
                    if (checked) selected.add(app.pkg); else selected.remove(app.pkg);
                    updateCount.run();
                });
                return row;
            }
        };
        list.setAdapter(adapter);

        applyFilterRef[0] = () -> {
            String q = searchQuery[0];
            visible.clear();
            for (AppEntry app : apps) {
                if (!q.isEmpty()) {
                    if (!app.nameLower.contains(q) && !app.pkgLower.contains(q)) continue;
                } else if (filterMode[0] == 0 && !app.isRu) {
                    continue;
                } else if (filterMode[0] == 1 && !selected.contains(app.pkg)) {
                    continue;
                }
                visible.add(app);
            }
            updateCount.run();
            adapter.notifyDataSetChanged();
        };

        for (int i = 0; i < chips.length; i++) {
            final int idx = i;
            chips[i].setOnClickListener(v -> { filterMode[0] = idx; applyFilterRef[0].run(); });
        }
        oneTapRu.setOnClickListener(v -> {
            int added = 0;
            for (AppEntry app : apps) {
                if (app.isRu && selected.add(app.pkg)) added++;
            }
            applyFilterRef[0].run();
            Toast.makeText(this, added > 0
                    ? "Добавлено российских приложений: " + added
                    : "Все российские приложения уже выбраны", Toast.LENGTH_SHORT).show();
        });

        applyFilterRef[0].run();

        FrameLayout resultsView = new FrameLayout(this);
        resultsView.addView(list, new FrameLayout.LayoutParams(MATCH, MATCH));
        TextView empty = text("Приложения не найдены", 14.5f, cMuted, fMedium);
        empty.setGravity(Gravity.CENTER);
        resultsView.addView(empty, new FrameLayout.LayoutParams(MATCH, MATCH));
        list.setEmptyView(empty);
        LinearLayout.LayoutParams resultsParams = new LinearLayout.LayoutParams(MATCH, 0, 1);
        resultsParams.topMargin = dp(10);
        screen.addView(resultsView, resultsParams);
        searchField.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) { }
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) {
                searchQuery[0] = s.toString().trim().toLowerCase(Locale.ROOT);
                applyFilterRef[0].run();
            }
            @Override public void afterTextChanged(Editable s) { }
        });

        count.setPadding(dp(4), dp(10), dp(4), dp(8));
        screen.addView(count, new LinearLayout.LayoutParams(MATCH, WRAP));
        TextView save = text("Сохранить", 15.5f, dark ? 0xFF061510 : Color.WHITE, fBold);
        save.setGravity(Gravity.CENTER);
        GradientDrawable fill = new GradientDrawable();
        fill.setCornerRadius(dp(14));
        fill.setColor(cAccent);
        save.setBackground(fill);
        save.setOnClickListener(v -> {
            if (!selected.equals(original)) {
                prefs.excludedApps(selected);
                render();
                DanyaVpnService.restartIfRunning(this);
            }
            dialog.dismiss();
        });
        screen.addView(save, new LinearLayout.LayoutParams(MATCH, dp(50)));
        screen.setFocusableInTouchMode(true);
        screen.requestFocus();
        dialog.setContentView(screen);
        Window window = dialog.getWindow();
        if (window != null) {
            window.setBackgroundDrawable(new ColorDrawable(screenBg));
            window.setStatusBarColor(screenBg);
            window.setNavigationBarColor(screenBg);
            window.setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_HIDDEN
                    | android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        }
        dialog.show();
        if (window != null) window.setLayout(MATCH, MATCH);
    }

    private void showSettingsSheet() {
        Object[] sh = sheet("Настройки", null, true);
        Dialog dialog = (Dialog) sh[0];
        LinearLayout panel = (LinearLayout) sh[1];

        LinearLayout appearance = settingsSection(panel, "Интерфейс");
        settingsAction(appearance, dialog, "Оформление", themeLabel(prefs.theme()), null, this::showThemeSheet);
        settingsToggle(appearance, "Сортировать по задержке", null, prefs.sortByPing(), checked -> {
            prefs.sortByPing(checked);
            sortSnapshot = null;
            if (scroll != null) scrollY = scroll.getScrollY();
            build();
        });

        LinearLayout vpn = settingsSection(panel, "VPN и система");
        settingsToggle(vpn, "Kill Switch", "Удерживает туннель при сбое ядра, чтобы трафик не ушёл напрямую", prefs.killSwitch(), checked -> {
            prefs.killSwitch(checked);
            Toast.makeText(this, checked ? "Kill Switch включён" : "Kill Switch выключен", Toast.LENGTH_SHORT).show();
        });
        settingsAction(vpn, dialog, "Приложения без VPN", "Выбрать исключения", null, this::showExcludedApps);
        PowerManager power = getSystemService(PowerManager.class);
        String batteryStatus = power.isIgnoringBatteryOptimizations(getPackageName())
                ? "Без ограничений" : "Действуют системные ограничения";
        settingsAction(vpn, dialog, "Батарея", batteryStatus, null, this::batteryWhitelist);
        settingsAction(vpn, dialog, "Постоянный VPN", null, null,
                () -> startActivity(new Intent(Settings.ACTION_VPN_SETTINGS)));

        LinearLayout updates = settingsSection(panel, "Обновления и версия");
        settingsAction(updates, dialog, "Проверить обновления",
                BuildConfig.IS_PERSONAL ? "Приложение и базы с сервера DanyaVPN" : "Через GitHub Releases (SHA-256)",
                null, () -> {
            showCheck("Проверяю обновления…", 0);
            Updater.checkAsync(this, true);
        });
        if (BuildConfig.IS_PERSONAL) {
            settingsRow(updates, "Базы маршрутизации", geoSettingsSummary());
        } else {
            settingsAction(updates, dialog, "Обновить базы сейчас", geoSettingsSummary(), null, this::refreshGeoNow);
        }
        String aboutSub = BuildConfig.IS_PERSONAL
                ? "Ядро Xray " + Updater.myXray() + "\nSplit-DNS · Яндекс DoH 443 ↔ 1.1.1.1\nШрифт Inter (SIL OFL)\nQR: ZXing (Apache 2.0)"
                : "Ядро Xray " + Updater.myXray() + "\nОбновления: GitHub Releases (SHA-256)\nЛицензия: GPLv3\nSplit-DNS · Яндекс DoH 443 ↔ 1.1.1.1\nШрифт Inter (SIL OFL)\nQR: ZXing (Apache 2.0)";
        settingsAction(updates, dialog, "О приложении", null, myVersion(), () ->
                new AlertDialog.Builder(this).setTitle("DanyaVPN " + myVersion())
                        .setMessage(aboutSub)
                        .setPositiveButton("OK", null).show());
        dialog.show();
    }

    private void refreshGeoNow() {
        if (BuildConfig.IS_PERSONAL) return;
        Toast.makeText(this, "Проверяю базы маршрутизации…", Toast.LENGTH_SHORT).show();
        new Thread(() -> {
            try {
                boolean updated = GeoUpdater.update(this);
                ui.post(() -> {
                    Toast.makeText(this, updated ? "Базы маршрутизации обновлены" : "Базы уже актуальны", Toast.LENGTH_LONG).show();
                    if (updated) DanyaVpnService.restartIfRunning(this);
                });
            } catch (Exception e) {
                final String msg = e.getMessage() == null ? e.getClass().getSimpleName() : e.getMessage();
                ui.post(() -> Toast.makeText(this, "Ошибка: " + msg, Toast.LENGTH_LONG).show());
            }
        }, "danya-geo-upd").start();
    }

    private String geoSettingsSummary() {
        String source;
        try {
            GeoStore.Source current = GeoStore.source(new java.io.File(getFilesDir(), "xray"), prefs.geoVersion());
            if (current == GeoStore.Source.RUNETFREEDOM) source = "Runetfreedom (GitHub)";
            else if (current == GeoStore.Source.LOYALSOLDIER) source = "Loyalsoldier (GitHub)";
            else if (current == GeoStore.Source.CUSTOM) source = "Свой URL";
            else if (current == GeoStore.Source.HOSTKEY) source = "С сервера DanyaVPN";
            else source = "Встроенные в приложение";
        } catch (java.io.IOException error) {
            source = "Источник не определён";
        }
        long checkedAt = prefs.lastSuccessfulGeoCheck();
        if (checkedAt == 0) return source + "\nУспешных проверок пока нет";
        Date date = new Date(checkedAt);
        String day = android.text.format.DateFormat.getDateFormat(this).format(date);
        String time = android.text.format.DateFormat.getTimeFormat(this).format(date);
        return source + "\nПроверено " + day + " в " + time;
    }

    private String themeLabel(String theme) {
        switch (theme) {
            case "dark": return "Тёмная";
            case "light": return "Светлая";
            default: return "Как в телефоне";
        }
    }

    private void showThemeSheet() {
        Object[] sh = sheet("Оформление", null, true);
        Dialog dialog = (Dialog) sh[0];
        LinearLayout panel = (LinearLayout) sh[1];
        LinearLayout themes = settingsSection(panel, "Тема");
        for (String theme : new String[]{"auto", "dark", "light"}) {
            settingsAction(themes, dialog, themeLabel(theme), null, theme.equals(prefs.theme()) ? "Выбрано" : null, () -> {
                prefs.theme(theme);
                if (scroll != null) scrollY = scroll.getScrollY();
                build();
                showSettingsSheet();
            });
        }
        dialog.show();
    }

    private LinearLayout settingsSection(LinearLayout panel, String title) {
        TextView heading = text(title, 12.5f, cAccent, fBold);
        if (Build.VERSION.SDK_INT >= 28) heading.setAccessibilityHeading(true);
        panel.addView(heading, lp(MATCH, WRAP, 9));

        LinearLayout group = new LinearLayout(this);
        group.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable background = new GradientDrawable();
        background.setColor(dark ? 0xFF1A222E : Color.WHITE);
        background.setCornerRadius(dp(17));
        background.setStroke(dp(1), cLine);
        group.setBackground(background);
        group.setClipToOutline(true);
        panel.addView(group, lp(MATCH, WRAP, 5));
        return group;
    }

    private LinearLayout settingsRow(LinearLayout group, String title, String hint) {
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(14), dp(7), dp(12), dp(7));
        row.setMinimumHeight(dp(48));
        android.util.TypedValue ripple = new android.util.TypedValue();
        if (getTheme().resolveAttribute(android.R.attr.selectableItemBackground, ripple, true)) {
            row.setForeground(getDrawable(ripple.resourceId));
        }
        LinearLayout labels = new LinearLayout(this);
        labels.setOrientation(LinearLayout.VERTICAL);
        labels.setPadding(0, 0, dp(8), 0);
        labels.addView(text(title, 15, cText, fBold), new LinearLayout.LayoutParams(MATCH, WRAP));
        if (hint != null) labels.addView(text(hint, 12.5f, cMuted, fRegular), lp(MATCH, WRAP, 2));
        row.addView(labels, new LinearLayout.LayoutParams(0, WRAP, 1));
        group.addView(row, new LinearLayout.LayoutParams(MATCH, WRAP));
        return row;
    }

    private void settingsAction(LinearLayout group, Dialog dialog, String title, String hint, String value, Runnable action) {
        LinearLayout row = settingsRow(group, title, hint);
        if (value == null) {
            row.addView(new Ico(this, "chevR", cDim, 1.7f), new LinearLayout.LayoutParams(dp(16), dp(16)));
        } else {
            row.addView(text(value, 12.5f, cMuted, fRegular), new LinearLayout.LayoutParams(WRAP, WRAP));
        }
        row.setOnClickListener(v -> {
            dialog.dismiss();
            action.run();
        });
    }

    private void settingsToggle(LinearLayout group, String title, String hint, boolean enabled,
                                java.util.function.Consumer<Boolean> action) {
        LinearLayout row = settingsRow(group, title, hint);
        Switch toggle = new Switch(this);
        int[][] states = {{android.R.attr.state_checked}, {}};
        toggle.setTrackTintList(new ColorStateList(states, new int[]{cAccent, dark ? 0xFF58646A : 0xFF7C8990}));
        toggle.setThumbTintList(new ColorStateList(states, new int[]{Color.WHITE, dark ? 0xFFC3CCD0 : Color.WHITE}));
        toggle.setShowText(false);
        toggle.setContentDescription(title);
        toggle.setChecked(enabled);
        toggle.setOnCheckedChangeListener((button, checked) -> action.accept(checked));
        row.addView(toggle, new LinearLayout.LayoutParams(WRAP, WRAP));
        row.setOnClickListener(v -> toggle.toggle());
    }

    private String myVersion() {
        try { return getPackageManager().getPackageInfo(getPackageName(), 0).versionName; }
        catch (Exception e) { return ""; }
    }

    private void installUpdate() {
        if (!getPackageManager().canRequestPackageInstalls()) {
            Toast.makeText(this, "Разрешите DanyaVPN устанавливать приложения и нажмите плашку ещё раз", Toast.LENGTH_LONG).show();
            startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName())));
            return;
        }
        try { Updater.install(this); }
        catch (Exception e) { Toast.makeText(this, e.getMessage(), Toast.LENGTH_LONG).show(); }
    }

    private void batteryWhitelist() {
        PowerManager pm = getSystemService(PowerManager.class);
        if (pm.isIgnoringBatteryOptimizations(getPackageName())) {
            Toast.makeText(this, "Уже без ограничений", Toast.LENGTH_SHORT).show();
            return;
        }
        try { startActivity(new Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:" + getPackageName()))); }
        catch (Exception e) { startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)); }
    }

    // ==================== Рисование ====================

    /** Фон «Глубокий изумруд»: мягкий дрейф трёх световых пятен (останавливается в фоне ради батареи). */
    private static final class Backdrop extends View {
        private final boolean dark;
        private final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        private float phase;
        private ValueAnimator anim;

        Backdrop(Context c, boolean dark) {
            super(c);
            this.dark = dark;
            anim = ValueAnimator.ofFloat(0f, (float) (Math.PI * 2));
            anim.setDuration(18000);
            anim.setRepeatCount(ValueAnimator.INFINITE);
            anim.setInterpolator(new LinearInterpolator());
            anim.addUpdateListener(a -> {
                phase = (float) a.getAnimatedValue();
                invalidate();
            });
        }

        void setRunning(boolean run) {
            if (anim == null) return;
            if (run) {
                if (!anim.isStarted()) anim.start();
                else if (anim.isPaused()) anim.resume();
            } else {
                if (anim.isRunning()) anim.pause();
            }
        }

        @Override protected void onAttachedToWindow() { super.onAttachedToWindow(); setRunning(true); }
        @Override protected void onDetachedFromWindow() { super.onDetachedFromWindow(); if (anim != null) anim.cancel(); }

        @Override protected void onDraw(Canvas c) {
            int w = getWidth(), h = getHeight();
            c.drawColor(dark ? 0xFF0A0D13 : 0xFFEEF1F6);
            float dx1 = (float) Math.sin(phase) * w * 0.08f;
            float dy1 = (float) Math.cos(phase) * h * 0.035f;
            float dx2 = (float) Math.cos(phase * 0.85f) * w * 0.07f;
            float dy2 = (float) Math.sin(phase * 0.85f) * h * 0.04f;
            float dx3 = (float) Math.sin(phase * 0.7f + 1.2f) * w * 0.06f;
            float dy3 = (float) Math.cos(phase * 0.7f + 1.2f) * h * 0.03f;
            // Оригинальная триада: хвойно-мятный + полуночный синий + глубокий фиолет
            blob(c, w * 0.08f + dx1, h * 0.18f + dy1, w * 0.78f, dark ? 0x62116C50 : 0x7A7FE0BD);
            blob(c, w * 0.98f + dx2, h * 0.56f + dy2, w * 0.74f, dark ? 0x571B3F8F : 0x759CC0FF);
            blob(c, w * 0.34f + dx3, h * 0.96f + dy3, w * 0.68f, dark ? 0x4A522A84 : 0x66CEB2FC);
        }

        private void blob(Canvas c, float x, float y, float r, int color) {
            p.setShader(new RadialGradient(x, y, r, color, color & 0x00FFFFFF, Shader.TileMode.CLAMP));
            c.drawCircle(x, y, r, p);
        }
    }

    /**
     * Единый комплект контурных значков (сетка 24×24, скруглённые концы линий) — как на ПК.
     * Рисуются линиями: одинаковая толщина и размер, без эмодзи.
     */
    static final class Ico extends View {
        private String kind;
        private final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final float stroke;

        Ico(Context c, String kind, int color, float stroke) {
            super(c);
            this.kind = kind;
            this.stroke = stroke;
            p.setColor(color);
            p.setStyle(Paint.Style.STROKE);
            p.setStrokeCap(Paint.Cap.ROUND);
            p.setStrokeJoin(Paint.Join.ROUND);
        }

        void set(String k) { if (!k.equals(kind)) { kind = k; invalidate(); } }
        void setColor(int col) { if (p.getColor() != col) { p.setColor(col); invalidate(); } }

        @Override protected void onDraw(Canvas c) {
            float w = getWidth() - getPaddingLeft() - getPaddingRight(), h = getHeight() - getPaddingTop() - getPaddingBottom();
            float s = Math.min(w, h) / 24f;
            c.save();
            c.translate(getPaddingLeft() + (w - 24 * s) / 2, getPaddingTop() + (h - 24 * s) / 2);
            c.scale(s, s);
            p.setStrokeWidth(stroke);
            Path q = new Path();
            switch (kind) {
                case "plus": q.moveTo(12, 5); q.lineTo(12, 19); q.moveTo(5, 12); q.lineTo(19, 12); break;
                case "x": q.moveTo(6, 6); q.lineTo(18, 18); q.moveTo(18, 6); q.lineTo(6, 18); break;
                case "gear":
                    c.drawCircle(12, 12, 3, p);
                    for (int i = 0; i < 8; i++) {
                        double a = Math.PI / 4 * i;
                        q.moveTo((float) (12 + 6.2 * Math.cos(a)), (float) (12 + 6.2 * Math.sin(a)));
                        q.lineTo((float) (12 + 8.8 * Math.cos(a)), (float) (12 + 8.8 * Math.sin(a)));
                    }
                    q.addCircle(12, 12, 6.2f, Path.Direction.CW);
                    break;
                case "search": c.drawCircle(11, 11, 6.5f, p); q.moveTo(16, 16); q.lineTo(20, 20); break;
                case "dots": {
                    Paint f = new Paint(p); f.setStyle(Paint.Style.FILL);
                    c.drawCircle(5, 12, 1.7f, f); c.drawCircle(12, 12, 1.7f, f); c.drawCircle(19, 12, 1.7f, f);
                    break;
                }
                case "chevR": q.moveTo(9, 6); q.lineTo(15, 12); q.lineTo(9, 18); break;
                case "chevD": q.moveTo(6, 9); q.lineTo(12, 15); q.lineTo(18, 9); break;
                case "gauge":
                    q.addArc(new RectF(4, 8, 20, 24), 180, 180);
                    q.moveTo(12, 16); q.lineTo(16, 11);
                    break;
                case "link":
                    q.moveTo(10, 13); q.cubicTo(11.5f, 15, 14.5f, 15.4f, 16.5f, 13.5f); q.lineTo(19.5f, 10.5f);
                    q.cubicTo(21.5f, 8.5f, 21.5f, 5.5f, 19.5f, 3.8f); q.cubicTo(17.7f, 2.2f, 15, 2.4f, 13.2f, 4.2f); q.lineTo(11.5f, 5.9f);
                    q.moveTo(14, 11); q.cubicTo(12.5f, 9, 9.5f, 8.6f, 7.5f, 10.5f); q.lineTo(4.5f, 13.5f);
                    q.cubicTo(2.5f, 15.5f, 2.5f, 18.5f, 4.5f, 20.2f); q.cubicTo(6.3f, 21.8f, 9, 21.6f, 10.8f, 19.8f); q.lineTo(12.5f, 18.1f);
                    break;
                case "wifi":
                    q.addArc(new RectF(2, 5, 22, 25), 225, 90);
                    q.addArc(new RectF(5.5f, 8.5f, 18.5f, 21.5f), 225, 90);
                    q.addArc(new RectF(9, 12, 15, 18), 225, 90);
                    { Paint f = new Paint(p); f.setStyle(Paint.Style.FILL); c.drawCircle(12, 19.5f, 1.3f, f); }
                    break;
                case "down": q.moveTo(12, 4); q.lineTo(12, 19); q.moveTo(6, 13); q.lineTo(12, 19); q.lineTo(18, 13); break;
                case "up": q.moveTo(12, 20); q.lineTo(12, 5); q.moveTo(6, 11); q.lineTo(12, 5); q.lineTo(18, 11); break;
                case "okc": c.drawCircle(12, 12, 9, p); q.moveTo(8, 12.2f); q.lineTo(10.7f, 14.9f); q.lineTo(16, 9.6f); break;
                case "sort":
                    q.moveTo(7, 4); q.lineTo(7, 20); q.moveTo(3.5f, 16.5f); q.lineTo(7, 20); q.lineTo(10.5f, 16.5f);
                    q.moveTo(14, 6); q.lineTo(21, 6); q.moveTo(14, 12); q.lineTo(19, 12); q.moveTo(14, 18); q.lineTo(17, 18);
                    break;
                case "star":
                    for (int i = 0; i < 10; i++) {
                        double a = -Math.PI / 2 + Math.PI / 5 * i;
                        float r = i % 2 == 0 ? 9.5f : 4f;
                        float x = (float) (12 + r * Math.cos(a)), y = (float) (12.8 + r * Math.sin(a));
                        if (i == 0) q.moveTo(x, y); else q.lineTo(x, y);
                    }
                    q.close();
                    break;
                case "qr":
                    q.addRoundRect(new RectF(3, 3, 10, 10), 1.5f, 1.5f, Path.Direction.CW);
                    q.addRoundRect(new RectF(14, 3, 21, 10), 1.5f, 1.5f, Path.Direction.CW);
                    q.addRoundRect(new RectF(3, 14, 10, 21), 1.5f, 1.5f, Path.Direction.CW);
                    q.moveTo(14, 14); q.lineTo(14, 17); q.moveTo(17.5f, 14); q.lineTo(21, 14);
                    q.moveTo(17.5f, 17.5f); q.lineTo(17.5f, 21); q.moveTo(21, 17.5f); q.lineTo(21, 21); q.moveTo(14, 21); q.lineTo(14, 20.9f);
                    break;
                case "clip":
                    q.addRoundRect(new RectF(8, 2, 16, 6), 1, 1, Path.Direction.CW);
                    q.moveTo(16, 4); q.lineTo(18, 4); q.quadTo(20, 4, 20, 6); q.lineTo(20, 20); q.quadTo(20, 22, 18, 22);
                    q.lineTo(6, 22); q.quadTo(4, 22, 4, 20); q.lineTo(4, 6); q.quadTo(4, 4, 6, 4); q.lineTo(8, 4);
                    break;
                case "refresh":
                    q.addArc(new RectF(4, 4, 20, 20), 300, 290);
                    q.moveTo(20, 4); q.lineTo(20, 10); q.lineTo(14, 10);
                    break;
                case "edit":
                    q.moveTo(4, 20); q.lineTo(8, 19); q.lineTo(19, 8); q.lineTo(16, 5); q.lineTo(5, 16); q.close();
                    q.moveTo(13.5f, 7.5f); q.lineTo(16.5f, 10.5f);
                    break;
                case "trash":
                    q.moveTo(4, 7); q.lineTo(20, 7); q.moveTo(9, 7); q.lineTo(9, 4); q.lineTo(15, 4); q.lineTo(15, 7);
                    q.moveTo(6, 7); q.lineTo(7, 20); q.lineTo(17, 20); q.lineTo(18, 7);
                    q.moveTo(10, 11); q.lineTo(10, 16); q.moveTo(14, 11); q.lineTo(14, 16);
                    break;
                case "logo":
                    q.moveTo(4, 11); q.lineTo(11, 4); q.moveTo(7, 15.5f); q.lineTo(15.5f, 7); q.moveTo(8.5f, 20); q.lineTo(20, 8.5f);
                    break;
                case "info":
                    c.drawCircle(12, 12, 9, p);
                    q.moveTo(12, 11); q.lineTo(12, 16.5f);
                    { Paint f = new Paint(p); f.setStyle(Paint.Style.FILL); c.drawCircle(12, 7.8f, 1.15f, f); }
                    break;
                case "bolt":
                    q.moveTo(13, 2); q.lineTo(4, 13.5f); q.lineTo(12, 13.5f);
                    q.lineTo(11, 22); q.lineTo(20, 10.5f); q.lineTo(12, 10.5f); q.close();
                    break;
                case "file":
                    q.moveTo(14, 2); q.lineTo(6, 2); q.quadTo(4, 2, 4, 4); q.lineTo(4, 20); q.quadTo(4, 22, 6, 22);
                    q.lineTo(18, 22); q.quadTo(20, 22, 20, 20); q.lineTo(20, 8); q.close();
                    q.moveTo(14, 2); q.lineTo(14, 8); q.lineTo(20, 8);
                    q.moveTo(12, 18); q.lineTo(12, 12); q.moveTo(9, 15); q.lineTo(12, 12); q.lineTo(15, 15);
                    break;
            }
            c.drawPath(q, p);
            c.restore();
        }
    }

    /** Кнопка включения «Жидкое стекло»: плавные дышащие волны при ON, орбита при CONNECTING. */
    private final class PowerButton extends View {
        private final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG), glow = new Paint(Paint.ANTI_ALIAS_FLAG),
                icon = new Paint(Paint.ANTI_ALIAS_FLAG), ring = new Paint(Paint.ANTI_ALIAS_FLAG),
                wave = new Paint(Paint.ANTI_ALIAS_FLAG);
        private ValueAnimator pulseAnim;
        private float tAnim;
        private boolean visible = true;

        PowerButton(Context c) {
            super(c);
            icon.setStyle(Paint.Style.STROKE);
            icon.setStrokeCap(Paint.Cap.ROUND);
            ring.setStyle(Paint.Style.STROKE);
            ring.setStrokeCap(Paint.Cap.ROUND);
            wave.setStyle(Paint.Style.STROKE);
            setClickable(true);
            pulseAnim = ValueAnimator.ofFloat(0f, 1f);
            pulseAnim.setDuration(3000);
            pulseAnim.setRepeatCount(ValueAnimator.INFINITE);
            pulseAnim.setInterpolator(new LinearInterpolator());
            pulseAnim.addUpdateListener(a -> {
                tAnim = (float) a.getAnimatedValue();
                invalidate();
            });
        }

        void setVisible(boolean v) {
            visible = v;
            syncAnimation();
        }

        void syncAnimation() {
            DanyaVpnService.State st = DanyaVpnService.state;
            boolean needAnim = visible && (st == DanyaVpnService.State.ON || st == DanyaVpnService.State.CONNECTING);
            if (pulseAnim == null) return;
            if (needAnim) {
                long dur = st == DanyaVpnService.State.CONNECTING ? 1050 : 3200;
                if (pulseAnim.getDuration() != dur) pulseAnim.setDuration(dur);
                if (!pulseAnim.isStarted()) pulseAnim.start();
                else if (pulseAnim.isPaused()) pulseAnim.resume();
            } else {
                if (pulseAnim.isRunning()) pulseAnim.pause();
            }
        }

        @Override protected void onDetachedFromWindow() { super.onDetachedFromWindow(); if (pulseAnim != null) pulseAnim.cancel(); }

        @Override protected void onDraw(Canvas c) {
            DanyaVpnService.State st = DanyaVpnService.state;
            boolean on = st == DanyaVpnService.State.ON, wait = st == DanyaVpnService.State.CONNECTING;
            float cx = getWidth() / 2f, cy = getHeight() / 2f, R = Math.min(cx, cy), r = R * 0.72f;
            if (on) {
                // Две спокойные расходящиеся стеклянные волны
                for (int i = 0; i < 2; i++) {
                    float f = (tAnim + i * 0.5f) % 1f;
                    float wr = r + (R - r) * f;
                    int alpha = Math.round((1f - f) * (dark ? 110 : 95));
                    wave.setColor((cOk & 0x00FFFFFF) | (alpha << 24));
                    wave.setStrokeWidth(dp(1.3f));
                    c.drawCircle(cx, cy, wr, wave);
                }
                glow.setShader(new RadialGradient(cx, cy, R * 0.96f,
                        dark ? 0x444EB38E : 0x38268462, 0x004EB38E, Shader.TileMode.CLAMP));
                c.drawCircle(cx, cy, R * 0.96f, glow);
            } else if (wait) {
                ring.setStrokeWidth(dp(2.2f));
                ring.setColor(cOk);
                float or = r + dp(6);
                c.drawArc(new RectF(cx - or, cy - or, cx + or, cy + or), tAnim * 360f - 90f, 115f, false, ring);
            }
            // Тонкая утопленная стеклянная оправа вокруг кнопки
            ring.setStrokeWidth(dp(1f));
            ring.setColor(dark ? 0x22FFFFFF : 0x1A141923);
            c.drawCircle(cx, cy, r + dp(6.5f), ring);

            if (on) {
                int hi = dark ? 0xFF7DF2CC : 0xFF4CD9A7;
                int mid = dark ? 0xFF2FD59A : 0xFF15A674;
                int lo = dark ? 0xFF159B6D : 0xFF0D7F57;
                fill.setShader(new RadialGradient(cx - r * 0.32f, cy - r * 0.36f, r * 1.48f,
                        new int[]{hi, mid, lo}, new float[]{0f, 0.52f, 1f}, Shader.TileMode.CLAMP));
            } else if (wait) {
                int hi = dark ? 0x3DFFFFFF : 0xF2FFFFFF;
                int lo = dark ? 0x17243042 : 0xCCDCE2EC;
                fill.setShader(new RadialGradient(cx - r * 0.3f, cy - r * 0.35f, r * 1.4f, hi, lo, Shader.TileMode.CLAMP));
            } else {
                int hi = dark ? 0x26FFFFFF : 0xF4FFFFFF;
                int lo = dark ? 0x101E2636 : 0xCCE2E7F0;
                fill.setShader(new RadialGradient(cx - r * 0.3f, cy - r * 0.35f, r * 1.4f, hi, lo, Shader.TileMode.CLAMP));
            }
            fill.setAlpha(isPressed() ? 220 : 255);
            c.drawCircle(cx, cy, r, fill);

            // Верхний стеклянный блик-ободок
            ring.setStrokeWidth(dp(1.1f));
            ring.setColor(on ? 0x80D2FFF0 : cGlassBorder);
            c.drawCircle(cx, cy, r - dp(0.5f), ring);

            icon.setColor(on ? (dark ? 0xFF041912 : Color.WHITE) : wait ? cText : cMuted);
            icon.setStrokeWidth(r * 0.095f);
            float ir = r * 0.34f;
            c.drawArc(new RectF(cx - ir, cy - ir, cx + ir, cy + ir), -60, 300, false, icon);
            c.drawLine(cx, cy - ir * 1.25f, cx, cy - ir * 0.15f, icon);
        }

        @Override public void setPressed(boolean p) {
            super.setPressed(p);
            animate().scaleX(p ? 0.93f : 1f).scaleY(p ? 0.93f : 1f).setDuration(130).start();
            invalidate();
        }
    }

    private static int blend(int a, int b, float t) {
        return Color.rgb((int) (Color.red(a) * (1 - t) + Color.red(b) * t),
                (int) (Color.green(a) * (1 - t) + Color.green(b) * t),
                (int) (Color.blue(a) * (1 - t) + Color.blue(b) * t));
    }
}
