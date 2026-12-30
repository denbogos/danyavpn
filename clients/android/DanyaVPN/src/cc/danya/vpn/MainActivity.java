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
import android.graphics.Matrix;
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
import android.transition.AutoTransition;
import android.transition.TransitionManager;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.graphics.Rect;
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
    private int cText, cTextSoft, cMuted, cDim, cGlass, cGlassBorder, cAccent, cAccentText, cAccentBg, cAccentBorder, cOk, cWarn, cErr, cUp, cTile, cSegBg, cSegActive, cSegActiveBorder, cCountBg, cRowActiveBorder, cSheet, cLine;
    private Typeface fRegular, fMedium, fBold, fBlack;

    private Backdrop backdrop;
    private PowerButton power;
    private FrameLayout heroWrap;
    private RimSweepView rimSweep;
    private LinearLayout speedTarget;
    private static ViaVpn.CancelToken speedToken;
    private static int speedPhase;
    private static long speedSession;
    private boolean probing, queuedLatency;
    private Runnable queuedGroup;
    private String probeNote = "";
    private final Runnable clearProbe = () -> { probeNote=""; if (this.foreground) render(); };
    private String lastStatusText = "";
    private ValueAnimator pillPulseAnim;
    private DanyaVpnService.State lastRenderedState;
    private LinearLayout trafficRow; private TextView sessionLine;
    private TextView status, sub, sub2, splitPill, ruAppsSub, updateBanner, checkLine, trafficLine, modeDesc, pingProgress;
    private View ruChip;
    private TextView pingVpnHint;
    private LinearLayout heroCard, subRow, metricsPanel, metricsSummaryRow;
    private FlagView subFlag;
    private LinearLayout smartTiles, serverBox, modeRow, searchRow;
    private View latDot, spdSep, summaryDot;
    private TextView latValTb, latUnitTb, spdDownVal, spdUpVal, summaryLatTb, summaryActionTb;
    private LinearLayout spdValsBox;
    private FrameLayout modeWrap;
    private View modeThumb;
    private int lastModeIdx = -1;
    private String confirmedLink;
    private final java.util.Set<String> measuringLinks=new java.util.HashSet<>();
    private final java.util.List<DelayBars> visibleBars=new ArrayList<>();
    private boolean pulseRunning;
    private float pulsePosition=-2f;
    private final Rect visibleArea=new Rect();
    private SpeedLight speedLight;
    private static boolean metricsExpanded;
    private static final long METRICS_HIDE_MS = 6000L;
    private final Runnable hideMetricsTask = () -> collapseMetrics(true);
    private TextView pingBtnText;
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
        @Override public void run() { updateMotionPolicy(); renderTick(); ui.postDelayed(this, 1000); }
    };

    // Результаты замеров (живут, пока открыт процесс)
    private static String lastCheck = "";
    private static int lastCheckKind; // 0 — обычный, 1 — хорошо, 2 — предупреждение, 3 — ошибка
    /** Ход и итог теста скорости («Измерено в 12:51 · HOSTKEY-Мобайл») — отдельно от проверки связи. */
    private static String speedNote = "";
    private static int speedNoteKind;
    private static double speedDown = -1, speedUp = -1;
    private static boolean pinging, speeding;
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
        foreground=true;
        updateMotionPolicy();
        DanyaVpnService.listeners.add(refresh);
        if (power != null) power.setVisible(true);
        if (pillPulseAnim != null && DanyaVpnService.state == DanyaVpnService.State.ON && effectsAllowed()) {
            if (!pillPulseAnim.isStarted()) pillPulseAnim.start();
            else if (pillPulseAnim.isPaused()) pillPulseAnim.resume();
        }
        // Вернулись на экран — можно упорядочить по свежим замерам (это не «под пальцем»)
        if (!pinging && sortSnapshot != null) { sortSnapshot = null; lastPingResult = lastPingResult.replace(" · нажмите, чтобы упорядочить", ""); fillServers(); }
        if (metricsExpanded && !speeding) collapseMetrics(false);
        render();
        ui.post(tick);
        Subscriptions.refreshStaleAsync(this, this::fillServers);
    }

    /** В фоне — никаких обновлений интерфейса и анимаций; VPN при этом работает в своём процессе. */
    @Override protected void onPause() {
        foreground=false;
        updateMotionPolicy();
        super.onPause();
        DanyaVpnService.listeners.remove(refresh);
        if (power != null) power.setVisible(false);
        if (rimSweep != null) rimSweep.stop();
        if (pillPulseAnim != null && pillPulseAnim.isRunning()) pillPulseAnim.pause();
        syncMeasurementMotion(false);
        cancelMetricAnims();
        cancelMetricsAutoHide();
        ui.removeCallbacks(tick);
        if (scroll != null) scrollY = scroll.getScrollY();
    }

    private static boolean animatorsEnabled() {
        return Build.VERSION.SDK_INT < 26 || ValueAnimator.areAnimatorsEnabled();
    }

    private void cancelMetricAnims() {
        for(TextView v:new TextView[]{latValTb,summaryLatTb,spdDownVal,spdUpVal}) {
            if(v==null) continue;
            v.animate().cancel();v.setTranslationY(0);v.setAlpha(1f);
        }
        if(speedLight!=null) speedLight.setPhase(0,false);
    }
    @Override public void onConfigurationChanged(Configuration c) {
        super.onConfigurationChanged(c);
        if (scroll != null) scrollY = scroll.getScrollY();
        build();
    }

    // ==================== Оформление ====================

    private int dp(float v) { return Math.round(v * getResources().getDisplayMetrics().density); }

    private String viewedGroup;
    private boolean orbitMotion, glowEnabled, drawGlow;
    private android.content.SharedPreferences jade() { return getSharedPreferences("jade-ui", MODE_PRIVATE); }

    private static String issueTitle(String message) {
        String s = message == null ? "" : message.toLowerCase(Locale.ROOT);
        if (s.contains("timeout") || s.contains("timed out") || s.contains("тайм") || s.contains("истек"))
            return "Время ожидания истекло";
        if (s.contains("unknownhost") || s.contains("no such host") || s.contains("unable to resolve"))
            return "Адрес не найден";
        if (s.contains("refused")) return "Соединение отклонено";
        return "Не удалось подключиться";
    }

    private void connectionDetails() {
        boolean offline = DanyaVpnService.state == DanyaVpnService.State.ERROR;
        if (offline || (DanyaVpnService.state == DanyaVpnService.State.ON && DanyaVpnService.health == DanyaVpnService.Health.FAILED)) {
            String detail = offline ? DanyaVpnService.message : DanyaVpnService.healthDetail;
            Object[] panel = sheet(offline ? issueTitle(detail) : "Проверка связи не прошла",
                TextUtils.isEmpty(detail) ? "Проверьте сеть и выбранный сервер." : detail, true);
            Dialog dialog = (Dialog) panel[0];
            ((LinearLayout)panel[1]).addView(sheetItem("refresh", offline ? "Повторить подключение" : "Проверить связь", null, false, true, v -> {
                dialog.dismiss();
                if (offline && DanyaVpnService.state == DanyaVpnService.State.ERROR) toggle();
                else if (!offline && DanyaVpnService.state == DanyaVpnService.State.ON) requestLatency();
            }));
            dialog.show();
            return;
        }
        boolean on = DanyaVpnService.state == DanyaVpnService.State.ON;
        String details = sub.getText() + "\n" + routeText(prefs.mode()) + "\n"
            + ("full".equals(prefs.mode()) ? "DNS через VPN" : "Split-DNS")
            + "\nИсключения приложений имеют приоритет.";
        if (on) details += "\n" + trafficLine.getText() + "  ·  " + sessionLine.getText() + "\n" + DanyaVpnService.healthDetail;
        ((Dialog) sheet(status.getText().toString(), details, true)[0]).show();
    }

    // Keep only successful observations from this connection, without scheduling traffic.
    private final java.util.ArrayDeque<Long> delaySamples=new java.util.ArrayDeque<>();
    private long sampleSession=-1, sampleAt;
    private void observeDelay(long session,long at,long ms,boolean ok) {
        if (sampleSession!=session) { delaySamples.clear();sampleSession=session;sampleAt=0; }
        if (ok && ms>0 && at>sampleAt) {
            if(delaySamples.size()>=24)delaySamples.removeFirst();
            delaySamples.addLast(ms);
            sampleAt=at;
        }
    }

    private void showDelayHistory() {
        if (DanyaVpnService.state!=DanyaVpnService.State.ON) return;
        long session=DanyaVpnService.since;
        observeDelay(session,DanyaVpnService.checkedAt,DanyaVpnService.checkMs,DanyaVpnService.health==DanyaVpnService.Health.OK);
        Long[] values=delaySamples.toArray(new Long[0]);
        long min=Long.MAX_VALUE,max=0;
        for(long n:values){min=Math.min(n,min);max=Math.max(n,max);}
        String info=values.length==0?"Пока нет успешных замеров":
            "Последний замер · "+values[values.length-1]+" мс"+(values.length>1?"\nДиапазон на графике · "+min+"–"+max+" мс":"");
        Object[] panel=sheet("Задержка VPN",info,true);
        Dialog dialog=(Dialog)panel[0];
        LinearLayout box=(LinearLayout)panel[1];
        if(values.length>0){
            LinearLayout bars=new LinearLayout(this);
            bars.setGravity(Gravity.BOTTOM);
            for(long n:values){
                View bar=new View(this);
                GradientDrawable paint=new GradientDrawable();
                paint.setColor(msColor(n));paint.setCornerRadius(dp(3));bar.setBackground(paint);
                LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(0,dp(5+51f*n/max),1);
                p.leftMargin=dp(2);p.rightMargin=dp(2);bars.addView(bar,p);
            }
            bars.setWeightSum(Math.max(12,values.length));
            box.addView(bars,lp(MATCH,dp(60),12));
            box.addView(text("Успешные замеры · "+values.length+" / 24",12,cMuted,fRegular),lp(MATCH,WRAP,6));
        }
        box.addView(sheetItem("latency","Измерить ещё раз",null,false,true,v->{
            dialog.dismiss();
            if(DanyaVpnService.since==session)requestLatency();
        }));
        dialog.show();
    }

    private final class ServerList extends LinearLayout {
        float startX,startY;
        boolean swipe;
        ServerList(){super(MainActivity.this);}
        @Override public boolean onInterceptTouchEvent(MotionEvent e){
            if(e.getActionMasked()==MotionEvent.ACTION_DOWN){
                startX=e.getX();startY=e.getY();swipe=false;
            }else if(e.getActionMasked()==MotionEvent.ACTION_MOVE && e.getPointerCount()==1 && query.isEmpty()){
                float dx=Math.abs(e.getX()-startX),dy=Math.abs(e.getY()-startY);
                if(dx>dp(18) && dx>dy*1.6f && startY>dp(58) && prefs.groupOrder().size()>1){
                    swipe=true;getParent().requestDisallowInterceptTouchEvent(true);return true;
                }
            }
            return super.onInterceptTouchEvent(e);
        }
        @Override public boolean onTouchEvent(MotionEvent e){
            if(!swipe)return super.onTouchEvent(e);
            int action=e.getActionMasked();
            if(action==MotionEvent.ACTION_UP || action==MotionEvent.ACTION_CANCEL){
                swipe=false;getParent().requestDisallowInterceptTouchEvent(false);
                float dx=e.getX()-startX;
                if(action==MotionEvent.ACTION_UP && Math.abs(dx)>dp(55) && Math.abs(dx)>Math.abs(e.getY()-startY)*1.5f){
                    List<String> groups=new ArrayList<>(prefs.groupOrder());
                    int i=groups.indexOf(viewedGroup),next=i+(dx<0?1:-1);
                    if(i>=0 && next>=0 && next<groups.size()){
                        viewedGroup=groups.get(next);fillServers();
                        if(effectsAllowed()){
                            animate().cancel();setAlpha(.78f);setTranslationX(dp(10)*(dx<0?1:-1));
                            animate().translationX(0).alpha(1).setDuration(160).setInterpolator(new android.view.animation.DecelerateInterpolator()).start();
                        }
                    }
                }
            }
            return true;
        }
    }

    private void pingVisible() {
        if (!query.isEmpty() || viewedGroup == null) { pingAll(); return; }
        Prefs.Sub sub = findSub(viewedGroup);
        if ("own".equals(viewedGroup)) ping(linksOf(prefs.servers()), "own");
        else if (sub != null) ping(linksOf(sub.servers), sub.id);
    }

    private void addTabs(LinearLayout card, List<String> ids) {
        LinearLayout header = new LinearLayout(this);
        header.setGravity(Gravity.CENTER_VERTICAL);
        android.widget.HorizontalScrollView rail = new android.widget.HorizontalScrollView(this);
        rail.setHorizontalScrollBarEnabled(false);
        LinearLayout tabs = new LinearLayout(this);
        rail.addView(tabs);
        for (String id : ids) {
            Prefs.Sub sub = findSub(id);
            int count = sub == null ? prefs.servers().size() : sub.servers.size();
            boolean current = id.equals(viewedGroup);
            TextView t = text(scopeName(id) + "  " + count, 14, current ? cText : cMuted, current ? fBold : fMedium);
            t.setSelected(current);
            t.setSingleLine(true);
            t.setMaxWidth(dp(205));
            t.setEllipsize(TextUtils.TruncateAt.END);
            t.setPadding(dp(11),0,dp(11),0);
            t.setGravity(Gravity.CENTER);
            t.setOnClickListener(v -> {
                if (id.equals(viewedGroup)) return;
                boolean animate = effectsAllowed();
                int direction = colDirection(v);
                viewedGroup = id;
                fillServers();
                if (animate && serverBox.getChildCount() > 0) {
                    View cardView = serverBox.getChildAt(0);
                    if (cardView instanceof ViewGroup) {
                        ViewGroup group = (ViewGroup) cardView;
                        for (int index=2;index<Math.min(9,group.getChildCount()-2);index++) {
                            View row=group.getChildAt(index);
                            row.animate().cancel();
                            row.setTranslationX(dp(5)*direction);
                            row.setAlpha(.78f);
                            row.animate().alpha(1f).translationX(0).setDuration(160)
                                .setStartDelay(0)
                                .setInterpolator(new android.view.animation.DecelerateInterpolator()).start();
                        }
                    }
                }
            });
            LinearLayout col = new LinearLayout(this);
            col.setOrientation(LinearLayout.VERTICAL);
            col.addView(t, lp(WRAP, dp(46), 0));
            View indicator = new View(this);
            indicator.setBackgroundColor(current ? cAccent : Color.TRANSPARENT);
            col.addView(indicator, lp(MATCH, dp(2), 0));
            tabs.addView(col);
            if (current) rail.post(() -> rail.scrollTo(Math.max(0, col.getLeft() - (rail.getWidth()-col.getWidth())/2), 0));
        }
        header.addView(rail,new LinearLayout.LayoutParams(0,WRAP,1));
        header.addView(iconButton("dots","Меню группы",false,v -> groupSheet(viewedGroup)));
        card.addView(header,0);
        card.addView(divider(),1);
    }


    private int colDirection(View tab) {
        View column=(View)tab.getParent();
        ViewGroup strip=(ViewGroup)column.getParent();
        for(int i=0;i<strip.getChildCount();i++){
            View child=strip.getChildAt(i);
            if(child==column)return -1;
            if(child instanceof ViewGroup && ((ViewGroup)child).getChildAt(0).isSelected())return 1;
        }
        return 1;
    }
    private boolean foreground;
    private boolean lastMotionAllowed;
    private boolean interactivePower(){
        PowerManager pm=getSystemService(PowerManager.class);
        return foreground && hasWindowFocus() && (pm==null || (!pm.isPowerSaveMode() && pm.isInteractive()));
    }
    private void updateMotionPolicy(){
        boolean glow = glowEnabled && interactivePower();
        if (glow != drawGlow) {
            drawGlow = glow;
            if (power != null) power.invalidate();
        }
        boolean allowed=effectsAllowed();
        if (allowed==lastMotionAllowed) return;
        lastMotionAllowed=allowed;
        if (power!=null) power.syncAnimation();
        if (!allowed && rimSweep!=null) rimSweep.stop();
        syncMeasurementMotion(allowed);
        if (!allowed) cancelMetricAnims();
        if (spdValsBox!=null && speeding) drawSpeed();
    }
    @Override public void onWindowFocusChanged(boolean focus){
        super.onWindowFocusChanged(focus);
        updateMotionPolicy();
    }
    private boolean effectsAllowed(){
        return orbitMotion && animatorsEnabled() && interactivePower();
    }
    private void feedback(View target){
        if(jade().getBoolean("touch",true) && interactivePower())
            target.performHapticFeedback(android.view.HapticFeedbackConstants.CLOCK_TICK);
    }
    private CharSequence traffic(String label,String value){
        android.text.SpannableString span=new android.text.SpannableString(label+value);
        span.setSpan(new android.text.style.StyleSpan(Typeface.BOLD),label.length(),span.length(),33);
        span.setSpan(new android.text.style.ForegroundColorSpan(cText),label.length(),span.length(),33);
        return span;
    }
    // One short light sweep shared by the visible rows, with no layout or text changes.
    static float segmentLight(float position,int i) {
        float t=Math.max(0f,1f-Math.abs(position-i)/1.45f);
        return t*t*(3f-2f*t);
    }

    private final class DelayBars extends View {
        final String link;
        final int count;
        final Paint paint=new Paint(Paint.ANTI_ALIAS_FLAG);
        DelayBars(String key,int level) { super(MainActivity.this);link=key;count=level; }
        @Override protected void onAttachedToWindow(){super.onAttachedToWindow();visibleBars.add(this);}
        @Override protected void onDetachedFromWindow(){visibleBars.remove(this);super.onDetachedFromWindow();}
        @Override protected void onDraw(Canvas canvas){
            float gap=dp(2),w=(getWidth()-4*gap)/5f,h=getHeight();
            int tone=count>=4?cAccent:count==3?cUp:cWarn;
            boolean measuring=pinging && measuringLinks.contains(link);
            for (int i=0;i<5;i++){
                float x=i*(w+gap);
                paint.setColor(i<count?tone:cLine);
                canvas.drawRoundRect(x,0,x+w,h,h/2,h/2,paint);
                if(measuring && pulseRunning){
                    paint.setColor(i<count && dark ? Color.WHITE : cAccent);
                    paint.setAlpha(Math.round(206*segmentLight(pulsePosition,i)));
                    canvas.drawRoundRect(x,0,x+w,h,h/2,h/2,paint);
                }
            }
        }
    }

    private View quality(Long ms, TextView label,String link) {
        LinearLayout col=new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setGravity(Gravity.END);
        col.addView(label);
        if (link != null && link.equals(confirmedLink) && effectsAllowed()) {
            int normal = label.getCurrentTextColor();
            android.animation.ValueAnimator settle = android.animation.ValueAnimator.ofArgb(cAccentText,normal);
            settle.setStartDelay(340);
            settle.setDuration(440);
            settle.addUpdateListener(v -> label.setTextColor((int)v.getAnimatedValue()));
            label.addOnAttachStateChangeListener(new View.OnAttachStateChangeListener() {
                public void onViewAttachedToWindow(View v) {
                    label.setTextColor(cAccentText);
                    settle.start();
                }
                public void onViewDetachedFromWindow(View v) {
                    settle.cancel();
                    label.setTextColor(normal);
                    v.removeOnAttachStateChangeListener(this);
                }
            });
        }
        col.addView(new DelayBars(link,qualityLevel(ms)),lp(dp(43),dp(3),5));
        return col;
    }
    static int qualityLevel(Long ms) {
        return ms == null || ms <= 0 ? 0 : ms <= 35 ? 5 : ms <= 80 ? 4 : ms <= 140 ? 3 : ms <= 220 ? 2 : 1;
    }

    private LinearLayout speedColumn(String arrow, String title, int tint, TextView value) {
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        LinearLayout top = new LinearLayout(this);
        top.setGravity(Gravity.CENTER);
        top.addView(text(arrow,12,tint,fBold));
        top.addView(text(title,11,cMuted,fMedium));
        col.addView(top,lp(MATCH,WRAP,0));
        LinearLayout val = new LinearLayout(this);
        val.setGravity(Gravity.CENTER);
        value.setSingleLine(true);
        value.setAutoSizeTextTypeUniformWithConfiguration(11,18,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        value.setGravity(Gravity.END|Gravity.CENTER_VERTICAL);
        val.addView(value,new LinearLayout.LayoutParams(0,dp(27),1));
        TextView unit = text(" Мбит/с",9.5f,cMuted,fMedium);
        unit.setPadding(0,0,dp(5),0);
        val.addView(unit);
        col.addView(val,lp(MATCH,WRAP,2));
        return col;
    }

    private void palette() {
        String t = prefs.theme();
        boolean sysDark = (getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK) == Configuration.UI_MODE_NIGHT_YES;
        dark = t.equals("amoled") || t.equals("dark") || (t.equals("auto") && sysDark);
        orbitMotion = jade().getBoolean("motion", true);
        glowEnabled = jade().getBoolean("glow", true);
        // Вариант C: Manrope · Тихий люкс (WCAG AA >= 4.5:1)
        cText = dark ? 0xFFEDF2F7 : 0xFF141923;
        cTextSoft = dark ? 0xE0EDF2F7 : 0xE0141923;
        cMuted = dark ? 0xFFA2AEBD : 0xFF4E5A6A;
        cDim = dark ? 0xFFA0B2BC : 0xFF556173;
        cGlass = dark ? 0xD418202B : 0xEBFFFFFF;
        cGlassBorder = dark ? 0x0CFFFFFF : 0x0A0F172A;
        cLine = dark ? 0x14FFFFFF : 0x120F172A;
        cOk = dark ? 0xFF3DE4AF : 0xFF0B7A53;
        cWarn = dark ? 0xFFF2B33D : 0xFF8C5808;
        cErr = dark ? 0xFFFF7A7A : 0xFFC53030;
        cUp = dark ? 0xFF60A5FA : 0xFF2563EB;
        cAccent = dark ? 0xFF3DE4AF : 0xFF0F9A6A;
        cAccentText = cOk;
        cAccentBg = dark ? 0x243DE4AF : 0x1A0F9A6A;
        cAccentBorder = dark ? 0x553DE4AF : 0x450F9A6A;
        cCountBg = dark ? 0x12FFFFFF : 0x110F172A;
        cRowActiveBorder = dark ? 0x293DE4AF : 0x2E0F9A6A;
        cTile = dark ? 0x0CFFFFFF : 0x0A0F172A;
        cSegBg = dark ? 0x6B060A10 : 0x0E0F172A;
        cSegActive = dark ? 0x243DE4AF : 0xFFFFFFFF;
        cSegActiveBorder = dark ? 0x3D3DE4AF : 0x120F172A;
        // Нижняя панель почти непрозрачная: главный экран сквозь неё не читается
        cSheet = dark ? 0xFF141A24 : 0xFFF5F7FA;
        if (fRegular == null) {
            fRegular = font(400); fMedium = font(500); fBold = font(600); fBlack = font(700);
        }
    }

    /** Manrope с нужной толщиной (вариативный шрифт); если не вышло — системный. */
    private Typeface font(int weight) {
        try {
            return new Typeface.Builder(getAssets(), "manrope.ttf")
                    .setFontVariationSettings("'wght' " + weight).build();
        } catch (Throwable e) {
            return Typeface.create("sans-serif", weight >= 600 ? Typeface.BOLD : Typeface.NORMAL);
        }
    }

    private TextView tnum(TextView t) {
        t.setFontFeatureSettings("tnum");
        return t;
    }

    private GradientDrawable glass(float radius) {
        int[] cols = dark
                ? new int[]{0xF41C3034, 0xFA10191F}
                : new int[]{0xEBFFFFFF, 0xDBF6F9FD};
        GradientDrawable g = new GradientDrawable(GradientDrawable.Orientation.TL_BR, cols);
        g.setCornerRadius(dp(radius));
        g.setStroke(Math.max(1, dp(0.75f)), cGlassBorder);
        return g;
    }

    private void elevateCard(View v) {
        v.setElevation(dp(dark ? 4 : 3));
        v.setOutlineProvider(android.view.ViewOutlineProvider.BACKGROUND);
    }

    private GradientDrawable tileBg(float radius) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(cTile);
        g.setCornerRadius(dp(radius));
        return g;
    }

    private GradientDrawable pillBg(float radius) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(cAccentBg);
        g.setCornerRadius(dp(radius));
        return g;
    }

    private GradientDrawable rowActiveBg(float radius) {
        int[] cols = dark
                ? new int[]{0xFF2A353D, 0xFF232F37, 0xFF202A32}
                : new int[]{0x17465C73, 0x12465C73, 0x0C465C73};
        GradientDrawable g = new GradientDrawable(GradientDrawable.Orientation.LEFT_RIGHT, cols);
        g.setCornerRadius(dp(radius));
        g.setStroke(Math.max(1, dp(0.75f)), dark ? 0x0FFFFFFF : 0x132B3845);
        return g;
    }

    private GradientDrawable accent(float radius) {
        int[] cols = dark
                ? new int[]{0x293DE4AF, 0x17216C5C}
                : new int[]{0x1F0F9A6A, 0x100F9A6A};
        GradientDrawable g = new GradientDrawable(GradientDrawable.Orientation.TL_BR, cols);
        g.setCornerRadius(dp(radius));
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
        syncMeasurementMotion(false);
        cancelMetricAnims();
        palette();
        Window w = getWindow();
        w.setStatusBarColor(Color.TRANSPARENT);
        w.setNavigationBarColor(dark ? 0xFF090D14 : 0xFFEAEEF5);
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
        backdrop = new Backdrop(this, dark);
        frame.addView(backdrop);
        if ("amoled".equals(prefs.theme())) { backdrop.setVisibility(View.GONE); frame.setBackgroundColor(Color.BLACK); }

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

        // Панель подключения: кинетическая орбита + кнопка по центру, бегущий верхний блик, статус, Split-DNS бейдж, A2 (сводка 1 строка → плитки 38/62 с автоскрытием 6 с)
        heroWrap = new FrameLayout(this);
        heroWrap.setBackground(glass(22));
        elevateCard(heroWrap);
        heroWrap.setClipToOutline(true);
        heroCard = new LinearLayout(this);
        heroCard.setOrientation(LinearLayout.VERTICAL);
        heroCard.setGravity(Gravity.CENTER_HORIZONTAL);
        heroCard.setPadding(dp(14), dp(6), dp(14), dp(10));
        if (power != null) power.setVisible(false);
        power = new PowerButton(this);
        power.setOnClickListener(v -> {if(jade().getBoolean("touch",true) && interactivePower())v.performHapticFeedback(android.os.Build.VERSION.SDK_INT>=27?android.view.HapticFeedbackConstants.VIRTUAL_KEY_RELEASE:android.view.HapticFeedbackConstants.CLOCK_TICK);toggle();});
        heroCard.addView(power, new LinearLayout.LayoutParams(dp(228), dp(154)));
        heroWrap.addView(heroCard, new FrameLayout.LayoutParams(MATCH, WRAP));
        if (rimSweep != null) rimSweep.stop();
        rimSweep = new RimSweepView(this);
        heroWrap.addView(rimSweep, new FrameLayout.LayoutParams(MATCH, dp(2), Gravity.TOP));
        lastStatusText = "";
        lastRenderedState = null;
        status = text("", 21f, cText, fBold);
        status.setOnClickListener(v -> connectionDetails());
        status.setMinimumHeight(dp(44));
        status.setLetterSpacing(-0.02f);
        status.setGravity(Gravity.CENTER);
        heroCard.addView(status, lp(MATCH, WRAP, 2));

        subRow = new LinearLayout(this);
        subRow.setOrientation(LinearLayout.HORIZONTAL);
        subRow.setGravity(Gravity.CENTER);
        subFlag = new FlagView(this, "", dark);
        LinearLayout.LayoutParams sfp = new LinearLayout.LayoutParams(dp(18), dp(12));
        sfp.rightMargin = dp(6);
        subFlag.setVisibility(View.GONE);
        subRow.addView(subFlag, sfp);
        sub = tnum(text("", 12.5f, cMuted, fRegular));
        sub.setGravity(Gravity.CENTER);
        sub.setSingleLine(true);
        sub.setEllipsize(TextUtils.TruncateAt.END);
        subRow.setOnClickListener(v -> connectionDetails());
        subRow.addView(sub);
        heroCard.addView(subRow, lp(MATCH, WRAP, 2));

        sub2 = tnum(emojiText("", 12.5f, cMuted, fRegular));
        sub2.setGravity(Gravity.CENTER);
        heroCard.addView(sub2, lp(MATCH, WRAP, 0));
        splitPill = tnum(text("", 11f, cAccentText, fMedium));
        splitPill.setPadding(dp(10), dp(3), dp(10), dp(3));
        splitPill.setBackground(pillBg(99));
        splitPill.setGravity(Gravity.CENTER);
        heroCard.addView(splitPill, lp(WRAP, WRAP, 6));

        // A2: 1-строчная сводка в покое (● 126 мс · Измерить скорость ›)
        metricsSummaryRow = new LinearLayout(this);
        metricsSummaryRow.setOrientation(LinearLayout.HORIZONTAL);
        metricsSummaryRow.setGravity(Gravity.CENTER);
        metricsSummaryRow.setMinimumHeight(dp(44));
        metricsSummaryRow.setPadding(dp(8), dp(4), dp(8), dp(4));
        LinearLayout latencyAction = new LinearLayout(this);
        latencyAction.setGravity(Gravity.CENTER);
        latencyAction.setMinimumWidth(dp(68));
        latencyAction.setMinimumHeight(dp(44));
        latencyAction.setOnClickListener(v -> showDelayHistory());
        latencyAction.setOnLongClickListener(v -> {requestLatency();return true;});
        latencyAction.setFocusable(true);
        metricsSummaryRow.addView(latencyAction);
        summaryDot = new View(this);
        GradientDrawable sDotBg = new GradientDrawable();
        sDotBg.setShape(GradientDrawable.OVAL);
        sDotBg.setColor(cDim);
        summaryDot.setBackground(sDotBg);
        latencyAction.addView(summaryDot, new LinearLayout.LayoutParams(dp(6), dp(6)));
        summaryLatTb = tnum(text("—", 12f, cText, fMedium));
        summaryLatTb.setPadding(dp(5), 0, 0, 0);
        latencyAction.addView(summaryLatTb);
        metricsSummaryRow.addView(text(" · ", 12f, cDim, fRegular));
        summaryActionTb = text("Измерить скорость ›", 12f, cAccentText, fMedium);
        summaryActionTb.setMinimumHeight(dp(44));
        summaryActionTb.setGravity(Gravity.CENTER);
        summaryActionTb.setPadding(dp(6),0,dp(6),0);
        summaryActionTb.setOnClickListener(v -> triggerMeasureFromHero());
        summaryActionTb.setFocusable(true);
        metricsSummaryRow.addView(summaryActionTb);
        heroCard.addView(metricsSummaryRow, lp(MATCH, WRAP, 5));

        // A2: раскрываемый контейнер (компактные плитки 38/62 без ↻ и без времени + полоска 2 dp на 6 с)
        metricsPanel = new LinearLayout(this);
        metricsPanel.setOrientation(LinearLayout.VERTICAL);

        smartTiles = new LinearLayout(this);
        smartTiles.setOrientation(LinearLayout.HORIZONTAL);
        smartTiles.setBaselineAligned(false);

        // Левая плитка (38%): Задержка (без ↻ и без времени)
        LinearLayout latTile = new LinearLayout(this);
        latTile.setOrientation(LinearLayout.VERTICAL);
        smartTiles.setBackground(tileBg(16));
        latTile.setMinimumHeight(dp(56));
        latTile.setPadding(dp(2), dp(7), dp(2), dp(7));
        latTile.setGravity(Gravity.CENTER_VERTICAL);
        latTile.setClickable(true);
        latTile.setFocusable(true);
        latTile.setOnClickListener(v -> showDelayHistory());
        latTile.setOnLongClickListener(v -> {requestLatency();return true;});
        LinearLayout latTop = new LinearLayout(this);
        latTop.setGravity(Gravity.CENTER);
        latDot = new View(this);
        GradientDrawable dotBg = new GradientDrawable();
        dotBg.setShape(GradientDrawable.OVAL);
        dotBg.setColor(cDim);
        latDot.setBackground(dotBg);
        latTop.addView(latDot, new LinearLayout.LayoutParams(dp(6), dp(6)));
        TextView latLbl = text("Задержка", 11f, cMuted, fMedium);
        latLbl.setPadding(dp(5), 0, 0, 0);
        latLbl.setSingleLine(true);
        latTop.addView(latLbl);
        latTile.addView(latTop, new LinearLayout.LayoutParams(MATCH, WRAP));

        LinearLayout latMid = new LinearLayout(this);
        latMid.setGravity(Gravity.CENTER);
        latValTb = tnum(text("—", 18, cDim, fBold));
        latValTb.setLetterSpacing(-0.02f);
        latMid.addView(latValTb);
        latUnitTb = text(" мс", 10.5f, cMuted, fMedium);
        latUnitTb.setPadding(dp(2), 0, 0, dp(2));
        latMid.addView(latUnitTb);
        latTile.addView(latMid, lp(MATCH, WRAP, 4));
        LinearLayout.LayoutParams latLp = new LinearLayout.LayoutParams(0, MATCH, 0.32f);
        smartTiles.addView(latTile, latLp);
        // Tap either speed column to start or stop the transfer.
        LinearLayout spdTile = new LinearLayout(this);
        speedTarget = spdTile;
        spdTile.setOrientation(LinearLayout.VERTICAL);
        spdTile.setMinimumHeight(dp(56));
        spdTile.setPadding(dp(1), dp(7), dp(1), dp(7));
        spdTile.setGravity(Gravity.CENTER_VERTICAL);
        spdTile.setClickable(true);
        spdTile.setFocusable(true);
        spdTile.setOnClickListener(v -> triggerMeasureFromHero());
        spdValsBox = new LinearLayout(this);
        if(speedLight!=null) speedLight.setPhase(0,false);
        speedLight=new SpeedLight();
        spdValsBox.setBackground(speedLight);
        spdDownVal = tnum(text("—", 18, cText, fBold));
        spdUpVal = tnum(text("—", 18, cText, fBold));
        spdSep = new View(this);
        spdSep.setBackgroundColor(cLine);
        spdValsBox.addView(speedColumn("↓ ", "Приём", cAccent, spdDownVal), new LinearLayout.LayoutParams(0, WRAP, 1));
        spdValsBox.addView(spdSep, new LinearLayout.LayoutParams(dp(1), dp(40)));
        spdValsBox.addView(speedColumn("↑ ", "Отдача", cUp, spdUpVal), new LinearLayout.LayoutParams(0, WRAP, 1));
        spdTile.addView(spdValsBox, lp(MATCH, WRAP, 0));

        smartTiles.addView(spdTile, new LinearLayout.LayoutParams(0, WRAP, .68f));
        metricsPanel.addView(smartTiles, new LinearLayout.LayoutParams(MATCH, WRAP));
        metricsPanel.setVisibility(View.GONE);
        heroCard.addView(metricsPanel, lp(MATCH, WRAP, 7));

        checkLine = tnum(emojiText("", 11.5f, cMuted, fMedium));
        checkLine.setGravity(Gravity.CENTER);
        heroCard.addView(checkLine, lp(MATCH, WRAP, 6));
        root.addView(heroWrap, lp(MATCH, WRAP, 8));

        // Карточка маршрутизации (компактная ~110 dp, сегменты 42 dp, 1-строчная подсказка + (i))
        LinearLayout modeCard = new LinearLayout(this);
        modeCard.setOrientation(LinearLayout.VERTICAL);
        modeCard.setBackground(glass(20));
        elevateCard(modeCard);
        modeCard.setPadding(dp(12), dp(2), dp(12), dp(3));

        LinearLayout modeHead = new LinearLayout(this);
        modeHead.setGravity(Gravity.CENTER_VERTICAL);
        modeHead.addView(sectionTitle("Маршрутизация"), new LinearLayout.LayoutParams(0, WRAP, 1));
        LinearLayout rc = new LinearLayout(this);
        rc.setGravity(Gravity.CENTER_VERTICAL);
        rc.setMinimumHeight(dp(44));
        rc.setPadding(dp(8), 0, dp(4), 0);
        ruAppsSub = text("", 12f, cMuted, fMedium);
        ruAppsSub.setPadding(dp(6), 0, 0, 0);
        rc.addView(ruAppsSub);
        Ico rcChev = new Ico(this, "chevR", cAccentText, 2f);
        LinearLayout.LayoutParams rcp = new LinearLayout.LayoutParams(dp(13), dp(13));
        rcp.leftMargin = dp(3);
        rc.addView(rcChev, rcp);
        rc.setOnClickListener(v -> showExcludedApps());
        ruChip = rc;
        modeHead.addView(rc);
        modeCard.addView(modeHead);

        modeWrap = new FrameLayout(this);
        GradientDrawable segBg = new GradientDrawable();
        segBg.setColor(cSegBg);
        segBg.setCornerRadius(dp(13));
        modeWrap.setBackground(segBg);
        modeWrap.setPadding(dp(3), dp(3), dp(3), dp(3));
        modeWrap.setClipChildren(true);
        modeWrap.setClipToPadding(true);

        modeThumb = new View(this);
        GradientDrawable thBg = new GradientDrawable();
        thBg.setColor(cSegActive);
        thBg.setCornerRadius(dp(10));
        thBg.setStroke(Math.max(1, dp(1)), cSegActiveBorder);
        modeThumb.setBackground(thBg);
        if (!dark) {
            modeThumb.setElevation(dp(2));
            modeThumb.setOutlineProvider(android.view.ViewOutlineProvider.BACKGROUND);
        }
        modeWrap.addView(modeThumb, new FrameLayout.LayoutParams(0, dp(44)));

        modeRow = new LinearLayout(this);
        modeWrap.addView(modeRow, new FrameLayout.LayoutParams(MATCH, WRAP));
        modeWrap.addOnLayoutChangeListener((v, l, t2, r, bt, ol, ot, or, ob) -> {
            if (r - l != or - ol) positionModeThumb(false);
        });
        modeCard.addView(modeWrap, lp(MATCH, WRAP, 0));

        LinearLayout modeDescRow = new LinearLayout(this);
        modeDescRow.setGravity(Gravity.CENTER_VERTICAL);
        modeDesc = text("", 12f, cDim, fRegular);
        modeDesc.setPadding(dp(4), 0, dp(4), 0);
        modeDesc.setSingleLine(true);
        modeDesc.setEllipsize(TextUtils.TruncateAt.END);
        modeDescRow.addView(modeDesc, new LinearLayout.LayoutParams(0, WRAP, 1));
        FrameLayout mw = new FrameLayout(this);
        modeMoreIco = new Ico(this, "info", cMuted, 2f);
        mw.addView(modeMoreIco, new FrameLayout.LayoutParams(dp(17), dp(17), Gravity.CENTER));
        mw.setOnClickListener(v -> { routeMore = !routeMore; render(); });
        modeMoreWrap = mw;
        modeDescRow.addView(mw, new LinearLayout.LayoutParams(dp(44), dp(44)));
        modeCard.addView(modeDescRow, lp(MATCH, WRAP, 0));

        modeMore = text("", 11.5f, cMuted, fRegular);
        modeMore.setPadding(dp(4), dp(2), dp(4), dp(2));
        modeMore.setLineSpacing(0, 1.15f);
        modeCard.addView(modeMore, lp(MATCH, WRAP, 0));
        root.addView(modeCard, lp(MATCH, WRAP, 8));

        // Серверы: заголовок, поиск, проверка задержки
        LinearLayout sh = new LinearLayout(this);
        sh.setGravity(Gravity.CENTER_VERTICAL);
        TextView st = text("Серверы", 18f, cText, fBold);
        sh.addView(st, new LinearLayout.LayoutParams(0, WRAP, 1));
        View searchBtn = iconButton("search", "Поиск сервера", false, v -> toggleSearch());
        searchBtn.setMinimumWidth(dp(44));
        searchBtn.setMinimumHeight(dp(44));
        searchBtn.setLayoutParams(new LinearLayout.LayoutParams(dp(44), dp(44)));
        sh.addView(searchBtn);
        sh.addView(hgap(4));
        LinearLayout pb = new LinearLayout(this);
        pb.setGravity(Gravity.CENTER);
        pb.setPadding(dp(12), 0, dp(13), 0);
        pb.setBackground(tileBg(99));
        pb.setMinimumHeight(dp(38));
        pb.setMinimumWidth(dp(82));
        pingBtnIco = new Ico(this, "latency", cAccentText, 2f);
        pb.addView(pingBtnIco, new LinearLayout.LayoutParams(dp(16), dp(16)));
        pingBtnText = text("", 12.5f, cText, fBold);
        pingBtnText.setPadding(dp(6), 0, 0, 0);
        pingBtnText.setMinWidth((int)Math.ceil(pingBtnText.getPaint().measureText("Обновить задержку"))+dp(6));
        pingBtnText.setGravity(Gravity.CENTER);
        pingBtnText.setSingleLine(true);
        pingBtnText.setAutoSizeTextTypeUniformWithConfiguration(10,13,1,android.util.TypedValue.COMPLEX_UNIT_SP);
        pb.addView(pingBtnText);
        pb.setOnClickListener(v -> { if (pinging) { pingCancelled = true; Probe.cancelPing(); } else pingVisible(); });
        sh.addView(pb, new LinearLayout.LayoutParams(WRAP, dp(44)));
        root.addView(sh, lp(MATCH, WRAP, 8));
        pingProgress = tnum(text("", 12f, cAccentText, fMedium));
        pingProgress.setGravity(Gravity.CENTER_VERTICAL);
        pingProgress.setPadding(dp(4), dp(4), dp(4), dp(4));
        pingProgress.setOnClickListener(v -> { if (!pinging && sortSnapshot != null) { sortSnapshot = null; lastPingResult = ""; render(); fillServers(); } });
        root.addView(pingProgress, lp(MATCH, WRAP, 0));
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

        serverBox = new ServerList();
        serverBox.setOrientation(LinearLayout.VERTICAL);
        root.addView(serverBox, lp(MATCH, WRAP, 6));

        trafficRow = new LinearLayout(this);
        trafficRow.setPadding(dp(10),dp(12),dp(10),dp(10));
        trafficLine = tnum(text("", 13, cTextSoft, fMedium));
        sessionLine = tnum(text("", 13, cTextSoft, fMedium));
        sessionLine.setGravity(Gravity.END);
        for (TextView label : new TextView[]{trafficLine, sessionLine})
            trafficRow.addView(label,new LinearLayout.LayoutParams(0, WRAP, 1));

        scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.addView(root);
        frame.addView(scroll);
        // Мягкий градиент под статус-бар: полностью прозрачен вверху экрана (scroll=0),
        // плавно проявляется при прокрутке, чтобы карточки не конфликтовали с часами.
        int[] scrimCols = dark
                ? new int[]{0xE0090D14, 0x73090D14, 0x00090D14}
                : new int[]{0xEBEAEEF5, 0x80EAEEF5, 0x00EAEEF5};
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
        if (searchRow != null && searchRow.getParent() instanceof ViewGroup && effectsAllowed()) {
            AutoTransition tr = new AutoTransition();
            tr.setDuration(200);
            if (modeWrap != null) { tr.excludeChildren(modeWrap, true); tr.excludeTarget(modeWrap, true); }
            if (modeThumb != null) tr.excludeTarget(modeThumb, true);
            TransitionManager.beginDelayedTransition((ViewGroup) searchRow.getParent(), tr);
        }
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
        if (speeding && (!on || speedSession!=DanyaVpnService.since)) stopSpeed();
        if (!on) { probeNote="";queuedLatency=false;queuedGroup=null; }
        power.syncAnimation();
        power.invalidate();
        power.setContentDescription(on ? "Выключить VPN" : wait ? "Отменить подключение" : "Включить VPN");
        if (lastRenderedState != null && lastRenderedState != DanyaVpnService.State.ON && st == DanyaVpnService.State.ON) {
            if (rimSweep != null && effectsAllowed()) rimSweep.play();
        }
        lastRenderedState = st;
        syncPillPulse(false);
        if (splitPill != null) {
            boolean split = !"full".equals(prefs.mode());
            splitPill.setVisibility(View.GONE);
            splitPill.setText(split ? "● Split-DNS · РФ напрямую" : "● Весь трафик и DNS в VPN");
        }
        if (ruAppsSub != null) {
            int exCount = prefs.excludedApps().size();
            ruAppsSub.setText(exCount == 0 ? "Исключения" : plural(exCount,"исключение","исключения","исключений"));
            if (ruChip != null) ruChip.setContentDescription(exCount == 0
                    ? "Приложения без VPN: выбрать приложения для обхода"
                    : "Приложения без VPN: " + plural(exCount, "приложение", "приложения", "приложений") + " напрямую");
        }
        String newStatus;
        switch (st) {
            case ON: newStatus = DanyaVpnService.health == DanyaVpnService.Health.OK ? (DanyaVpnService.onBackup ? "Резерв подключён" : "VPN подключён") : DanyaVpnService.healthTitle(); break;
            case CONNECTING: newStatus = "Подключаемся…"; break;
            case ERROR: newStatus = "Не подключено"; break;
            default: newStatus = "Отключено";
        }
        if (!newStatus.equals(lastStatusText)) {
            status.setText(newStatus + "  ›");
            if (!lastStatusText.isEmpty() && effectsAllowed()) {
                status.animate().cancel();
                status.setAlpha(.74f);
                status.setTranslationY(dp(2));
                status.animate().alpha(1f).translationY(0f).setDuration(160)
                        .setInterpolator(new android.view.animation.DecelerateInterpolator(2f)).start();
            } else {
                status.animate().cancel();
                status.setAlpha(1f);
                status.setTranslationY(0f);
            }
            lastStatusText = newStatus;
        }
        status.setTextColor(on && DanyaVpnService.health == DanyaVpnService.Health.FAILED ? cErr : cText);
        renderTick();
        // Выключено: инструкция и выбранный сервер — разными строками (при Авто — показываем Топ-3)
        subRow.setMinimumHeight(st == DanyaVpnService.State.ERROR ? dp(44) : 0);
        subRow.setClickable(st == DanyaVpnService.State.ERROR);
        boolean showAutoSub = !on && !wait && st != DanyaVpnService.State.ERROR && prefs.isAuto();
        String name = prefs.selectedName();
        boolean showSel = !on && !wait && st != DanyaVpnService.State.ERROR && !prefs.link().isEmpty();
        if (showAutoSub) {
            sub2.setText(autoReserveSummary("Авто: "));
        } else if (showSel) {
            String[] sf = splitFlag(name);
            String cleanName = displayServerName(!prefs.subSelected(), sf[1].isEmpty() ? name : sf[1]);
            boolean hasFlag = FlagView.parseIso(sf[0]) != null;
            sub2.setText("Выбран: " + (hasFlag ? sf[0] + " " : "") + cleanName);
        } else {
            sub2.setText("");
        }
        sub2.setVisibility(showSel || showAutoSub ? View.VISIBLE : View.GONE);

        // A2: 1-строчная сводка в покое, компактные плитки 38/62 по тапу с автоскрытием 6 с
        if (!on) {
            cancelMetricsAutoHide();
            metricsExpanded = false;
            metricsSummaryRow.setVisibility(View.GONE);
            metricsPanel.setVisibility(View.GONE);



            cancelMetricAnims();
        } else {
            long checkMs = DanyaVpnService.checkMs;
            observeDelay(DanyaVpnService.since,DanyaVpnService.checkedAt,checkMs,DanyaVpnService.health==DanyaVpnService.Health.OK);
            boolean freshProbe=probeNote.startsWith("VPN ·");
            boolean checking = probing || DanyaVpnService.health == DanyaVpnService.Health.CHECKING;
            boolean failed = DanyaVpnService.health == DanyaVpnService.Health.FAILED;
            int dotCol = probing ? cAccent : checking ? cDim : (failed || checkMs < 0) ? cErr : checkMs > 0 ? msColor(checkMs) : cDim;
            if (summaryDot.getBackground() instanceof GradientDrawable) ((GradientDrawable) summaryDot.getBackground()).setColor(dotCol);
            metricValue(summaryLatTb,!failed && checkMs>0 ? checkMs+NB+"мс" : checking ? "…" : "—");
            summaryLatTb.setTextColor(probing || freshProbe ? cAccentText : checkMs > 0 ? cText : cMuted);
            ((View)summaryLatTb.getParent()).setContentDescription("История задержки VPN, "+summaryLatTb.getText());
            ((View)latDot.getParent().getParent()).setContentDescription("История задержки VPN, "+summaryLatTb.getText());
            metricsSummaryRow.setVisibility(metricsExpanded ? View.GONE : View.VISIBLE);
            metricsPanel.setVisibility(metricsExpanded ? View.VISIBLE : View.GONE);

            // Левая плитка (38%): Задержка (без ↻ и без времени)
            if (latDot.getBackground() instanceof GradientDrawable) ((GradientDrawable) latDot.getBackground()).setColor(dotCol);
            boolean valid=checkMs>0 && !failed;
            metricValue(latValTb,valid ? Long.toString(checkMs) : checking ? "…" : "—");
            latValTb.setTextColor(probing || freshProbe ? cAccentText : valid ? cText : cMuted);
            latUnitTb.setVisibility(valid ? View.VISIBLE : View.GONE);
            drawSpeed();
        }

        // Под плитками — диагностика ошибок, ход проверок и сообщения Updater
        boolean failed = on && DanyaVpnService.health == DanyaVpnService.Health.FAILED;
        String testedAt = on && DanyaVpnService.checkedAt > 0
                ? new SimpleDateFormat("HH:mm", Locale.US).format(new Date(DanyaVpnService.checkedAt)) : "";
        String diagnostic = failed ? "Проверить связь · Подробнее  ›" : "";
        boolean showSpeedNote = on && !speeding && speedNoteKind == 3;
        String note = !diagnostic.isEmpty() ? diagnostic : !lastCheck.isEmpty() ? lastCheck :
                on && !probeNote.isEmpty() && !probeNote.startsWith("VPN ·") ? probeNote : showSpeedNote ? speedNote : "";
        if(on && speeding && diagnostic.isEmpty()) note = speedCaption();
        checkLine.setText(note);
        checkLine.setOnClickListener(failed ? v -> connectionDetails() : speeding ? v -> { stopSpeed(); render(); } : null);
        checkLine.setClickable(speeding || failed);
        checkLine.setMinHeight(speeding || failed ? dp(44) : 0);
        checkLine.setTextColor((!lastCheck.isEmpty() ? lastCheckKind == 3 : failed || speedNoteKind == 3) ? cErr : cMuted);
        checkLine.setVisibility(note.isEmpty() ? View.GONE : View.VISIBLE);

        // Маршрут: скользящая пилюля + компактные сегменты 42 dp
        if (modeRow.getChildCount() == 0) {
            for (int i = 0; i < 3; i++) {
                final String k = Prefs.MODES[i][0];
                TextView c = text(i == 0 ? "Только ИИ" : i == 1 ? "Кроме РФ" : "Всё", 13f, cText, fBold);
                c.setGravity(Gravity.CENTER);
                c.setMaxLines(1);
                c.setSingleLine(true);
                c.setMinHeight(dp(44));
                c.setOnClickListener(v -> setMode(k));
                LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, dp(44), 1);
                modeRow.addView(c, p);
            }
        }
        int activeIdx = 1;
        for (int i = 0; i < 3; i++) {
            boolean sel = Prefs.MODES[i][0].equals(prefs.mode());
            if (sel) activeIdx = i;
            TextView c = (TextView) modeRow.getChildAt(i);
            c.setTextColor(sel ? (dark ? cText : cAccentText) : cMuted);
            c.setTypeface(sel ? fBold : fMedium);
            c.setSelected(sel);
        }
        boolean animThumb = lastModeIdx >= 0 && lastModeIdx != activeIdx;
        lastModeIdx = activeIdx;
        positionModeThumb(animThumb);

        modeDesc.setText(routeText(prefs.mode()));
        if (modeMoreIco != null) modeMoreIco.setColor(routeMore ? cAccentText : cMuted);
        if (modeMoreWrap != null) modeMoreWrap.setContentDescription(routeMore ? "Скрыть подробности режима" : "Подробнее о режиме");
        modeMore.setText(routeMore ? routeDetails(prefs.mode()) : "");
        modeMore.setVisibility(routeMore ? View.VISIBLE : View.GONE);

        pingBtnText.setText(pinging ? pingProgressText(pingDone,pingCount) : "Обновить задержку");
        ((View) pingBtnText.getParent()).setContentDescription(pinging ? "Остановить проверку задержки" : "Проверить задержку серверов");
        pingBtnIco.set(pinging ? "x" : "latency");
        syncMeasurementMotion(effectsAllowed());
        String pp = pinging ? "" : lastPingResult;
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
        String key = on ? "on" + DanyaVpnService.health + java.util.Objects.hashCode(DanyaVpnService.serverLink) : "off";
        if (!key.equals(serverBox.getTag())) { serverBox.setTag(key); fillServers(); }
    }

    private void positionModeThumb(boolean animate) {
        if (modeWrap == null || modeThumb == null) return;
        int innerW = modeWrap.getWidth() - modeWrap.getPaddingLeft() - modeWrap.getPaddingRight();
        if (innerW <= 0) {
            modeWrap.post(() -> positionModeThumb(false));
            return;
        }
        int segW = innerW / 3;
        int segH = dp(44);
        ViewGroup.LayoutParams lp = modeThumb.getLayoutParams();
        if (lp.width != segW || lp.height != segH) {
            lp.width = segW;
            lp.height = segH;
            modeThumb.setLayoutParams(lp);
        }
        float targetX = Math.max(0, lastModeIdx) * segW;
        if (animate && effectsAllowed()) {
            modeThumb.animate().translationX(targetX).setDuration(160)
                    .setInterpolator(new android.view.animation.DecelerateInterpolator(1.7f)).start();
        } else {
            modeThumb.animate().cancel();
            modeThumb.setTranslationX(targetX);
        }
    }

    private void syncPillPulse(boolean on) {
        if (!on || !effectsAllowed()) {
            if (pillPulseAnim != null && pillPulseAnim.isRunning()) pillPulseAnim.pause();
            if (summaryDot != null) summaryDot.setAlpha(1f);
            if (splitPill != null) splitPill.setAlpha(1f);
            return;
        }
        if (pillPulseAnim == null) {
            pillPulseAnim = ValueAnimator.ofFloat(0f, 1f);
            pillPulseAnim.setDuration(2200);
            pillPulseAnim.setRepeatCount(ValueAnimator.INFINITE);
            pillPulseAnim.setRepeatMode(ValueAnimator.REVERSE);
            pillPulseAnim.setInterpolator(new android.view.animation.AccelerateDecelerateInterpolator());
            pillPulseAnim.addUpdateListener(a -> {
                float t = (float) a.getAnimatedValue();
                if (summaryDot != null) summaryDot.setAlpha(0.65f + 0.35f * t);
                if (splitPill != null) splitPill.setAlpha(0.86f + 0.14f * t);
            });
        }
        if (!pillPulseAnim.isStarted()) pillPulseAnim.start();
        else if (pillPulseAnim.isPaused()) pillPulseAnim.resume();
    }

    private final Runnable measurementFrame=new Runnable(){
        public void run(){
            if(!pulseRunning)return;
            if(!effectsAllowed() || (!probing && !pinging)){syncMeasurementMotion(false);return;}
            float t=(android.os.SystemClock.uptimeMillis()%1250L)/1250f;
            pulsePosition=8*t-2;
            if(pinging)for(DelayBars bars:visibleBars)
                if(measuringLinks.contains(bars.link) && bars.getGlobalVisibleRect(visibleArea))bars.invalidate();
            if(probing){
                float scale=1f+.55f*(float)Math.pow(Math.sin(Math.PI*t),2);
                View dot=metricsExpanded?latDot:summaryDot;dot.setScaleX(scale);dot.setScaleY(scale);
            }
            ui.postDelayed(this,42);
        }
    };
    private void syncMeasurementMotion(boolean allowed){
        boolean start=allowed && (pinging || probing);
        if(start==pulseRunning)return;
        pulseRunning=start;
        ui.removeCallbacks(measurementFrame);
        if(start)ui.post(measurementFrame);
        else {
            for(DelayBars bars:visibleBars)bars.invalidate();
            if(summaryDot!=null){summaryDot.setScaleX(1);summaryDot.setScaleY(1);}
            if(latDot!=null){latDot.setScaleX(1);latDot.setScaleY(1);}
        }
    }

    private void metricValue(TextView view,String value){
        if(value.contentEquals(view.getText()))return;
        view.animate().cancel();
        boolean ease=effectsAllowed() && view.isShown() && view.length()>0 && !value.equals("—");
        view.setText(value);
        view.setTranslationY(ease ? dp(2) : 0);
        view.setAlpha(ease ? .84f : 1f);
        if(ease)view.animate().translationY(0).alpha(1).setDuration(125)
                .setInterpolator(new android.view.animation.DecelerateInterpolator()).start();
    }

    // A single gradient moves underneath both columns. No blinking text or looping shimmer.
    private final class SpeedLight extends Drawable {
        final Paint paint=new Paint(Paint.ANTI_ALIAS_FLAG);
        final Matrix transform=new Matrix();
        final RadialGradient down=new RadialGradient(0,0,1,(cAccent&0xffffff)|0x39000000,cAccent&0xffffff,Shader.TileMode.CLAMP);
        final RadialGradient up=new RadialGradient(0,0,1,(cUp&0xffffff)|0x41000000,cUp&0xffffff,Shader.TileMode.CLAMP);
        int phase;
        float center=.25f,amount;
        ValueAnimator travel;
        void setPhase(int next,boolean animate){
            if(phase==next && animate)return;
            if(travel!=null){travel.cancel();travel=null;}
            phase=next;
            float end=next==0?center:next==1?.25f:.75f,opacity=next==0?0:1;
            if(!animate){center=end;amount=opacity;invalidateSelf();return;}
            float from=center,start=amount;
            travel=ValueAnimator.ofFloat(0,1);
            travel.setDuration(next==2?310:180);
            travel.setInterpolator(new android.view.animation.AccelerateDecelerateInterpolator());
            travel.addUpdateListener(a->{
                float t=(float)a.getAnimatedValue();
                center=from+(end-from)*t;amount=start+(opacity-start)*t;invalidateSelf();
            });
            travel.start();
        }
        @Override public void draw(Canvas canvas){
            Rect b=getBounds();
            if(amount<=0 || b.isEmpty())return;
            float x=b.left+b.width()*center,y=b.exactCenterY();
            transform.setScale(b.width()*.36f,b.height()*.82f);
            transform.postTranslate(x,y);
            float mix=Math.max(0,Math.min(1,(center-.25f)*2));
            if(mix<1)wash(canvas,b,down,1-mix);
            if(mix>0)wash(canvas,b,up,mix);
        }
        void wash(Canvas canvas,Rect b,RadialGradient shader,float weight){
            shader.setLocalMatrix(transform);
            paint.setShader(shader);paint.setAlpha(Math.round(255*weight*amount));
            canvas.drawRoundRect(b.left,b.top,b.right,b.bottom,dp(11),dp(11),paint);
        }
        @Override public void setAlpha(int a){}
        @Override public void setColorFilter(android.graphics.ColorFilter f){}
        @Override public int getOpacity(){return android.graphics.PixelFormat.TRANSLUCENT;}
    }
    private void renderTick() {
        if (sub == null) return;
        DanyaVpnService.State st = DanyaVpnService.state;
        boolean on = st == DanyaVpnService.State.ON;
        if (st == DanyaVpnService.State.ERROR) {
            subFlag.setVisibility(View.GONE);
            sub.setTextColor(cErr);
            sub.setText(issueTitle(DanyaVpnService.message) + "  ›");
        } else if (on) {
            sub.setTextColor(cMuted);
            long s = (System.currentTimeMillis() - DanyaVpnService.since) / 1000;
            String up = s >= 3600 ? String.format(Locale.US, "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String.format(Locale.US, "%02d:%02d", s / 60, s % 60);
            if (DanyaVpnService.autoConnected) {
                subFlag.setVisibility(View.GONE);
                sub.setText("Авто · Быстрейший · в сети " + up);
            } else {
                String srv = DanyaVpnService.serverHost;
                if (srv != null && !srv.isEmpty()) {
                    String[] f = splitFlag(srv);
                    String cleanSrv = displayServerName(!prefs.subSelected(), f[1].isEmpty() ? srv : f[1]);
                    if (FlagView.parseIso(f[0]) != null) {
                        subFlag.setFlag(f[0], dark);
                        subFlag.setVisibility(View.VISIBLE);
                        sub.setText(cleanSrv + " · " + up);
                    } else {
                        subFlag.setVisibility(View.GONE);
                        sub.setText(cleanSrv + " · " + up);
                    }
                } else {
                    subFlag.setVisibility(View.GONE);
                    sub.setText("в сети " + up);
                }
            }
            if (DanyaVpnService.autoConnected && !DanyaVpnService.activeAutoNames.isEmpty()) {
                sub2.setText(autoReserveSummary("Резерв Топ-3: "));
                sub2.setVisibility(View.VISIBLE);
            }
        } else if (st == DanyaVpnService.State.CONNECTING) {
            sub.setTextColor(cMuted);
            String nm = prefs.selectedName();
            String[] f = splitFlag(nm);
            String cleanNm = displayServerName(!prefs.subSelected(), f[1].isEmpty() ? nm : f[1]);
            if (FlagView.parseIso(f[0]) != null) {
                subFlag.setFlag(f[0], dark);
                subFlag.setVisibility(View.VISIBLE);
                sub.setText(cleanNm);
            } else {
                subFlag.setVisibility(View.GONE);
                sub.setText(cleanNm);
            }
        } else {
            subFlag.setVisibility(View.GONE);
            sub.setTextColor(cMuted);
            sub.setText(prefs.link().isEmpty() ? "Нет сервера — нажмите ＋ вверху" : "Нажмите, чтобы включить VPN");
        }
        long month = prefs.monthBytes() + DanyaVpnService.unsavedBytes();
        trafficLine.setText(traffic("За месяц  ",size(month)));
        sessionLine.setText(on ? traffic("Сеанс  ",size(DanyaVpnService.sessionBytes())) : "");
        sessionLine.setVisibility(on ? View.VISIBLE : View.GONE);
    }

    /** Короткое пояснение к маршруту. */
    private static String routeText(String mode) {
        switch (mode) {
            case "ai": return "ИИ и заблокированное — через VPN";
            case "full": return "Весь интернет — через VPN";
            default: return "РФ напрямую, остальное — через VPN";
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

    /** Убирает дублирующийся префикс DanyaVPN в отображаемом имени своих серверов (Prefs не меняются). */
    private static String formatOwnDisplayName(String name) {
        String s = name == null ? "" : name.trim();
        if (s.toLowerCase(Locale.ROOT).startsWith("danyavpn")) {
            int i = "DanyaVPN".length();
            while (i < s.length()) {
                char ch = s.charAt(i);
                if (ch == ' ' || ch == '·' || ch == '•' || ch == '-' || ch == '—' || ch == '–' || ch == ':' || ch == '|') i++;
                else break;
            }
            s = s.substring(i);
        }
        s = s.replaceAll("(?i)\\s*\\(резерв\\)\\s*$", " · резерв");
        s = s.replaceAll("\\s{2,}", " ").trim();
        return s.isEmpty() ? (name == null ? "" : name.trim()) : s;
    }

    private static String displayServerName(boolean isOwn, String name) {
        String raw = name == null ? "" : name;
        if (isOwn || raw.trim().toLowerCase(Locale.ROOT).startsWith("danyavpn")) {
            return formatOwnDisplayName(raw);
        }
        return raw;
    }

    private boolean matches(Prefs.Server s, String groupTitle) {
        if (query.isEmpty()) return true;
        String q = query.toLowerCase(Locale.ROOT);
        String[] f = splitFlag(s.name);
        String hay = (s.name + " " + formatOwnDisplayName(f[1]) + " " + groupTitle + " " + country(flagCode(f[0])) + " " + describe(s.link)).toLowerCase(Locale.ROOT);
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
        if (trafficRow.getParent() instanceof ViewGroup) ((ViewGroup) trafficRow.getParent()).removeView(trafficRow);
        List<String> groups = new ArrayList<>(prefs.groupOrder());
        if (viewedGroup == null || !groups.contains(viewedGroup)) {
            viewedGroup = groups.isEmpty() ? null : groups.get(0);
            for (Prefs.Sub entry : prefs.subs()) for (Prefs.Server node : entry.servers)
                if (prefs.subSelected() && node.link.equals(prefs.link())) viewedGroup = entry.id;
        }
        Map<String, Long> pings = prefs.pings();
        Set<String> favs = prefs.favorites();
        String cur = DanyaVpnService.onBackup && DanyaVpnService.state==DanyaVpnService.State.ON ? DanyaVpnService.serverLink : prefs.link();
        boolean autoSel = prefs.isAuto();
        boolean subSel = prefs.subSelected();
        boolean searching = !query.isEmpty();
        List<Prefs.Server> own = prefs.servers();
        java.util.Map<String, View> cards = new java.util.HashMap<>(); // id группы → карточка (порядок — groupOrder)
        if (!own.isEmpty() && (searching || "own".equals(viewedGroup))) {
            boolean selHere = !subSel && !autoSel;
            List<Prefs.Server> shown = new ArrayList<>();
            for (Prefs.Server s : ordered(own, pings, favs)) if (matches(s, "DanyaVPN")) shown.add(s);
            if (!searching || !shown.isEmpty()) {
                LinearLayout card = groupCard();
                if (searching && own.size() == 1 && shown.size() == 1) {
                    Prefs.Server s = shown.get(0);
                    LinearLayout line = new LinearLayout(this);
                    line.setGravity(Gravity.CENTER_VERTICAL);
                    View row = serverRow(s, selHere && s.link.equals(cur), pings.get(s.link), favs.contains(s.link), true);
                    row.setOnClickListener(v -> selectOwn(0));
                    row.setOnLongClickListener(v -> { serverMenu(v, 0); return true; });
                    line.addView(row, new LinearLayout.LayoutParams(0, WRAP, 1));
                    line.addView(iconButton("dots", "Действия с группой DanyaVPN", false, v -> groupSheet("own")));
                    card.addView(line);
                } else {
            boolean col = false;
                    String ownMeta = formatGroupMeta(own, pings, plural(own.size(), "сервер", "сервера", "серверов"));
                if (searching) card.addView(groupHeader("own", "DanyaVPN", own.size(), ownMeta, false, v -> {}, v -> groupSheet("own")));
                else if (ownMeta.startsWith("Проверено")) card.addView(text(ownMeta,12,cMuted,fMedium),lp(MATCH,WRAP,6));
                    if (!col) for (Prefs.Server s : shown) {
                        final int idx = own.indexOf(s);
                        View row = serverRow(s, selHere && s.link.equals(cur), pings.get(s.link), favs.contains(s.link), true);
                        row.setOnClickListener(v -> selectOwn(idx));
                        row.setOnLongClickListener(v -> { serverMenu(v, idx); return true; });
                        card.addView(row);
                    }
                }
                cards.put("own", card);
            }
        }
        for (Prefs.Sub sb : prefs.subs()) {
            if (!searching && !sb.id.equals(viewedGroup)) continue;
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
            if (!left.isEmpty()) subline.append(" · ").append(left);
            List<Prefs.Server> shown = new ArrayList<>();
            for (Prefs.Server s : ordered(sb.servers, pings, favs)) if (matches(s, title)) shown.add(s);
            if (searching && shown.isEmpty()) continue;
            LinearLayout card = groupCard();
            boolean col = false;
            String subMeta = formatGroupMeta(sb.servers, pings, subline.toString());
            if (searching) card.addView(groupHeader(sb.id, title, sb.servers.size(), subMeta, false, v -> {}, v -> groupSheet(sb.id)));
            else {
                TextView meta = text(subMeta,12,cMuted,fMedium);
                meta.setPadding(dp(10),dp(8),dp(10),dp(6));
                card.addView(meta);
            }
            if (!col) for (Prefs.Server s : shown) {
                View row = serverRow(s, selHere && s.link.equals(cur), pings.get(s.link), favs.contains(s.link), false);
                row.setOnClickListener(v -> selectLink(s.link));
                row.setOnLongClickListener(v -> { subServerMenu(v, s); return true; });
                card.addView(row);
            }
            cards.put(sb.id, card);
        }
        for (String g : prefs.groupOrder()) {
            View c = cards.get(g);
            if (c != null) {
                if (!searching) {
                    LinearLayout group = (LinearLayout)c;
                    addTabs(group,groups);
                    group.addView(divider());
                    group.addView(trafficRow,lp(MATCH,WRAP,0));
                }
                serverBox.addView(c, lp(MATCH, WRAP, serverBox.getChildCount() == 0 ? 0 : 10));
            }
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
        elevateCard(c);
        c.setPadding(dp(6), dp(6), dp(6), dp(6));
        return c;
    }

    /** Динамический статус группы по результатам проверки пинга (как в Windows 2.5.2). */
    private static String formatGroupMeta(List<Prefs.Server> list, Map<String, Long> pings, String subline) {
        boolean hasAnyPing = false;
        int ok = 0, known = 0;
        for (Prefs.Server srv : list) {
            Long ms = pings.get(srv.link);
            if (ms != null) {
                hasAnyPing = true; known++;
                if (ms > 0) ok++;
            }
        }
        if (!hasAnyPing || list.isEmpty()) return subline;
        int total = list.size();
        String status;
        if (known < total) status = "Проверено " + known + " из " + total + " · ответили " + ok;
        else status = "Ответили " + ok + " из " + total;
        int bar = subline.indexOf(" · ");
        if (bar >= 0) {
            String extra = subline.substring(bar + 3).trim();
            if (!extra.isEmpty()) return status + " · " + extra;
        }
        return status;
    }

    /**
     * Шапка группы «Без букв»: название, бейдж-счётчик, динамический статус, меню, стрелка.
     * Нажатие на шапку раскрывает группу; меню — отдельная кнопка и группу не раскрывает.
     */
    private View groupHeader(String groupId, String title, int count, String metaText, boolean collapsed,
                             View.OnClickListener toggle, View.OnClickListener menu) {
        LinearLayout h = new LinearLayout(this);
        h.setGravity(Gravity.CENTER_VERTICAL);
        h.setPadding(dp(12), dp(8), 0, dp(8));
        LinearLayout mid = new LinearLayout(this);
        mid.setOrientation(LinearLayout.VERTICAL);
        mid.setPadding(0, 0, dp(4), 0);
        LinearLayout titleRow = new LinearLayout(this);
        titleRow.setOrientation(LinearLayout.HORIZONTAL);
        titleRow.setGravity(Gravity.CENTER_VERTICAL);
        TextView t = text(title, 15, cText, fBlack);
        t.setSingleLine(true);
        t.setEllipsize(TextUtils.TruncateAt.END);
        titleRow.addView(t);
        TextView cnt = tnum(text(String.valueOf(count), 11f, cMuted, fMedium));
        cnt.setPadding(dp(7), dp(1), dp(7), dp(1));
        GradientDrawable cntBg = new GradientDrawable();
        cntBg.setColor(cCountBg);
        cntBg.setCornerRadius(dp(6));
        cnt.setBackground(cntBg);
        LinearLayout.LayoutParams cntLp = new LinearLayout.LayoutParams(WRAP, WRAP);
        cntLp.leftMargin = dp(8);
        titleRow.addView(cnt, cntLp);
        mid.addView(titleRow);
        boolean busy = pinging && (groupId.equals(pingingGroup) || "all".equals(pingingGroup));
        String meta = busy ? "Проверяю задержку…" : metaText;
        TextView s = tnum(text(meta, 12f, busy ? cAccentText : cMuted, busy ? fMedium : fRegular));
        s.setMaxLines(2);
        s.setLineSpacing(0, 1.15f);
        s.setEllipsize(TextUtils.TruncateAt.END);
        mid.addView(s, lp(WRAP, WRAP, 2));
        h.addView(mid, new LinearLayout.LayoutParams(0, WRAP, 1));
        View m = iconButton("dots", "Действия с группой " + title, false, menu);
        m.setMinimumWidth(dp(40));
        m.setMinimumHeight(dp(40));
        m.setLayoutParams(new LinearLayout.LayoutParams(dp(40), dp(40)));
        h.addView(m);
        Ico chev = new Ico(this, collapsed ? "chevR" : "chevD", cMuted, 2.2f);
        chev.setPadding(dp(10), dp(12), dp(10), dp(12));
        chev.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        h.addView(chev, new LinearLayout.LayoutParams(dp(36), dp(40)));
        h.setOnClickListener(toggle);
        h.setContentDescription(title + ", " + count + ", " + meta + (collapsed ? ", свёрнуто" : ", раскрыто"));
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
        box.addView(sheetItem("latency", "Измерить задержку",
                busy ? ("all".equals(pingingGroup) ? "Идёт проверка всех серверов — дождитесь окончания" : "Уже идёт проверка — дождитесь окончания")
                        : (links.size() > 1 ? "Для всех серверов группы" : null),
                false, !busy, v -> { d.dismiss(); ping(links, id); }));
        if (!own) {
            box.addView(sheetItem("refresh", "Обновить подписку", "Загрузить свежий список серверов", false, true, v -> { d.dismiss(); refreshSub(id); }));
            box.addView(sheetItem("edit", "Переименовать", null, false, true, v -> { d.dismiss(); renameSub(id); }));
        }
        List<String> o = prefs.groupOrder();
        int i = o.indexOf(id);
        if (i > 0) box.addView(sheetItem("moveUp", "Переместить вверх", null, false, true, v -> { d.dismiss(); prefs.moveGroup(id, -1); fillServers(); }));
        if (i >= 0 && i < o.size() - 1) box.addView(sheetItem("moveDown", "Переместить вниз", null, false, true, v -> { d.dismiss(); prefs.moveGroup(id, 1); fillServers(); }));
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
    private void dragSheet(Dialog d,LinearLayout box) {
        box.setOnTouchListener(new View.OnTouchListener(){
            float origin;
            public boolean onTouch(View v,MotionEvent e){
                View panel=d.getWindow().getDecorView();
                int action=e.getActionMasked();
                if(action==MotionEvent.ACTION_DOWN){
                    panel.animate().cancel();origin=e.getRawY()-panel.getTranslationY();
                    v.getParent().requestDisallowInterceptTouchEvent(true);
                }
                float dy=Math.max(0,e.getRawY()-origin);
                if(action==MotionEvent.ACTION_MOVE && effectsAllowedForSheet())panel.setTranslationY(dy);
                if(action==MotionEvent.ACTION_UP || action==MotionEvent.ACTION_CANCEL){
                    v.getParent().requestDisallowInterceptTouchEvent(false);
                    boolean close=action==MotionEvent.ACTION_UP && dy>Math.min(dp(98),panel.getHeight()*.25f);
                    if(!effectsAllowedForSheet()){panel.setTranslationY(0);if(close)d.dismiss();}
                    else panel.animate().translationY(close?panel.getHeight():0).alpha(1f).setDuration(160)
                        .setInterpolator(new android.view.animation.DecelerateInterpolator(1.7f))
                        .withEndAction(()->{if(close && d.isShowing())d.dismiss();}).start();
                }
                return true;
            }
        });
    }
    private boolean effectsAllowedForSheet(){
        PowerManager pm=getSystemService(PowerManager.class);
        return foreground && orbitMotion && animatorsEnabled() && (pm==null || (pm.isInteractive() && !pm.isPowerSaveMode()));
    }

    private Object[] sheet(String title, String info) {
        return sheet(title, info, false);
    }

    private Object[] sheet(String title, String info, boolean closeButton) {
        Dialog d = new Dialog(this);
        if(effectsAllowed())d.setOnShowListener(ignore->{
            View sheetView=d.getWindow().getDecorView();
            sheetView.setTranslationY(dp(14));sheetView.setAlpha(.72f);
            sheetView.animate().translationY(0f).alpha(1f).setDuration(180)
                .setInterpolator(new android.view.animation.DecelerateInterpolator(1.7f)).start();
        });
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
        dragSheet(d,box);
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
        ic.setPadding(dp(8), dp(8), dp(8), dp(8));
        GradientDrawable ib = new GradientDrawable();
        ib.setCornerRadius(dp(11));
        ib.setColor(danger ? (cErr & 0x00FFFFFF) | 0x1F000000 : (dark ? 0x0FFFFFFF : 0x09000000));
        ic.setBackground(ib);
        o.addView(ic, new LinearLayout.LayoutParams(dp(36), dp(36)));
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
        if (serverBox != null && effectsAllowed()) {
            AutoTransition tr = new AutoTransition();
            tr.setDuration(200);
            TransitionManager.beginDelayedTransition(serverBox, tr);
        }
        prefs.collapsed(g, !prefs.collapsed(g));
        fillServers();
    }

    static String plural(int n, String one, String few, String many) {
        int m10 = n % 10, m100 = n % 100;
        String w = m10 == 1 && m100 != 11 ? one : m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14) ? few : many;
        return n + " " + w;
    }

    /**
     * Строка сервера: флаг, название, протокол; справа — «● Подключён» (без яркой плашки)
     * и спокойный серый пинг. Активная строка получает мягкий тинт, рамку и левую полоску 3 dp.
     */
    private View serverRow(Prefs.Server s, boolean sel, Long ms, boolean fav, boolean isOwn) {
        FrameLayout wrap = new FrameLayout(this);
        wrap.setMinimumHeight(dp(52));
        if (sel) {
            int fill=dark ? 0x10FFFFFF : 0x0B000000;
            wrap.setBackgroundColor(fill);
            if(animateSelection && effectsAllowed()){
                android.animation.ObjectAnimator tint=android.animation.ObjectAnimator.ofArgb(wrap,"backgroundColor",dark?0x28FFFFFF:0x20000000,fill);
                tint.setDuration(190);tint.start();
            }
        }
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(dp(12), dp(8), dp(10), dp(8));
        row.setMinimumHeight(dp(52));
        String[] f = splitFlag(s.name);
        FlagView flag = new FlagView(this, f[0], dark);
        LinearLayout.LayoutParams fp = new LinearLayout.LayoutParams(dp(24), dp(16));
        fp.rightMargin = dp(12);
        row.addView(flag, fp);
        LinearLayout mid = new LinearLayout(this);
        mid.setOrientation(LinearLayout.VERTICAL);
        String d = describe(s.link);
        // «Стокгольм #1 | Vless» — протокол и так написан строкой ниже, в названии он лишний
        String nm = f[1];
        int bar = nm.lastIndexOf('|');
        if (bar > 0 && d.toLowerCase().startsWith(nm.substring(bar + 1).trim().toLowerCase())) nm = nm.substring(0, bar).trim();
        nm = displayServerName(isOwn, nm);
        if (nm.isEmpty()) nm = "Сервер";
        LinearLayout nl = new LinearLayout(this);
        nl.setGravity(Gravity.CENTER_VERTICAL);
        if (fav) {
            Ico star = new Ico(this, "star", cWarn, 1.8f);
            LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(dp(14), dp(14));
            sp.rightMargin = dp(5);
            nl.addView(star, sp);
        }
        TextView n = text(nm, 14.5f, cText, sel ? fBold : fMedium);
        n.setSingleLine(true);
        n.setEllipsize(TextUtils.TruncateAt.END);
        nl.addView(n, new LinearLayout.LayoutParams(0, WRAP, 1));
        mid.addView(nl);
        mid.addView(text(d, 12, cDim, fRegular), lp(WRAP, WRAP, 2));
        row.addView(mid, new LinearLayout.LayoutParams(0, WRAP, 1));
        boolean connected = DanyaVpnService.health == DanyaVpnService.Health.OK && DanyaVpnService.state == DanyaVpnService.State.ON && s.link.equals(DanyaVpnService.serverLink);
        String msT = ms == null ? "—" : ms < 0 ? "Нет" : ms + NB + "мс";
        TextView m = tnum(text(msT, ms != null && ms < 0 ? 12f : 12.5f,
                ms != null && ms < 0 ? cDim : cMuted, fMedium));
        row.addView(quality(ms, m, s.link));
        wrap.addView(row, new FrameLayout.LayoutParams(MATCH, WRAP, Gravity.CENTER_VERTICAL));
        wrap.setOnTouchListener((v, e) -> {
            if (!effectsAllowed()) { v.animate().cancel(); v.setScaleX(1f); v.setScaleY(1f); return false; }
            int act = e.getActionMasked();
            if (act == MotionEvent.ACTION_DOWN) {
                v.animate().scaleX(0.982f).scaleY(0.982f).setDuration(100).start();
            } else if (act == MotionEvent.ACTION_UP || act == MotionEvent.ACTION_CANCEL) {
                v.animate().scaleX(1f).scaleY(1f).setDuration(140)
                        .setInterpolator(new android.view.animation.DecelerateInterpolator(2f)).start();
            }
            return false;
        });
        wrap.setContentDescription(nm + ", " + d + (connected ? ", подключён" : sel ? ", выбран" : "") + (msT.isEmpty() ? "" : ", " + msT));
        return wrap;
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
        if (i < 0 || (!DanyaVpnService.onBackup && !prefs.isAuto() && i == prefs.selected() && !prefs.subSelected())) return;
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
    private boolean animateSelection;
    private void afterSelect() {
        animateSelection=effectsAllowed();
        cancelMetricsAutoHide();
        metricsExpanded = false;
        speedDown = -1; speedUp = -1; lastCheck = ""; speedNote = "";
        if (scroll != null) scrollY = scroll.getScrollY();
        if (DanyaVpnService.state == DanyaVpnService.State.ON) {
            if (power != null) power.triggerReconnect();
            if (rimSweep != null && effectsAllowed()) rimSweep.play();
        }
        fillServers();
        animateSelection=false;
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
        if(effectsAllowed())d.setOnShowListener(ignore->{
            View sheetView=d.getWindow().getDecorView();
            sheetView.setTranslationY(dp(14));sheetView.setAlpha(.72f);
            sheetView.animate().translationY(0f).alpha(1f).setDuration(180)
                .setInterpolator(new android.view.animation.DecelerateInterpolator(1.7f)).start();
        });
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
        dragSheet(d,box);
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

    @Override protected void onDestroy() {
        syncMeasurementMotion(false);
        ui.removeCallbacks(clearProbe);
        queuedGroup=null;
        queuedLatency=false;
        if (speeding) { stopSpeed(); metricsExpanded=false; }
        super.onDestroy();
    }

    private void toggle() {
        DanyaVpnService.State st = DanyaVpnService.state;
        if (st == DanyaVpnService.State.ON || st == DanyaVpnService.State.CONNECTING) {
            cancelMetricsAutoHide();
            metricsExpanded = false;
            DanyaVpnService.stop(this);
            return;
        }
        speedDown = -1; speedUp = -1; lastCheck = ""; speedNote = "";
        Intent ask = VpnService.prepare(this);
        if (ask != null) startActivityForResult(ask, REQ_VPN);
        else DanyaVpnService.start(this);
    }

    private void beginHeroTransition() {
        if (!effectsAllowed() || heroWrap == null || !(heroWrap.getParent() instanceof ViewGroup)) return;
        android.transition.TransitionSet tr=new android.transition.TransitionSet();
        tr.addTransition(new android.transition.ChangeBounds()).addTransition(new android.transition.Fade());
        tr.setDuration(190);
        tr.setInterpolator(new android.view.animation.DecelerateInterpolator(1.7f));
        if (modeWrap != null) tr.excludeChildren(modeWrap, true);
        if (modeWrap != null) tr.excludeTarget(modeWrap, true);
        if (modeThumb != null) tr.excludeTarget(modeThumb, true);
        TransitionManager.beginDelayedTransition((ViewGroup) heroWrap.getParent(), tr);
    }

    private void cancelMetricsAutoHide() {
        ui.removeCallbacks(hideMetricsTask);
    }

    private void scheduleMetricsAutoHide() {
        cancelMetricsAutoHide();
        if (foreground && metricsExpanded && !speeding && !probing)
            ui.postDelayed(hideMetricsTask, METRICS_HIDE_MS);
    }
    private void collapseMetrics(boolean animate) {
        cancelMetricsAutoHide();
        if (!metricsExpanded) return;
        metricsExpanded = false;
        if (animate) beginHeroTransition();
        render();
    }

    private static boolean sameConnection(long session) {
        return DanyaVpnService.state==DanyaVpnService.State.ON && DanyaVpnService.since==session;
    }

    private void requestLatency() {
        if (DanyaVpnService.state!=DanyaVpnService.State.ON || probing) return;
        if (pinging) { Toast.makeText(this,"Идёт проверка серверов",Toast.LENGTH_SHORT).show(); return; }
        if (speeding) {
            queuedLatency=true;
            render();
            return;
        }
        final long session=DanyaVpnService.since;
        final long previous=DanyaVpnService.checkedAt;
        cancelMetricsAutoHide();
        ui.removeCallbacks(clearProbe);
        probing=true;
        probeNote="";
        render();
        new Thread(()->{
            try {
                if (sameConnection(session)) DanyaVpnService.checkNowSync(true);
            } catch (RuntimeException ignored) {
                // A missing result is reported below, never reuse the old value.
            } finally {
                ui.post(()->{
                    probing=false;
                    probeNote="";
                    if (isDestroyed()) return;
                    if (sameConnection(session)) {
                        boolean fresh=DanyaVpnService.checkedAt>previous && DanyaVpnService.checkMs>0;
                        probeNote=fresh ? "VPN · "+DanyaVpnService.checkMs+" мс" : "Нет нового замера · повторите";
                        if(fresh && foreground){
                            TextView result=metricsExpanded?latValTb:summaryLatTb;
                            result.announceForAccessibility(probeNote);
                            result.setTextColor(cAccentText);
                        }
                        ui.postDelayed(clearProbe,1300);
                        scheduleMetricsAutoHide();
                    }
                    render();
                    runQueuedGroup(session);
                });
            }
        },"danya-latency").start();
    }

    private void runQueuedGroup(long session){
        Runnable pending=queuedGroup;
        queuedGroup=null;
        if (pending!=null && sameConnection(session) && foreground) pending.run();
    }

    private static String rate(double value, boolean active){
        if (value<0 || !Double.isFinite(value)) return active ? "…" : "—";
        return value>0 && value<1 ? "<1" : Long.toString(Math.round(value));
    }

    private String speedCaption(){
        if (speedToken!=null && speedToken.isCancelled()) return "Останавливаю…";
        String phase=speedPhase==2 ? "↑ Отдача" : speedPhase==1 ? "↓ Приём" : "Подготовка";
        return phase+(queuedLatency ? " · пинг следом" : "")+" · Стоп";
    }

    private void drawSpeed(){
        boolean down=speeding && speedPhase==1, up=speeding && speedPhase==2;
        metricValue(spdDownVal,rate(speedDown,down));
        metricValue(spdUpVal,rate(speedUp,up));
        spdDownVal.setTextColor(speedDown>=0 || down ? cText : cMuted);
        spdUpVal.setTextColor(speedUp>=0 || up ? cText : cMuted);
        speedTarget.setContentDescription(speeding ? "Остановить замер скорости" : "Измерить скорость");
        int phase=speeding ? speedPhase : 0;
        speedLight.setPhase(phase,effectsAllowed());
    }

    private void stopSpeed(){
        ViaVpn.CancelToken token=speedToken;
        if (token==null || token.isCancelled()) return;
        token.cancel();
    }

    private void triggerMeasureFromHero() {
        if (DanyaVpnService.state!=DanyaVpnService.State.ON) return;
        if (speeding) { stopSpeed();render();return; }
        if (probing || pinging) {
            Toast.makeText(this,"Сначала дождитесь проверки задержки",Toast.LENGTH_SHORT).show();
            return;
        }
        cancelMetricsAutoHide();
        if (!metricsExpanded) { beginHeroTransition();metricsExpanded=true; }
        lastCheck="";probeNote="";speedNote="";speedNoteKind=0;
        final long session=DanyaVpnService.since;
        final boolean precise=jade().getBoolean("precise",false);
        final ViaVpn.CancelToken token=new ViaVpn.CancelToken();
        speedSession=session;
        speedToken=token;
        speedPhase=0;
        speedDown=speedUp=-1;
        speeding=true;
        render();
        new Thread(()->{
            double[] result={-1,-1};
            Probe.speeding=true;
            try {
                if (!token.isCancelled() && sameConnection(session) && DanyaVpnService.health!=DanyaVpnService.Health.OK)
                    DanyaVpnService.checkNowSync(true);
                if (!token.isCancelled() && sameConnection(session)) {
                    ui.post(()->updateSpeed(token,session,1,-1,-1));
                    result=Probe.speed(precise,token,(phase,down,up,progress)->{
                        if (!sameConnection(session)) { token.cancel();return; }
                        ui.post(()->updateSpeed(token,session,phase,down,up));
                    });
                }
            } catch (RuntimeException ignored) {
                // Preserve connectivity and expose the test failure separately.
            } finally {
                Probe.speeding=false;
                final double[] res=result;
                ui.post(()->finishSpeed(token,session,res));
            }
        },"danya-speed").start();
    }

    private void updateSpeed(ViaVpn.CancelToken token,long session,int phase,double down,double up){
        if (speedToken!=token || token.isCancelled() || !sameConnection(session) || phase<speedPhase) return;
        speedPhase=phase;
        speedDown=down;speedUp=up;
        if (!foreground || isDestroyed()) return;
        drawSpeed();
        if (DanyaVpnService.health!=DanyaVpnService.Health.FAILED) checkLine.setText(speedCaption());
    }

    private void finishSpeed(ViaVpn.CancelToken token,long session,double[] res){
        if (token!=speedToken) return;
        speedToken=null;speeding=false;speedPhase=0;
        boolean active=sameConnection(session);
        speedDown=active && !token.isCancelled()?res[0]:-1;
        speedUp=active && !token.isCancelled()?res[1]:-1;
        if (!active || token.isCancelled()) metricsExpanded=false;
        if (isDestroyed()) return;
        if (active && !token.isCancelled() && speedDown<0 && speedUp<0) {
            speedNote="Не удалось измерить скорость";speedNoteKind=3;
        }
        boolean measure=queuedLatency && active && foreground;
        queuedLatency=false;
        if (measure) requestLatency();
        else {
            if (foreground) { render();scheduleMetricsAutoHide(); }
            runQueuedGroup(session);
        }
    }
    private String pingProgressText(int done, int total) {
        return "Стоп  ·  " + done + "/" + total;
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
        if (ok == 0) return "нет ответа";
        return "от" + NB + best + NB + "мс";
    }

    /**
     * Проверка задержки через временное ядро. Порядок строк меняется только после окончания проверки.
     */
    private void ping(List<String> links, String groupId) {
        if (speeding || probing) {
            if (queuedGroup==null) queuedGroup=()->ping(links,groupId);
            Toast.makeText(this,"Проверим серверы после текущего замера",Toast.LENGTH_SHORT).show();
            return;
        }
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
        sortSnapshot = new java.util.HashMap<>(prefs.pings()); measuringLinks.clear(); measuringLinks.addAll(links);
        if (scroll != null) scrollY = scroll.getScrollY();
        render();
        fillServers();
        Probe.onProgress = (d, t) -> ui.post(() -> {
            if (!pinging) return;
            pingDone = d;
            pingBtnText.setText(pingProgressText(d, t)); // только строка прогресса, без перерисовки списка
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
                if (full && links.size() == 1 && measuredF == 1 && okF == 1) {
                    lastPingResult = "";
                    confirmedLink = links.get(0);
                }
                if (!prefs.sortByPing()) sortSnapshot = null;
                if (full && prefs.isAuto() && DanyaVpnService.state == DanyaVpnService.State.ON) {
                    List<String> nextLinks = new ArrayList<>();
                    for (Prefs.Server srv : prefs.autoTopCandidates(3)) nextLinks.add(srv.link);
                    if (!nextLinks.equals(DanyaVpnService.activeAutoLinks)) {
                        DanyaVpnService.restartIfRunning(this);
                    }
                }
                render();
                measuringLinks.clear();
                try { fillServers(); } finally { confirmedLink = null; }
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
        feedback(power); prefs.mode(key);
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
            chips[i].setMinimumHeight(dp(48));
            chips[i].setPadding(dp(6), 0, dp(6), 0);
            LinearLayout.LayoutParams cp = new LinearLayout.LayoutParams(0, dp(48), 1);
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
        settingsToggle(appearance,"Тактильный отклик","Подключение и выбор режима",jade().getBoolean("touch",true), value -> jade().edit().putBoolean("touch",value).apply());
        settingsToggle(appearance,"Свечение","Мягкий свет вокруг кнопки и точек орбиты",glowEnabled, checked -> {
            jade().edit().putBoolean("glow",checked).apply();
            glowEnabled = checked;
            updateMotionPolicy();
        });
        settingsToggle(appearance,"Движение орбит",null,orbitMotion, checked -> {
            jade().edit().putBoolean("motion",checked).apply();
            orbitMotion = checked;
            updateMotionPolicy();
            power.syncAnimation();
        });
        settingsToggle(appearance,"Точный замер скорости","До 180 МБ за тест. Быстрый — до 35 МБ.",jade().getBoolean("precise",false),
            checked -> jade().edit().putBoolean("precise",checked).apply());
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
        Prefs.Server reserve=prefs.backupProfile();
        settingsAction(vpn,dialog,"Резервный сервер",reserve!=null ? reserve.name :
            prefs.servers().size()<2 ? "Нужны два личных профиля" :
            prefs.backupKey().isEmpty() ? "Выключен" : "Недоступен для текущего профиля",null,this::showBackupSheet);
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
                ? "Ядро Xray " + Updater.myXray() + "\nSplit-DNS · Яндекс DoH 443 ↔ 1.1.1.1\nШрифт Manrope (SIL OFL) · Векторные флаги стран\nQR: ZXing (Apache 2.0)"
                : "Ядро Xray " + Updater.myXray() + "\nОбновления: GitHub Releases (SHA-256)\nЛицензия: GPLv3\nSplit-DNS · Яндекс DoH 443 ↔ 1.1.1.1\nШрифт Manrope (SIL OFL) · Векторные флаги стран\nQR: ZXing (Apache 2.0)";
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
            case "dark": return "Глубокий изумруд";
            case "amoled": return "AMOLED";
            case "light": return "Светлая";
            default: return "Как в телефоне";
        }
    }

    private void showBackupSheet() {
        Object[] panel=sheet("Резервный сервер",
            "Если повторное подключение не поможет, VPN проверит выбранный личный сервер. Возврат после трёх успешных проверок основного. Подписки исключены.",true);
        Dialog dialog=(Dialog)panel[0];
        LinearLayout box=(LinearLayout)panel[1];
        String saved=prefs.backupKey();
        box.addView(sheetItem("x","Выключен",saved.isEmpty()?"Выбрано":null,false,true,v->{
            dialog.dismiss();
            if(!saved.isEmpty()){prefs.backupKey("");DanyaVpnService.backupChanged();}
        }));
        int count=0;
        if(!prefs.isAuto() && !prefs.subSelected()){
            for(Prefs.Server s:prefs.servers()){
                if(s.link.equals(prefs.link())) continue;
                count++;
                String key=Prefs.profileKey(s.link);
                box.addView(sheetItem("shield",s.name,key.equals(saved)?"Выбрано":null,false,true,v->{
                    dialog.dismiss();
                    if(!key.equals(saved)){prefs.backupKey(key);DanyaVpnService.backupChanged();}
                }));
            }
        }
        if(count==0)box.addView(text("Добавьте два личных профиля и выберите один из них основным.",13,cMuted,fRegular),lp(MATCH,WRAP,10));
        dialog.show();
    }

    private void showThemeSheet() {
        Object[] sh = sheet("Оформление", null, true);
        Dialog dialog = (Dialog) sh[0];
        LinearLayout panel = (LinearLayout) sh[1];
        LinearLayout themes = settingsSection(panel, "Тема");
        for (String theme : new String[]{"auto", "dark", "amoled", "light"}) {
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
        String glyph=title.contains("отклик")?"latency":title.contains("орбит")?"refresh":
                title.contains("скорост")?"gauge":title.contains("сорт")||title.contains("Сорт")?"moveDown":
                title.contains("VPN")||title.contains("Kill")?"wifi":title.contains("обнов")?"refresh":
                title.contains("оформ")||title.contains("Оформ")?"edit":"gear";
        Ico symbol=new Ico(this,glyph,cAccentText,1.8f);
        LinearLayout.LayoutParams iconParams=new LinearLayout.LayoutParams(dp(19),dp(19));
        iconParams.rightMargin=dp(12);row.addView(symbol,iconParams);        LinearLayout labels = new LinearLayout(this);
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
        toggle.setShowText(false); toggle.setSwitchMinWidth(dp(43));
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
        new AlertDialog.Builder(this)
                .setTitle("Работа в фоне")
                .setMessage("Разрешите DanyaVPN работу без ограничений батареи, чтобы система не обрывала VPN при выключенном экране.\n\nНа vivo / OriginOS дополнительно откройте «О приложении» → «Батарея» → выберите «Без ограничений» / «Высокое энергопотребление в фоне».")
                .setPositiveButton("Настроить", (d, w) -> {
                    try { startActivity(new Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:" + getPackageName()))); }
                    catch (Exception e) { startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)); }
                })
                .setNeutralButton("О приложении", (d, w) ->
                        startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + getPackageName()))))
                .setNegativeButton("Отмена", null)
                .show();
    }

    // ==================== Рисование ====================

    /** Фон «Глубокий изумруд»: мягкий дрейф трёх световых пятен (останавливается в фоне ради батареи). */
    private static final class Backdrop extends View {
        private final boolean dark;
        private final Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint bgPaint = new Paint();
        private final Matrix shaderMatrix = new Matrix();
        private android.graphics.LinearGradient bgGrad;
        private RadialGradient g1, g2, g3;
        private float r1, r2, r3;
        private int lastW, lastH;
        // A fixed light field avoids repainting the full screen for a subtle background drift.
        private static final float phase = 0.3f;
        Backdrop(Context c, boolean dark) {
            super(c);
            this.dark = dark;
        }
        private void ensureShaders(int w, int h) {
            if (w <= 0 || h <= 0 || (w == lastW && h == lastH && g1 != null)) return;
            lastW = w; lastH = h;
            bgGrad = new android.graphics.LinearGradient(
                    0f, 0f, w, h,
                    dark ? new int[]{0xFF0D1420, 0xFF090D14, 0xFF07100E}
                         : new int[]{0xFFF3F6FB, 0xFFEAEEF5, 0xFFE4EFEA},
                    dark ? new float[]{0f, 0.48f, 1f}
                         : new float[]{0f, 0.52f, 1f},
                    Shader.TileMode.CLAMP);
            bgPaint.setShader(bgGrad);
            r1 = w * 0.78f;
            r2 = w * 0.74f;
            r3 = w * 0.68f;
            int c1 = dark ? 0x62116C50 : 0x7A7FE0BD;
            int c2 = dark ? 0x571B3F8F : 0x759CC0FF;
            int c3 = dark ? 0x4A522A84 : 0x66CEB2FC;
            g1 = new RadialGradient(0f, 0f, r1, c1, c1 & 0x00FFFFFF, Shader.TileMode.CLAMP);
            g2 = new RadialGradient(0f, 0f, r2, c2, c2 & 0x00FFFFFF, Shader.TileMode.CLAMP);
            g3 = new RadialGradient(0f, 0f, r3, c3, c3 & 0x00FFFFFF, Shader.TileMode.CLAMP);
        }

        @Override protected void onSizeChanged(int w, int h, int oldw, int oldh) {
            super.onSizeChanged(w, h, oldw, oldh);
            ensureShaders(w, h);
        }

        @Override protected void onDraw(Canvas c) {
            int w = getWidth(), h = getHeight();
            ensureShaders(w, h);
            c.drawRect(0, 0, w, h, bgPaint);
            float dx1 = (float) Math.sin(phase) * w * 0.08f;
            float dy1 = (float) Math.cos(phase) * h * 0.035f;
            float dx2 = (float) Math.cos(phase * 0.85f) * w * 0.07f;
            float dy2 = (float) Math.sin(phase * 0.85f) * h * 0.04f;
            float dx3 = (float) Math.sin(phase * 0.7f + 1.2f) * w * 0.06f;
            float dy3 = (float) Math.cos(phase * 0.7f + 1.2f) * h * 0.03f;
            // Оригинальная триада: хвойно-мятный + полуночный синий + глубокий фиолет
            blob(c, g1, w * 0.08f + dx1, h * 0.18f + dy1, r1);
            blob(c, g2, w * 0.98f + dx2, h * 0.56f + dy2, r2);
            blob(c, g3, w * 0.34f + dx3, h * 0.96f + dy3, r3);
        }

        private void blob(Canvas c, RadialGradient g, float x, float y, float r) {
            if (g == null) return;
            shaderMatrix.setTranslate(x, y);
            g.setLocalMatrix(shaderMatrix);
            p.setShader(g);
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
                case "latency":
                    q.moveTo(2,13); q.lineTo(6,13); q.lineTo(9,5); q.lineTo(14,19); q.lineTo(17,11); q.lineTo(22,11); break;
                case "moveUp":
                case "moveDown":
                    boolean downMove = "moveDown".equals(kind);
                    q.moveTo(3,5); q.lineTo(11,5); q.moveTo(3,10); q.lineTo(9,10); q.moveTo(3,15); q.lineTo(7,15);
                    q.moveTo(16,4); q.lineTo(16,20); q.moveTo(11,downMove?15:9); q.lineTo(16,downMove?20:4); q.lineTo(21,downMove?15:9); break;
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

    /** Кнопка включения «Кинетический импульс»: 4 наклонных 3D-орбиты, 6 спутников с хвостами, 24 частицы, радарные импульсы и плавный lerp состояний. */
    private final class PowerButton extends View {
        private static final int PARTICLE_COUNT = 24;
        private static final int MAX_PULSES = 4;
        private static final int TAIL_SEGS = 10;
        // {rxMode, rxVal, ryVal, tiltDeg, speed, sats, tailRad, strokeDp}
        // rxMode == 0 → доля от w/h; rxMode == 1 → доля от min(w, h)
        private final float[][] orbitDefs = {
                {0f,0.46f,0.275f,-19f,0.82f,1f,0.68f,1.05f},
                {0f,0.42f,0.28f,24f,-0.65f,1f,0.62f,0.95f}
        };

        private final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG), glow = new Paint(Paint.ANTI_ALIAS_FLAG),
                icon = new Paint(Paint.ANTI_ALIAS_FLAG), ring = new Paint(Paint.ANTI_ALIAS_FLAG),
                wave = new Paint(Paint.ANTI_ALIAS_FLAG), partPaint = new Paint(Paint.ANTI_ALIAS_FLAG),
                satPaint = new Paint(Paint.ANTI_ALIAS_FLAG), satCorePaint = new Paint(Paint.ANTI_ALIAS_FLAG),
                tailPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final RectF orbitRect = new RectF(), iconRect = new RectF(), ellRect = new RectF();
        private final Matrix glowMatrix = new Matrix(), satMatrix = new Matrix();
        private RadialGradient glowShader, satGlowShader, fillOnShader, fillWaitShader, fillOffShader;
        private int cachedW, cachedH;
        private boolean cachedDark;
        private float btnR, glowBaseR;

        private final PowerManager battery = getSystemService(PowerManager.class);
        private final int[] frontTilts = {-22, 22}; private boolean scheduled;
        private boolean canMove() {
            return visible && isAttachedToWindow() && isShown() && hasWindowFocus()
                && orbitMotion && animatorsEnabled()
                && (battery == null || (!battery.isPowerSaveMode() && battery.isInteractive()))
                && (DanyaVpnService.state == DanyaVpnService.State.ON || DanyaVpnService.state == DanyaVpnService.State.CONNECTING);
        }
        private final Runnable frame = new Runnable() {
            @Override public void run() {
                if (!canMove()) { haltMotion(); return; }
                stepAndInvalidate();
                postDelayed(this, 42L);
            }
        };
        private void haltMotion() {
            removeCallbacks(frame);
            scheduled = false;
            lastTickMs = 0L;
            flash = boost = 0f;
            for (int i=0;i<MAX_PULSES;i++) pulseActive[i]=false;
            syncInitialTargets();
            invalidate();
        }
        @Override public void onWindowFocusChanged(boolean focus) {
            super.onWindowFocusChanged(focus);
            syncAnimation();
        }
        private long lastTickMs;
        private final Paint lens = new Paint(Paint.ANTI_ALIAS_FLAG);
        private float time, intensity = 0.22f, scale = 0.94f, speedMult = 0.28f, spinAngle, boost, flash, radarCooldown = 1.6f;

        private DanyaVpnService.State prevState;
        private boolean visible = true;

        private final float[] pAngle = new float[PARTICLE_COUNT];
        private final float[] pRad = new float[PARTICLE_COUNT];
        private final float[] pSpeed = new float[PARTICLE_COUNT];
        private final float[] pSize = new float[PARTICLE_COUNT];
        private final float[] pPhase = new float[PARTICLE_COUNT];

        private final float[] pulseT = new float[MAX_PULSES];
        private final float[] pulseMaxR = new float[MAX_PULSES];
        private final float[] pulseAlpha = new float[MAX_PULSES];
        private final boolean[] pulseActive = new boolean[MAX_PULSES];

        PowerButton(Context c) {
            super(c);
            icon.setStyle(Paint.Style.STROKE);
            icon.setStrokeCap(Paint.Cap.ROUND);
            ring.setStyle(Paint.Style.STROKE);
            ring.setStrokeCap(Paint.Cap.ROUND);
            wave.setStyle(Paint.Style.STROKE);
            partPaint.setStyle(Paint.Style.FILL);
            satCorePaint.setStyle(Paint.Style.FILL);
            tailPaint.setStyle(Paint.Style.STROKE);
            tailPaint.setStrokeCap(Paint.Cap.ROUND);
            setClickable(true);

            // Детерминированные координаты 24 частиц без Random-скачков и аллокаций в onDraw()
            for (int i = 0; i < PARTICLE_COUNT; i++) {
                float u = (float) Math.abs(Math.sin((i + 1) * 12.9898f) * 43758.5453f);
                u -= (float) Math.floor(u);
                float v = (float) Math.abs(Math.sin((i + 1) * 78.233f) * 12345.6789f);
                v -= (float) Math.floor(v);
                pAngle[i] = (float) (i * Math.PI * 2.0 / PARTICLE_COUNT + u * 0.35);
                pRad[i] = 0.80f + v * 0.56f;
                pSpeed[i] = (i % 2 == 0 ? 1f : -1f) * (0.14f + u * 0.22f);
                pSize[i] = dp(0.95f + v * 1.15f);
                pPhase[i] = (float) (u * Math.PI * 2.0);
            }


            syncInitialTargets();
        }

        private void syncInitialTargets() {
            DanyaVpnService.State st = DanyaVpnService.state;
            intensity = st == DanyaVpnService.State.ON ? 1f : st == DanyaVpnService.State.CONNECTING ? 0.82f : 0.22f;
            scale = st == DanyaVpnService.State.CONNECTING ? 0.82f : st == DanyaVpnService.State.ON ? 1f : 0.94f;
            speedMult = st == DanyaVpnService.State.CONNECTING ? 3.8f : st == DanyaVpnService.State.ON ? 1f : 0.28f;
            prevState = st;
        }



        void setVisible(boolean v) {
            visible = v;
            lastTickMs = 0L;
            syncAnimation();
        }

        void triggerReconnect() {
            if (!canMove()) return;
            scale = 0.84f;
            boost = 1.6f;
            flash = Math.max(flash, 0.85f);
            spawnPulse(0f, Math.min(getWidth(), getHeight()) * 0.50f, 0.68f);
            invalidate();
        }

        private void spawnPulse(float startT, float maxR, float alpha) {
            if (maxR <= 0f) maxR = dp(76);
            for (int i = 0; i < MAX_PULSES; i++) {
                if (!pulseActive[i]) {
                    pulseActive[i] = true;
                    pulseT[i] = startT;
                    pulseMaxR[i] = maxR;
                    pulseAlpha[i] = alpha;
                    return;
                }
            }
        }

        void syncAnimation() {
            DanyaVpnService.State st = DanyaVpnService.state;
            if (prevState != null && prevState != DanyaVpnService.State.ON && st == DanyaVpnService.State.ON && visible) {
                float maxR = Math.min(getWidth() > 0 ? getWidth() : dp(228), getHeight() > 0 ? getHeight() : dp(154)) * 0.52f;
                spawnPulse(0f, maxR, 0.78f);
                spawnPulse(-0.22f, maxR * 1.12f, 0.55f);
                flash = 1f;
                radarCooldown = 2.4f;
            } else if (st != DanyaVpnService.State.ON) {
                for (int i = 0; i < MAX_PULSES; i++) pulseActive[i] = false;
            }
            prevState = st;

            if (canMove()) {
                if (!scheduled) {
                    scheduled = true;
                    postDelayed(frame, 42L);
                }
            } else {
                haltMotion();
                animate().cancel(); setScaleX(1f); setScaleY(1f);
            }
        }
        private float recoveryMix;
        private boolean recovering() {
            return DanyaVpnService.state == DanyaVpnService.State.CONNECTING ||
                (DanyaVpnService.state == DanyaVpnService.State.ON && DanyaVpnService.health == DanyaVpnService.Health.FAILED);
        }
        private int warm(int rgb,float t){
            return Color.rgb((int)(Color.red(rgb)*(1-t)+244*t),(int)(Color.green(rgb)*(1-t)+172*t),(int)(Color.blue(rgb)*(1-t)+57*t)) & 0xFFFFFF;
        }
        private void stepAndInvalidate() {
            long now = android.os.SystemClock.uptimeMillis();
            float dt = lastTickMs == 0L ? 0.016f : Math.min(0.05f, Math.max(0.001f, (now - lastTickMs) / 1000f));
            lastTickMs = now;

            DanyaVpnService.State st = DanyaVpnService.state;
            boolean on = st == DanyaVpnService.State.ON, wait = st == DanyaVpnService.State.CONNECTING;
            float targetIntensity = on ? 1.0f : wait ? 0.82f : 0.22f;
            float targetScale = wait ? 0.82f : on ? 1.0f : 0.94f;
            recoveryMix += ((recovering()?1f:0f)-recoveryMix)*(1f-(float)Math.exp(-dt*9));
            float baseSpeed = wait ? 2.45f : on ? .92f : .28f;
            float lerp = (float) (1.0 - Math.exp(-dt * 4.5));

            intensity += (targetIntensity - intensity) * lerp;
            scale += (targetScale - scale) * lerp;
            speedMult += (baseSpeed + boost - speedMult) * (float)(1.0 - Math.exp(-dt * (wait ? 4.8 : 2.9)));
            boost = Math.max(0f, boost - dt * 1.4f);
            flash = Math.max(0f, flash - dt * 1.8f);
            time += dt * speedMult;
            spinAngle = (spinAngle + dt * 300f) % 360f;


            for (int i = 0; i < MAX_PULSES; i++) {
                if (!pulseActive[i]) continue;
                pulseT[i] += dt * 1.15f;
                if (pulseT[i] >= 1f) pulseActive[i] = false;
            }
            invalidate();
        }

        @Override protected void onDetachedFromWindow() {
            super.onDetachedFromWindow();
            removeCallbacks(frame); scheduled = false;
            lastTickMs = 0L;
        }

        private int withAlpha(int rgb, float a) {
            int ai = Math.max(0, Math.min(255, Math.round(a * 255f)));
            return (rgb & 0x00FFFFFF) | (ai << 24);
        }

        private void ensureCache(int w, int h) {
            if (w <= 0 || h <= 0 || (w == cachedW && h == cachedH && cachedDark == dark && glowShader != null)) return;
            cachedW = w; cachedH = h; cachedDark = dark;
            float cx = w / 2f, cy = h / 2f;
            btnR = Math.min(dp(46), Math.min(cx, cy) * 0.62f);
            glowBaseR = btnR + dp(34);
            float or = btnR + dp(7.5f), ir = btnR * 0.34f;
            orbitRect.set(cx - or, cy - or, cx + or, cy + or);
            iconRect.set(cx - ir, cy - ir, cx + ir, cy + ir);

            int accRgb = dark ? 0x3DE4AF : 0x0F9A6A;
            int coreRgb = dark ? 0xC8FFEC : 0x0B7A53;
            glowShader = new RadialGradient(0f, 0f, 1f,
                    new int[]{withAlpha(accRgb, 1f), withAlpha(accRgb, 0.30f), withAlpha(accRgb, 0f)},
                    new float[]{0f, 0.50f, 1f}, Shader.TileMode.CLAMP);
            satGlowShader = new RadialGradient(0f, 0f, 1f,
                    new int[]{withAlpha(coreRgb, 1f), withAlpha(accRgb, 0.55f), withAlpha(accRgb, 0f)},
                    new float[]{0f, 0.42f, 1f}, Shader.TileMode.CLAMP);

            int hiOn = dark ? 0xFFDAFFF6 : 0xFF4CD9A7;
            int midOn = dark ? 0xFF49E9BA : 0xFF15A674;
            int loOn = dark ? 0xFF08745C : 0xFF0D7F57;
            fillOnShader = new RadialGradient(cx - btnR * 0.32f, cy - btnR * 0.36f, btnR * 1.48f,
                    new int[]{hiOn, midOn, dark ? 0xFF2EC99F : 0xFF149368, loOn}, new float[]{0f, 0.39f, 0.70f, 1f}, Shader.TileMode.CLAMP);
            fillWaitShader = new RadialGradient(cx - btnR * 0.3f, cy - btnR * 0.35f, btnR * 1.4f,
                    dark ? 0x3DFFFFFF : 0xF2FFFFFF, dark ? 0x17243042 : 0xCCDCE2EC, Shader.TileMode.CLAMP);
            fillOffShader = new RadialGradient(cx - btnR * 0.3f, cy - btnR * 0.35f, btnR * 1.4f,
                    dark ? 0x26FFFFFF : 0xF4FFFFFF, dark ? 0x101E2636 : 0xCCE2E7F0, Shader.TileMode.CLAMP);
        }

        @Override protected void onSizeChanged(int w, int h, int oldw, int oldh) {
            super.onSizeChanged(w, h, oldw, oldh);
            ensureCache(w, h);
        }

        @Override protected void onDraw(Canvas c) {
            int w = getWidth(), h = getHeight();
            if (w <= 0 || h <= 0) return;
            ensureCache(w, h);
            DanyaVpnService.State st = DanyaVpnService.state;
            boolean on = st == DanyaVpnService.State.ON, wait = st == DanyaVpnService.State.CONNECTING;
            float cx = w / 2f, cy = h / 2f, r = btnR;
            int accRgb = dark ? 0x3DE4AF : 0x0F9A6A;
            int coreRgb = dark ? 0xC8FFEC : 0x0B7A53;
            float amber = scheduled ? recoveryMix : (recovering()?1f:0f);
            accRgb=warm(accRgb,amber);
            coreRgb=warm(coreRgb,amber);
            int lineRgb = warm(dark ? 0xD2EBE4 : 0x0F6C4E,amber);
            float breathe = 0.92f + (float) Math.sin(time * 1.7) * 0.08f;

            // 1. Дышащий центральный ореол
            float haloR = glowBaseR * breathe * (0.94f + flash * 0.14f);
            float haloAlpha = (dark ? 0.36f : 0.23f) * intensity * 1.15f + flash * 0.16f;
            if (drawGlow && haloAlpha > 0.01f) {
                glowMatrix.setScale(haloR, haloR);
                glowMatrix.postTranslate(cx, cy);
                glowShader.setLocalMatrix(glowMatrix);
                glow.setShader(glowShader);
                glow.setAlpha(Math.min(255, Math.round(Math.min(0.42f, haloAlpha * .78f) * 255f)));
                c.drawCircle(cx, cy, haloR, glow);
            }

            // 2. Двойная ударная волна и радарные импульсы
            for (int i = 0; i < MAX_PULSES; i++) {
                if (!pulseActive[i] || pulseT[i] < 0f) continue;
                float t = pulseT[i];
                float inv = 1f - t;
                float eased = 1f - inv * inv * inv;
                float wr = r + dp(2) + (pulseMaxR[i] - r) * eased;
                float alpha = inv * pulseAlpha[i] * (dark ? 1f : 0.72f);
                wave.setColor(withAlpha(accRgb, alpha));
                wave.setStrokeWidth(dp(1.6f * (1f - t * 0.5f)));
                c.drawCircle(cx, cy, wr, wave);
            }

            // 3. Звёздные микрочастицы (24 шт., притягиваются при CONNECTING)
            float pull = wait ? 0.80f : 1.0f;
            float minDim = Math.min(w, h);
            for (int i = 0; i < PARTICLE_COUNT; i++) {
                float a = pAngle[i] + time * pSpeed[i] * 0.45f;
                float rr = r * 1.12f * pRad[i] * pull + (float) Math.sin(time * 1.4 + pPhase[i]) * dp(3.5f);
                float px = cx + (float) Math.cos(a) * rr * 1.38f;
                float py = cy + (float) Math.sin(a) * rr * 0.84f;
                float tw = 0.45f + 0.55f * (float) Math.sin(time * 2.1 + pPhase[i]);
                float pa = tw * (0.15f + 0.58f * intensity) * (dark ? 0.82f : 0.55f);
                partPaint.setColor(withAlpha(accRgb, pa));
                c.drawCircle(px, py, pSize[i] * (0.85f + flash * 0.30f), partPaint);
            }

            // 4. Четыре 3D-орбиты (задняя полудуга мягче, передняя ярче + кометы с хвостами)
            float baseScale = scale * (1f + (on ? (breathe - 0.96f) * 0.35f : 0f));
            float tailMult = wait ? 1.45f : 1.0f;
            for (int idx = 0; idx < orbitDefs.length; idx++) {
                float[] o = orbitDefs[idx];
                float rx = (o[0] == 0f ? w * o[1] : minDim * o[1]) * baseScale;
                float ry = (o[0] == 0f ? h * o[2] : minDim * o[2]) * baseScale;
                float tiltDeg = o[3] + (float) Math.sin(time * 0.4 + idx) * 1.4f;
                float spd = o[4];
                int sats = (int) o[5];
                float tailLen = o[6] * tailMult;
                float strokeDp = o[7];

                c.save();
                c.translate(cx, cy);
                c.rotate(tiltDeg);
                ellRect.set(-rx, -ry, rx, ry);

                // Задняя полудуга (180..360)
                float backAlpha = (dark ? 0.14f : 0.13f) + (dark ? 0.16f : 0.14f) * intensity;
                ring.setStrokeWidth(dp(strokeDp * 0.85f));
                ring.setColor(withAlpha(lineRgb, backAlpha));
                c.drawArc(ellRect, 180f, 180f, false, ring);

                // Передняя полудуга (0..180)
                float frontAlpha = Math.min(0.78f, (dark ? 0.22f : 0.18f) + (dark ? 0.32f : 0.26f) * intensity + flash * 0.18f);
                ring.setStrokeWidth(dp(strokeDp * (1.05f + flash * 0.25f)));
                ring.setColor(withAlpha(accRgb, frontAlpha));
                c.drawArc(ellRect, 0f, 180f, false, ring);

                // Двойные/одиночные кометы с длинными хвостами
                float dir = spd >= 0f ? 1f : -1f;
                for (int s = 0; s < sats; s++) {
                    float headAngle = time * spd + idx * 2.1f + (float) (s * Math.PI * 2.0 / sats);
                    for (int k = TAIL_SEGS; k >= 1; k--) {
                        float t0 = (float) k / TAIL_SEGS;
                        float t1 = (float) (k - 1) / TAIL_SEGS;
                        float a0 = headAngle - dir * tailLen * t0;
                        float a1 = headAngle - dir * tailLen * t1;
                        float ta = (1f - t0) * (1f - t0) * (0.22f + 0.68f * intensity) * (dark ? 0.95f : 0.72f);
                        tailPaint.setColor(withAlpha(accRgb, ta));
                        tailPaint.setStrokeWidth(dp((1f - t0 * 0.65f) * (strokeDp + 1.2f)));
                        c.drawLine(
                                (float) Math.cos(a0) * rx, (float) Math.sin(a0) * ry,
                                (float) Math.cos(a1) * rx, (float) Math.sin(a1) * ry, tailPaint);
                    }
                    float hx = (float) Math.cos(headAngle) * rx;
                    float hy = (float) Math.sin(headAngle) * ry;
                    float depth = Math.sin(headAngle) >= 0 ? 1.0f : 0.62f;
                    float satR = dp(9.5f) * depth * (0.7f + 0.45f * intensity);
                    float headAlpha = (0.45f + 0.55f * intensity) * depth;
                    if (drawGlow) {
                        satMatrix.setScale(satR, satR);
                    satMatrix.postTranslate(hx, hy);
                    satGlowShader.setLocalMatrix(satMatrix);
                    satPaint.setShader(satGlowShader);
                        satPaint.setAlpha(Math.round(headAlpha * 196f));
                        c.drawCircle(hx, hy, satR, satPaint);
                    }

                    satCorePaint.setColor(withAlpha(coreRgb, headAlpha));
                    c.drawCircle(hx, hy, dp(2.35f) * depth, satCorePaint);
                }
                c.restore();
            }

            // 5. Тонкая утопленная стеклянная оправа вокруг кнопки
            ring.setStrokeWidth(dp(1f));
            ring.setColor(on ? withAlpha(accRgb, 0.36f) : (dark ? 0x22FFFFFF : 0x1A141923));
            c.drawCircle(cx, cy, r + dp(6.5f), ring);

            boolean lost = on && DanyaVpnService.health == DanyaVpnService.Health.FAILED;
            boolean verifying = on && DanyaVpnService.health != DanyaVpnService.Health.OK;
            fill.setShader(lost ? null : verifying || wait ? fillWaitShader : on ? fillOnShader : fillOffShader);
            if (lost) fill.setColor(cErr);
            fill.setAlpha(isPressed() ? 220 : 255);
            c.drawCircle(cx, cy, r, fill);
            if (on && !lost && !verifying) {
                ring.setStrokeWidth(dp(1.3f));
                ring.setColor(dark ? 0x82FFFFFF : 0x59FFFFFF);
                c.drawArc(cx-r*.91f,cy-r*.91f,cx+r*.91f,cy+r*.91f,208f,66f,false,ring);
                ring.setColor(0x44122521);
                c.drawArc(cx-r*.96f,cy-r*.96f,cx+r*.96f,cy+r*.96f,32f,92f,false,ring);
            }

            if (isPressed() || flash > .02f) {
                float strength = isPressed() ? 1f : flash;
                lens.setColor(withAlpha(0xFFFFFF, .23f * strength));
                c.save();
                c.rotate(-26f,cx,cy);
                float y=cy-r*(.62f-.21f*strength);
                c.drawOval(cx-r*.51f,y-r*.13f,cx+r*.51f,y+r*.13f,lens);
                c.restore();
            }
            // Верхний стеклянный блик-ободок
            ring.setStrokeWidth(dp(1.1f));
            ring.setColor(on ? 0x80D2FFF0 : cGlassBorder);
            c.drawCircle(cx, cy, r - dp(0.5f), ring);
            if (on && !lost && !verifying) {
                // Reflected front arcs stay clear of the power glyph.
                ring.setStrokeWidth(dp(0.8f));
                ring.setColor(dark ? 0x59D8FFF6 : 0x50F0FFF8);
                for (int tilt : frontTilts) {
                    c.save();
                    c.rotate(tilt,cx,cy);
                    c.drawArc(cx-r*1.50f,cy-r*.78f,cx+r*1.50f,cy+r*.78f,65f,50f,false,ring);
                    c.restore();
                }
            }

            icon.setColor(on ? (dark ? 0xFF041912 : Color.WHITE) : wait ? cText : cMuted);
            icon.setStrokeWidth(r * 0.067f);
            float ir = r * 0.34f;
            c.drawArc(iconRect, -60, 300, false, icon);
            c.drawLine(cx, cy - ir * 1.25f, cx, cy - ir * 0.15f, icon);

            // 6. Дуга подключения поверх оправы кнопки
            if (wait) {
                ring.setStrokeWidth(dp(2.4f));
                ring.setColor(dark ? 0x243DE4AF : 0x220F9A6A);
                c.drawArc(orbitRect, 0f, 360f, false, ring);
                ring.setColor(cOk);
                c.drawArc(orbitRect, spinAngle - 90f, 120f, false, ring);
            }
        }

        @Override public void setPressed(boolean p) {
            super.setPressed(p);
            if (canMove()) {
                animate().scaleX(p ? 0.955f : 1f).scaleY(p ? 0.955f : 1f)
                        .setDuration(p ? 75 : 160)
                        .setInterpolator(p ? new android.view.animation.DecelerateInterpolator(2f)
                                : new android.view.animation.DecelerateInterpolator(1.7f))
                        .start();
            } else { animate().cancel(); setScaleX(1f); setScaleY(1f); }
            invalidate();
        }
    }

    /** Бегущий верхний стеклянный блик по кромке карточки подключения при входе в ON / смене сервера. */
    private final class RimSweepView extends View {
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Matrix matrix = new Matrix();
        private android.graphics.LinearGradient grad;
        private int lastW;
        private ValueAnimator anim;
        private float t;

        RimSweepView(Context c) {
            super(c);
            setVisibility(View.GONE);
        }

        void play() {
            if (!animatorsEnabled()) return;
            setVisibility(View.VISIBLE);
            if (anim == null) {
                anim = ValueAnimator.ofFloat(0f, 1f);
                anim.setDuration(760);
                anim.setInterpolator(new android.view.animation.DecelerateInterpolator(2.2f));
                anim.addUpdateListener(a -> {
                    t = (float) a.getAnimatedValue();
                    invalidate();
                });
                anim.addListener(new android.animation.AnimatorListenerAdapter() {
                    @Override public void onAnimationEnd(android.animation.Animator animation) {
                        setVisibility(View.GONE);
                    }
                });
            }
            anim.cancel();
            t = 0f;
            anim.start();
        }

        void stop() {
            if (anim != null) anim.cancel();
            setVisibility(View.GONE);
        }

        @Override protected void onDetachedFromWindow() {
            super.onDetachedFromWindow();
            stop();
        }

        @Override protected void onDraw(Canvas c) {
            int w = getWidth(), h = getHeight();
            if (w <= 0 || h <= 0) return;
            float band = w * 0.45f;
            if (grad == null || lastW != w) {
                lastW = w;
                int acc = cAccent;
                int zero = acc & 0x00FFFFFF;
                grad = new android.graphics.LinearGradient(0f, 0f, band, 0f,
                        new int[]{zero, acc, 0xE6FFFFFF, acc, zero},
                        new float[]{0f, 0.30f, 0.50f, 0.70f, 1f}, Shader.TileMode.CLAMP);
            }
            float x = -band + (w + band) * t;
            matrix.setTranslate(x, 0f);
            grad.setLocalMatrix(matrix);
            paint.setShader(grad);
            int alpha = Math.round(Math.min(1f, (float) Math.sin(Math.PI * t) * 1.2f) * 255f);
            paint.setAlpha(alpha);
            c.drawRect(0f, 0f, w, h, paint);
        }
    }


    private static int blend(int a, int b, float t) {
        return Color.rgb((int) (Color.red(a) * (1 - t) + Color.red(b) * t),
                (int) (Color.green(a) * (1 - t) + Color.green(b) * t),
                (int) (Color.blue(a) * (1 - t) + Color.blue(b) * t));
    }
}
