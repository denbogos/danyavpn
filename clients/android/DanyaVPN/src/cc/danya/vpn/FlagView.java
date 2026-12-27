package cc.danya.vpn;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.view.View;

/**
 * Векторные скруглённые флаги стран (0 аллокаций в onDraw).
 * Покрытие стран совпадает с Windows FlagBadge.cs; для неизвестных кодов — глобус или ISO-код.
 */
final class FlagView extends View {
    private String code;
    private boolean dark;
    private final float density;

    private final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint border = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint text = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path clipPath = new Path();
    private final Path poly = new Path();
    private final RectF rect = new RectF();
    private final RectF borderRect = new RectF();
    private final RectF oval = new RectF();
    private float radius;
    private int lastW, lastH;

    FlagView(Context ctx, String codeOrEmoji, boolean dark) {
        super(ctx);
        this.density = ctx.getResources().getDisplayMetrics().density;
        this.code = parseIso(codeOrEmoji);
        this.dark = dark;
        fill.setStyle(Paint.Style.FILL);
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeCap(Paint.Cap.BUTT);
        border.setStyle(Paint.Style.STROKE);
        border.setStrokeWidth(0.6f * density);
        border.setColor(dark ? 0x38FFFFFF : 0x2E0F172A);
        text.setStyle(Paint.Style.FILL);
        text.setTypeface(Typeface.create(Typeface.SANS_SERIF, Typeface.BOLD));
        text.setTextAlign(Paint.Align.CENTER);
        text.setColor(0xFFE2E8F0);
        setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
    }

    void setFlag(String codeOrEmoji, boolean dark) {
        String iso = parseIso(codeOrEmoji);
        boolean changed = false;
        if (iso == null ? this.code != null : !iso.equals(this.code)) {
            this.code = iso;
            changed = true;
        }
        if (this.dark != dark) {
            this.dark = dark;
            border.setColor(dark ? 0x38FFFFFF : 0x2E0F172A);
            changed = true;
        }
        if (changed) invalidate();
    }

    static String parseIso(String emoji) {
        if (emoji == null) return null;
        String s = emoji.trim();
        if (s.length() == 2 && isAsciiLetter(s.charAt(0)) && isAsciiLetter(s.charAt(1))) {
            return s.toUpperCase(java.util.Locale.ROOT);
        }
        if (s.length() >= 4 && Character.isSurrogatePair(s.charAt(0), s.charAt(1))
                && Character.isSurrogatePair(s.charAt(2), s.charAt(3))) {
            int c1 = Character.toCodePoint(s.charAt(0), s.charAt(1));
            int c2 = Character.toCodePoint(s.charAt(2), s.charAt(3));
            if (c1 >= 0x1F1E6 && c1 <= 0x1F1FF && c2 >= 0x1F1E6 && c2 <= 0x1F1FF) {
                return new String(new char[]{(char) ('A' + c1 - 0x1F1E6), (char) ('A' + c2 - 0x1F1E6)});
            }
        }
        return null;
    }

    private static boolean isAsciiLetter(char c) {
        return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
    }

    @Override protected void onSizeChanged(int w, int h, int oldw, int oldh) {
        super.onSizeChanged(w, h, oldw, oldh);
        if (w <= 0 || h <= 0) return;
        lastW = w;
        lastH = h;
        radius = Math.min(3.5f * density, Math.max(2f * density, h * 0.22f));
        rect.set(0, 0, w, h);
        clipPath.reset();
        clipPath.addRoundRect(rect, radius, radius, Path.Direction.CW);
        float bw = border.getStrokeWidth() * 0.5f;
        borderRect.set(bw, bw, w - bw, h - bw);
    }

    @Override protected void onDraw(Canvas c) {
        int w = getWidth(), h = getHeight();
        if (w <= 1 || h <= 1) return;
        if (w != lastW || h != lastH) onSizeChanged(w, h, lastW, lastH);
        if (code == null) {
            drawGlobe(c, w, h);
            return;
        }
        c.save();
        c.clipPath(clipPath);
        if (!drawFlag(c, code, w, h)) {
            fill.setColor(0xFF2A3648);
            c.drawRect(0, 0, w, h, fill);
            text.setTextSize(Math.max(7f * density, h * 0.54f));
            float baseline = h * 0.5f - (text.descent() + text.ascent()) * 0.5f;
            c.drawText(code, w * 0.5f, baseline, text);
        }
        c.restore();
        c.drawRoundRect(borderRect, radius, radius, border);
    }

    private void r(Canvas c, float l, float t, float rr, float b, int col) {
        fill.setColor(col);
        c.drawRect(l, t, rr, b, fill);
    }

    private void h3(Canvas c, float w, float h, int c1, int c2, int c3) {
        float s = h / 3f;
        r(c, 0, 0, w, s + 0.5f, c1);
        r(c, 0, s, w, s * 2f + 0.5f, c2);
        r(c, 0, s * 2f, w, h, c3);
    }

    private void h2(Canvas c, float w, float h, int c1, int c2) {
        r(c, 0, 0, w, h * 0.5f + 0.5f, c1);
        r(c, 0, h * 0.5f, w, h, c2);
    }

    private void v3(Canvas c, float w, float h, int c1, int c2, int c3) {
        float s = w / 3f;
        r(c, 0, 0, s + 0.5f, h, c1);
        r(c, s, 0, s * 2f + 0.5f, h, c2);
        r(c, s * 2f, 0, w, h, c3);
    }

    private void nordic(Canvas c, float w, float h, int bg, int cross, int inner) {
        r(c, 0, 0, w, h, bg);
        float cw = h * 0.25f;
        float cx = w * 0.34f;
        r(c, cx - cw * 0.5f, 0, cx + cw * 0.5f, h, cross);
        r(c, 0, h * 0.5f - cw * 0.5f, w, h * 0.5f + cw * 0.5f, cross);
        if (inner != 0) {
            float iw = h * 0.13f;
            r(c, cx - iw * 0.5f, 0, cx + iw * 0.5f, h, inner);
            r(c, 0, h * 0.5f - iw * 0.5f, w, h * 0.5f + iw * 0.5f, inner);
        }
    }

    private void circle(Canvas c, float cx, float cy, float rad, int col) {
        fill.setColor(col);
        c.drawCircle(cx, cy, rad, fill);
    }

    private void line(Canvas c, float x1, float y1, float x2, float y2, int col, float sw) {
        stroke.setColor(col);
        stroke.setStrokeWidth(sw);
        c.drawLine(x1, y1, x2, y2, stroke);
    }

    private void tri(Canvas c, int col, float x1, float y1, float x2, float y2, float x3, float y3) {
        poly.reset();
        poly.moveTo(x1, y1);
        poly.lineTo(x2, y2);
        poly.lineTo(x3, y3);
        poly.close();
        fill.setColor(col);
        c.drawPath(poly, fill);
    }

    private void star(Canvas c, int col, float cx, float cy, float rad) {
        poly.reset();
        for (int i = 0; i < 10; i++) {
            double ang = -Math.PI * 0.5 + i * Math.PI / 5.0;
            float rr = (i % 2 == 0) ? rad : rad * 0.42f;
            float x = cx + (float) (Math.cos(ang) * rr);
            float y = cy + (float) (Math.sin(ang) * rr);
            if (i == 0) poly.moveTo(x, y); else poly.lineTo(x, y);
        }
        poly.close();
        fill.setColor(col);
        c.drawPath(poly, fill);
    }

    private void drawGlobe(Canvas c, float w, float h) {
        float rad = Math.min(w, h) * 0.45f;
        float cx = w * 0.5f, cy = h * 0.5f;
        circle(c, cx, cy, rad, dark ? 0xFF1B364B : 0xFFE3F2FA);
        stroke.setColor(dark ? 0xFF4DA6D6 : 0xFF2B7DA8);
        stroke.setStrokeWidth(Math.max(1f, rad * 0.14f));
        c.drawCircle(cx, cy, rad, stroke);
        stroke.setColor(dark ? 0xFF5BB9E8 : 0xFF3A8FBC);
        stroke.setStrokeWidth(Math.max(0.8f, rad * 0.10f));
        oval.set(cx - rad * 0.48f, cy - rad, cx + rad * 0.48f, cy + rad);
        c.drawOval(oval, stroke);
        c.drawLine(cx - rad * 0.96f, cy, cx + rad * 0.96f, cy, stroke);
        c.drawLine(cx - rad * 0.78f, cy - rad * 0.46f, cx + rad * 0.78f, cy - rad * 0.46f, stroke);
        c.drawLine(cx - rad * 0.78f, cy + rad * 0.46f, cx + rad * 0.78f, cy + rad * 0.46f, stroke);
    }

    private boolean drawFlag(Canvas c, String code, float w, float h) {
        switch (code) {
            case "NL": h3(c, w, h, 0xFFAE1C28, 0xFFFFFFFF, 0xFF21468B); return true;
            case "DE": h3(c, w, h, 0xFF111111, 0xFFDD0000, 0xFFFFCE00); return true;
            case "FI": nordic(c, w, h, 0xFFFFFFFF, 0xFF003580, 0); return true;
            case "SE": nordic(c, w, h, 0xFF006AA7, 0xFFFECC02, 0); return true;
            case "NO": nordic(c, w, h, 0xFFBA0C2F, 0xFFFFFFFF, 0xFF00205B); return true;
            case "DK": nordic(c, w, h, 0xFFC60C30, 0xFFFFFFFF, 0); return true;
            case "IS": nordic(c, w, h, 0xFF02529C, 0xFFFFFFFF, 0xFFDC1E35); return true;
            case "FR": v3(c, w, h, 0xFF0055A4, 0xFFFFFFFF, 0xFFEF4135); return true;
            case "IT": v3(c, w, h, 0xFF009246, 0xFFFFFFFF, 0xFFCE2B37); return true;
            case "IE": v3(c, w, h, 0xFF169B62, 0xFFFFFFFF, 0xFFFF883E); return true;
            case "BE": v3(c, w, h, 0xFF111111, 0xFFFAE042, 0xFFED2939); return true;
            case "RO": v3(c, w, h, 0xFF002B7F, 0xFFFCD116, 0xFFCE1126); return true;
            case "MD": v3(c, w, h, 0xFF0046AE, 0xFFFFD200, 0xFFCC092F); return true;
            case "RU": h3(c, w, h, 0xFFFFFFFF, 0xFF0039A6, 0xFFD52B1E); return true;
            case "LU": h3(c, w, h, 0xFFED2939, 0xFFFFFFFF, 0xFF00A1DE); return true;
            case "AT": h3(c, w, h, 0xFFED2939, 0xFFFFFFFF, 0xFFED2939); return true;
            case "HU": h3(c, w, h, 0xFFCD2A3E, 0xFFFFFFFF, 0xFF436F4D); return true;
            case "BG": h3(c, w, h, 0xFFFFFFFF, 0xFF00966E, 0xFFD62612); return true;
            case "EE": h3(c, w, h, 0xFF0072CE, 0xFF111111, 0xFFFFFFFF); return true;
            case "LT": h3(c, w, h, 0xFFFDB913, 0xFF006A44, 0xFFC1272D); return true;
            case "AM": h3(c, w, h, 0xFFD90012, 0xFF0033A0, 0xFFF2A800); return true;
            case "ES":
                r(c, 0, 0, w, h, 0xFFAA151B);
                r(c, 0, h * 0.25f, w, h * 0.75f, 0xFFF1BF00);
                return true;
            case "LV":
                r(c, 0, 0, w, h, 0xFF9E3039);
                r(c, 0, h * 0.40f, w, h * 0.60f, 0xFFFFFFFF);
                return true;
            case "PL": h2(c, w, h, 0xFFFFFFFF, 0xFFDC143C); return true;
            case "UA": h2(c, w, h, 0xFF005BBB, 0xFFFFD500); return true;
            case "ID": h2(c, w, h, 0xFFCE1126, 0xFFFFFFFF); return true;
            case "CH": {
                r(c, 0, 0, w, h, 0xFFD52B1E);
                float t = h * 0.20f, l = h * 0.58f;
                r(c, (w - l) * 0.5f, (h - t) * 0.5f, (w + l) * 0.5f, (h + t) * 0.5f, 0xFFFFFFFF);
                r(c, (w - t) * 0.5f, (h - l) * 0.5f, (w + t) * 0.5f, (h + l) * 0.5f, 0xFFFFFFFF);
                return true;
            }
            case "JP":
                r(c, 0, 0, w, h, 0xFFFFFFFF);
                circle(c, w * 0.5f, h * 0.5f, h * 0.30f, 0xFFBC002D);
                return true;
            case "KR":
                r(c, 0, 0, w, h, 0xFFFFFFFF);
                circle(c, w * 0.5f, h * 0.5f, h * 0.26f, 0xFF0047A0);
                c.save();
                c.clipRect(0, 0, w, h * 0.5f);
                circle(c, w * 0.5f, h * 0.5f, h * 0.26f, 0xFFCD2E3A);
                c.restore();
                return true;
            case "US": {
                r(c, 0, 0, w, h, 0xFFFFFFFF);
                float sh = h / 13f;
                for (int i = 0; i < 13; i += 2) r(c, 0, i * sh, w, (i + 1) * sh + 0.3f, 0xFFB22234);
                r(c, 0, 0, w * 0.44f, sh * 7f, 0xFF3C3B6E);
                float dot = Math.max(0.7f, h * 0.045f);
                for (int row = 0; row < 3; row++) {
                    for (int col = 0; col < 4; col++) {
                        circle(c, w * (0.065f + col * 0.098f), sh * (1.2f + row * 2.1f), dot, 0xFFFFFFFF);
                    }
                }
                return true;
            }
            case "GB":
                r(c, 0, 0, w, h, 0xFF012169);
                line(c, 0, 0, w, h, 0xFFFFFFFF, h * 0.22f);
                line(c, w, 0, 0, h, 0xFFFFFFFF, h * 0.22f);
                line(c, 0, 0, w, h, 0xFFC8102E, h * 0.11f);
                line(c, w, 0, 0, h, 0xFFC8102E, h * 0.11f);
                r(c, w * 0.5f - h * 0.16f, 0, w * 0.5f + h * 0.16f, h, 0xFFFFFFFF);
                r(c, 0, h * 0.5f - h * 0.16f, w, h * 0.5f + h * 0.16f, 0xFFFFFFFF);
                r(c, w * 0.5f - h * 0.095f, 0, w * 0.5f + h * 0.095f, h, 0xFFC8102E);
                r(c, 0, h * 0.5f - h * 0.095f, w, h * 0.5f + h * 0.095f, 0xFFC8102E);
                return true;
            case "SG":
                h2(c, w, h, 0xFFEF3340, 0xFFFFFFFF);
                circle(c, w * 0.24f, h * 0.25f, h * 0.17f, 0xFFFFFFFF);
                circle(c, w * 0.285f, h * 0.25f, h * 0.145f, 0xFFEF3340);
                return true;
            case "TR":
                r(c, 0, 0, w, h, 0xFFE30A17);
                circle(c, w * 0.38f, h * 0.5f, h * 0.25f, 0xFFFFFFFF);
                circle(c, w * 0.43f, h * 0.5f, h * 0.20f, 0xFFE30A17);
                star(c, 0xFFFFFFFF, w * 0.64f, h * 0.5f, h * 0.14f);
                return true;
            case "KZ":
                r(c, 0, 0, w, h, 0xFF00AFCA);
                r(c, 0, 0, w * 0.10f, h, 0xFFFEC50C);
                circle(c, w * 0.54f, h * 0.48f, h * 0.20f, 0xFFFEC50C);
                return true;
            case "CA":
                r(c, 0, 0, w, h, 0xFFFFFFFF);
                r(c, 0, 0, w * 0.25f, h, 0xFFFF0000);
                r(c, w * 0.75f, 0, w, h, 0xFFFF0000);
                oval.set(w * 0.50f - h * 0.16f, h * 0.48f - h * 0.20f, w * 0.50f + h * 0.16f, h * 0.48f + h * 0.20f);
                fill.setColor(0xFFFF0000);
                c.drawOval(oval, fill);
                return true;
            case "AU":
            case "NZ": {
                r(c, 0, 0, w, h, 0xFF00247D);
                line(c, 0, 0, w * 0.48f, h * 0.5f, 0xFFFFFFFF, h * 0.11f);
                line(c, w * 0.48f, 0, 0, h * 0.5f, 0xFFFFFFFF, h * 0.11f);
                r(c, w * 0.19f, 0, w * 0.29f, h * 0.5f, 0xFFFFFFFF);
                r(c, 0, h * 0.20f, w * 0.48f, h * 0.30f, 0xFFFFFFFF);
                r(c, w * 0.215f, 0, w * 0.265f, h * 0.5f, 0xFFCF142B);
                r(c, 0, h * 0.225f, w * 0.48f, h * 0.275f, 0xFFCF142B);
                int sc = "NZ".equals(code) ? 0xFFCC142B : 0xFFFFFFFF;
                star(c, sc, w * 0.76f, h * 0.28f, h * 0.09f);
                star(c, sc, w * 0.84f, h * 0.48f, h * 0.08f);
                star(c, sc, w * 0.75f, h * 0.72f, h * 0.10f);
                star(c, sc, w * 0.65f, h * 0.50f, h * 0.08f);
                return true;
            }
            case "HK":
                r(c, 0, 0, w, h, 0xFFDE2910);
                star(c, 0xFFFFFFFF, w * 0.5f, h * 0.5f, h * 0.24f);
                return true;
            case "TW":
                r(c, 0, 0, w, h, 0xFFFE0000);
                r(c, 0, 0, w * 0.5f, h * 0.5f, 0xFF000095);
                circle(c, w * 0.25f, h * 0.25f, h * 0.13f, 0xFFFFFFFF);
                return true;
            case "IN":
                h3(c, w, h, 0xFFFF9933, 0xFFFFFFFF, 0xFF138808);
                stroke.setColor(0xFF000080);
                stroke.setStrokeWidth(Math.max(1f, h * 0.06f));
                c.drawCircle(w * 0.5f, h * 0.5f, h * 0.13f, stroke);
                return true;
            case "BR":
                r(c, 0, 0, w, h, 0xFF009B3A);
                poly.reset();
                poly.moveTo(w * 0.5f, h * 0.14f);
                poly.lineTo(w * 0.86f, h * 0.5f);
                poly.lineTo(w * 0.5f, h * 0.86f);
                poly.lineTo(w * 0.14f, h * 0.5f);
                poly.close();
                fill.setColor(0xFFFEDF00);
                c.drawPath(poly, fill);
                circle(c, w * 0.5f, h * 0.5f, h * 0.20f, 0xFF002776);
                return true;
            case "CZ":
                h2(c, w, h, 0xFFFFFFFF, 0xFFD7141A);
                tri(c, 0xFF11457E, 0, 0, w * 0.46f, h * 0.5f, 0, h);
                return true;
            case "SK":
                h3(c, w, h, 0xFFFFFFFF, 0xFF0B4EA2, 0xFFEE1C25);
                r(c, w * 0.20f, h * 0.26f, w * 0.38f, h * 0.70f, 0xFFEE1C25);
                return true;
            case "PT":
                r(c, 0, 0, w * 0.40f, h, 0xFF006600);
                r(c, w * 0.40f, 0, w, h, 0xFFFF0000);
                circle(c, w * 0.40f, h * 0.5f, h * 0.18f, 0xFFFFCC00);
                return true;
            case "GR": {
                r(c, 0, 0, w, h, 0xFF0D5EAF);
                float gs = h / 9f;
                for (int i = 1; i < 9; i += 2) r(c, 0, i * gs, w, (i + 1) * gs, 0xFFFFFFFF);
                r(c, 0, 0, w * 0.40f, gs * 5f, 0xFF0D5EAF);
                r(c, w * 0.16f, 0, w * 0.24f, gs * 5f, 0xFFFFFFFF);
                r(c, 0, gs * 2f, w * 0.40f, gs * 3f, 0xFFFFFFFF);
                return true;
            }
            case "IL":
                r(c, 0, 0, w, h, 0xFFFFFFFF);
                r(c, 0, h * 0.12f, w, h * 0.28f, 0xFF0038B8);
                r(c, 0, h * 0.72f, w, h * 0.88f, 0xFF0038B8);
                star(c, 0xFF0038B8, w * 0.5f, h * 0.5f, h * 0.18f);
                return true;
            case "AE":
                h3(c, w, h, 0xFF00732F, 0xFFFFFFFF, 0xFF111111);
                r(c, 0, 0, w * 0.25f, h, 0xFFFF0000);
                return true;
            case "GE":
                r(c, 0, 0, w, h, 0xFFFFFFFF);
                r(c, w * 0.5f - h * 0.11f, 0, w * 0.5f + h * 0.11f, h, 0xFFFF0000);
                r(c, 0, h * 0.5f - h * 0.11f, w, h * 0.5f + h * 0.11f, 0xFFFF0000);
                return true;
            case "BY":
                r(c, 0, 0, w, h * 0.67f, 0xFFD22730);
                r(c, 0, h * 0.67f, w, h, 0xFF009739);
                r(c, 0, 0, w * 0.14f, h, 0xFFFFFFFF);
                return true;
            case "UZ":
                h3(c, w, h, 0xFF1EB53A, 0xFFFFFFFF, 0xFF0099B5);
                r(c, 0, 0, w, h / 3f - 0.5f, 0xFF0099B5);
                r(c, 0, h / 3f - 0.5f, w, h / 3f + 0.5f, 0xFFCE1126);
                r(c, 0, h * 2f / 3f - 0.5f, w, h * 2f / 3f + 0.5f, 0xFFCE1126);
                r(c, 0, h * 2f / 3f + 0.5f, w, h, 0xFF1EB53A);
                return true;
            case "HR":
                h3(c, w, h, 0xFFFF0000, 0xFFFFFFFF, 0xFF171796);
                r(c, w * 0.42f, h * 0.32f, w * 0.58f, h * 0.66f, 0xFFFF0000);
                return true;
            case "RS": h3(c, w, h, 0xFFC6363C, 0xFF0C4076, 0xFFFFFFFF); return true;
            case "CY":
                r(c, 0, 0, w, h, 0xFFFFFFFF);
                oval.set(w * 0.5f - w * 0.24f, h * 0.46f - h * 0.16f, w * 0.5f + w * 0.24f, h * 0.46f + h * 0.16f);
                fill.setColor(0xFFD57800);
                c.drawOval(oval, fill);
                return true;
            case "VN":
                r(c, 0, 0, w, h, 0xFFDA251D);
                star(c, 0xFFFFFF00, w * 0.5f, h * 0.5f, h * 0.26f);
                return true;
            case "TH":
                r(c, 0, 0, w, h, 0xFFA51931);
                r(c, 0, h * 0.17f, w, h * 0.83f, 0xFFF4F5F8);
                r(c, 0, h * 0.33f, w, h * 0.67f, 0xFF2D2A4A);
                return true;
            case "MX":
                v3(c, w, h, 0xFF006847, 0xFFFFFFFF, 0xFFCE1126);
                circle(c, w * 0.5f, h * 0.5f, h * 0.11f, 0xFF8C5A2B);
                return true;
            case "AR":
                h3(c, w, h, 0xFF74ACDF, 0xFFFFFFFF, 0xFF74ACDF);
                circle(c, w * 0.5f, h * 0.5f, h * 0.12f, 0xFFF6B40E);
                return true;
            case "CL":
                h2(c, w, h, 0xFFFFFFFF, 0xFFD52B1E);
                r(c, 0, 0, w * 0.36f, h * 0.5f, 0xFF0039A6);
                star(c, 0xFFFFFFFF, w * 0.18f, h * 0.25f, h * 0.13f);
                return true;
            case "ZA":
                h2(c, w, h, 0xFFE03C31, 0xFF001489);
                r(c, 0, h * 0.36f, w, h * 0.64f, 0xFF007749);
                tri(c, 0xFF007749, 0, 0, w * 0.45f, h * 0.5f, 0, h);
                tri(c, 0xFF111111, 0, h * 0.15f, w * 0.28f, h * 0.5f, 0, h * 0.85f);
                return true;
            default:
                return false;
        }
    }
}
