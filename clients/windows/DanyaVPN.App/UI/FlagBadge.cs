using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DanyaVPN.UI;

/// <summary>
/// Векторные скруглённые флаги стран (22×16 по умолчанию) без зависимости от системных шрифтов эмодзи и .woff2.
/// </summary>
public sealed class FlagBadge : Control
{
    public static readonly StyledProperty<string?> EmojiProperty =
        AvaloniaProperty.Register<FlagBadge, string?>(nameof(Emoji));

    public string? Emoji
    {
        get => GetValue(EmojiProperty);
        set => SetValue(EmojiProperty, value);
    }

    static FlagBadge()
    {
        AffectsRender<FlagBadge>(EmojiProperty);
    }

    public FlagBadge()
    {
        Width = 22;
        Height = 16;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
    }

    public FlagBadge(string? emoji, double width = 22, double height = 16) : this()
    {
        Width = width;
        Height = height;
        Emoji = emoji;
    }

    static string? ParseIsoCode(string? emoji)
    {
        if (string.IsNullOrWhiteSpace(emoji)) return null;
        var s = emoji.Trim();
        if (s.Length == 2 && char.IsAsciiLetter(s[0]) && char.IsAsciiLetter(s[1]))
            return s.ToUpperInvariant();
        if (s.Length >= 4 && char.IsSurrogatePair(s, 0))
        {
            int c1 = char.ConvertToUtf32(s, 0);
            int idx2 = char.IsSurrogatePair(s, 2) ? 2 : -1;
            if (idx2 > 0)
            {
                int c2 = char.ConvertToUtf32(s, idx2);
                if (c1 is >= 0x1F1E6 and <= 0x1F1FF && c2 is >= 0x1F1E6 and <= 0x1F1FF)
                    return new string([(char)('A' + c1 - 0x1F1E6), (char)('A' + c2 - 0x1F1E6)]);
            }
        }
        return null;
    }

    static IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));
    static readonly Pen DarkBorderPen = new(new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)), 0.6);
    static readonly Pen LightBorderPen = new(new SolidColorBrush(Color.FromArgb(46, 15, 23, 42)), 0.6);

    static void H3(DrawingContext ctx, double w, double h, string c1, string c2, string c3)
    {
        double s = h / 3.0;
        ctx.FillRectangle(B(c1), new Rect(0, 0, w, s + 0.3));
        ctx.FillRectangle(B(c2), new Rect(0, s, w, s + 0.3));
        ctx.FillRectangle(B(c3), new Rect(0, s * 2, w, s + 0.3));
    }

    static void H2(DrawingContext ctx, double w, double h, string c1, string c2)
    {
        ctx.FillRectangle(B(c1), new Rect(0, 0, w, h / 2 + 0.3));
        ctx.FillRectangle(B(c2), new Rect(0, h / 2, w, h / 2 + 0.3));
    }

    static void V3(DrawingContext ctx, double w, double h, string c1, string c2, string c3)
    {
        double s = w / 3.0;
        ctx.FillRectangle(B(c1), new Rect(0, 0, s + 0.3, h));
        ctx.FillRectangle(B(c2), new Rect(s, 0, s + 0.3, h));
        ctx.FillRectangle(B(c3), new Rect(s * 2, 0, s + 0.3, h));
    }

    static void Nordic(DrawingContext ctx, double w, double h, string bg, string cross, string? inner = null)
    {
        ctx.FillRectangle(B(bg), new Rect(0, 0, w, h));
        double cw = h * 0.25;
        double cx = w * 0.34;
        ctx.FillRectangle(B(cross), new Rect(cx - cw / 2, 0, cw, h));
        ctx.FillRectangle(B(cross), new Rect(0, h / 2 - cw / 2, w, cw));
        if (inner is not null)
        {
            double iw = h * 0.13;
            ctx.FillRectangle(B(inner), new Rect(cx - iw / 2, 0, iw, h));
            ctx.FillRectangle(B(inner), new Rect(0, h / 2 - iw / 2, w, iw));
        }
    }

    static void Star(DrawingContext ctx, IBrush brush, double cx, double cy, double r)
    {
        var g = new StreamGeometry();
        using (var sc = g.Open())
        {
            for (int i = 0; i < 10; i++)
            {
                double ang = -Math.PI / 2 + i * Math.PI / 5;
                double rad = i % 2 == 0 ? r : r * 0.42;
                var pt = new Point(cx + Math.Cos(ang) * rad, cy + Math.Sin(ang) * rad);
                if (i == 0) sc.BeginFigure(pt, true);
                else sc.LineTo(pt);
            }
            sc.EndFigure(true);
        }
        ctx.DrawGeometry(brush, null, g);
    }

    static void Tri(DrawingContext ctx, IBrush brush, Point p1, Point p2, Point p3)
    {
        var g = new StreamGeometry();
        using (var sc = g.Open())
        {
            sc.BeginFigure(p1, true);
            sc.LineTo(p2);
            sc.LineTo(p3);
            sc.EndFigure(true);
        }
        ctx.DrawGeometry(brush, null, g);
    }

    static void DrawGlobe(DrawingContext ctx, double w, double h)
    {
        double r = Math.Min(w, h) * 0.46;
        double cx = w / 2, cy = h / 2;
        var stroke = new Pen(B("#4DA6D6"), Math.Max(1.0, r * 0.16));
        ctx.DrawEllipse(B("#1B364B"), stroke, new Point(cx, cy), r, r);
        ctx.DrawEllipse(null, new Pen(B("#5BB9E8"), Math.Max(0.7, r * 0.11)), new Point(cx, cy), r * 0.48, r);
        ctx.DrawLine(new Pen(B("#5BB9E8"), Math.Max(0.7, r * 0.11)), new Point(cx - r * 0.96, cy), new Point(cx + r * 0.96, cy));
        ctx.DrawLine(new Pen(B("#5BB9E8"), Math.Max(0.6, r * 0.09)), new Point(cx - r * 0.78, cy - r * 0.46), new Point(cx + r * 0.78, cy - r * 0.46));
        ctx.DrawLine(new Pen(B("#5BB9E8"), Math.Max(0.6, r * 0.09)), new Point(cx - r * 0.78, cy + r * 0.46), new Point(cx + r * 0.78, cy + r * 0.46));
    }

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 1 || h <= 1) return;
        var code = ParseIsoCode(Emoji);
        if (code is null)
        {
            DrawGlobe(ctx, w, h);
            return;
        }

        double rad = Math.Clamp(h * 0.18, 2.0, 3.5);
        var rect = new Rect(0, 0, w, h);
        var clip = new RoundedRect(rect, rad);
        using (ctx.PushClip(clip))
        {
            if (!DrawFlag(ctx, code, w, h))
            {
                ctx.FillRectangle(B("#2A3648"), rect);
                var ft = new FormattedText(code, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Bold), Math.Max(7.0, h * 0.56), B("#E2E8F0"));
                ctx.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2 - 0.5));
            }
        }
        var borderPen = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light ? LightBorderPen : DarkBorderPen;
        ctx.DrawRectangle(null, borderPen, new RoundedRect(new Rect(0.3, 0.3, w - 0.6, h - 0.6), rad));
    }

    static bool DrawFlag(DrawingContext ctx, string code, double w, double h)
    {
        switch (code)
        {
            case "NL": H3(ctx, w, h, "#AE1C28", "#FFFFFF", "#21468B"); return true;
            case "DE": H3(ctx, w, h, "#111111", "#DD0000", "#FFCE00"); return true;
            case "FI": Nordic(ctx, w, h, "#FFFFFF", "#003580"); return true;
            case "SE": Nordic(ctx, w, h, "#006AA7", "#FECC00"); return true;
            case "NO": Nordic(ctx, w, h, "#BA0C2F", "#FFFFFF", "#00205B"); return true;
            case "DK": Nordic(ctx, w, h, "#C60C30", "#FFFFFF"); return true;
            case "IS": Nordic(ctx, w, h, "#02529C", "#FFFFFF", "#DC1E35"); return true;
            case "FR": V3(ctx, w, h, "#0055A4", "#FFFFFF", "#EF4135"); return true;
            case "IT": V3(ctx, w, h, "#009246", "#FFFFFF", "#CE2B37"); return true;
            case "IE": V3(ctx, w, h, "#169B62", "#FFFFFF", "#FF883E"); return true;
            case "BE": V3(ctx, w, h, "#111111", "#FAE042", "#ED2939"); return true;
            case "RO": V3(ctx, w, h, "#002B7F", "#FCD116", "#CE1126"); return true;
            case "MD": V3(ctx, w, h, "#0046AE", "#FFD200", "#CC092F"); return true;
            case "RU": H3(ctx, w, h, "#FFFFFF", "#0039A6", "#D52B1E"); return true;
            case "LU": H3(ctx, w, h, "#ED2939", "#FFFFFF", "#00A1DE"); return true;
            case "AT": H3(ctx, w, h, "#ED2939", "#FFFFFF", "#ED2939"); return true;
            case "HU": H3(ctx, w, h, "#CD2A3E", "#FFFFFF", "#436F4D"); return true;
            case "BG": H3(ctx, w, h, "#FFFFFF", "#00966E", "#D62612"); return true;
            case "EE": H3(ctx, w, h, "#0072CE", "#111111", "#FFFFFF"); return true;
            case "LT": H3(ctx, w, h, "#FDB913", "#006A44", "#C1272D"); return true;
            case "AM": H3(ctx, w, h, "#D90012", "#0033A0", "#F2A800"); return true;
            case "ES":
                ctx.FillRectangle(B("#AA151B"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#F1BF00"), new Rect(0, h * 0.25, w, h * 0.50));
                return true;
            case "LV":
                ctx.FillRectangle(B("#9E3039"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, h * 0.40, w, h * 0.20));
                return true;
            case "PL": H2(ctx, w, h, "#FFFFFF", "#DC143C"); return true;
            case "UA": H2(ctx, w, h, "#005BBB", "#FFD500"); return true;
            case "ID": H2(ctx, w, h, "#CE1126", "#FFFFFF"); return true;
            case "CH":
                ctx.FillRectangle(B("#D52B1E"), new Rect(0, 0, w, h));
                double t = h * 0.20, l = h * 0.58;
                ctx.FillRectangle(B("#FFFFFF"), new Rect((w - l) / 2, (h - t) / 2, l, t));
                ctx.FillRectangle(B("#FFFFFF"), new Rect((w - t) / 2, (h - l) / 2, t, l));
                return true;
            case "JP":
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                ctx.DrawEllipse(B("#BC002D"), null, new Point(w / 2, h / 2), h * 0.30, h * 0.30);
                return true;
            case "KR":
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                ctx.DrawEllipse(B("#0047A0"), null, new Point(w / 2, h / 2), h * 0.26, h * 0.26);
                using (ctx.PushClip(new Rect(0, 0, w, h / 2)))
                    ctx.DrawEllipse(B("#CD2E3A"), null, new Point(w / 2, h / 2), h * 0.26, h * 0.26);
                return true;
            case "US":
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                double sh = h / 13.0;
                for (int i = 0; i < 13; i += 2) ctx.FillRectangle(B("#B22234"), new Rect(0, i * sh, w, sh + 0.2));
                ctx.FillRectangle(B("#3C3B6E"), new Rect(0, 0, w * 0.44, sh * 7));
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 4; c++)
                        ctx.DrawEllipse(B("#FFFFFF"), null, new Point(w * (0.065 + c * 0.098), sh * (1.2 + r * 2.1)), 0.7, 0.7);
                return true;
            case "GB":
                ctx.FillRectangle(B("#012169"), new Rect(0, 0, w, h));
                ctx.DrawLine(new Pen(B("#FFFFFF"), h * 0.22), new Point(0, 0), new Point(w, h));
                ctx.DrawLine(new Pen(B("#FFFFFF"), h * 0.22), new Point(w, 0), new Point(0, h));
                ctx.DrawLine(new Pen(B("#C8102E"), h * 0.11), new Point(0, 0), new Point(w, h));
                ctx.DrawLine(new Pen(B("#C8102E"), h * 0.11), new Point(w, 0), new Point(0, h));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(w / 2 - h * 0.16, 0, h * 0.32, h));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, h / 2 - h * 0.16, w, h * 0.32));
                ctx.FillRectangle(B("#C8102E"), new Rect(w / 2 - h * 0.095, 0, h * 0.19, h));
                ctx.FillRectangle(B("#C8102E"), new Rect(0, h / 2 - h * 0.095, w, h * 0.19));
                return true;
            case "SG":
                H2(ctx, w, h, "#EF3340", "#FFFFFF");
                ctx.DrawEllipse(B("#FFFFFF"), null, new Point(w * 0.24, h * 0.25), h * 0.17, h * 0.17);
                ctx.DrawEllipse(B("#EF3340"), null, new Point(w * 0.285, h * 0.25), h * 0.145, h * 0.145);
                return true;
            case "TR":
                ctx.FillRectangle(B("#E30A17"), new Rect(0, 0, w, h));
                ctx.DrawEllipse(B("#FFFFFF"), null, new Point(w * 0.38, h * 0.5), h * 0.25, h * 0.25);
                ctx.DrawEllipse(B("#E30A17"), null, new Point(w * 0.43, h * 0.5), h * 0.20, h * 0.20);
                Star(ctx, B("#FFFFFF"), w * 0.64, h * 0.5, h * 0.14);
                return true;
            case "KZ":
                ctx.FillRectangle(B("#00AFCA"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#FEC50C"), new Rect(0, 0, w * 0.10, h));
                ctx.DrawEllipse(B("#FEC50C"), null, new Point(w * 0.54, h * 0.48), h * 0.20, h * 0.20);
                return true;
            case "CA":
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#FF0000"), new Rect(0, 0, w * 0.25, h));
                ctx.FillRectangle(B("#FF0000"), new Rect(w * 0.75, 0, w * 0.25, h));
                ctx.DrawEllipse(B("#FF0000"), null, new Point(w * 0.50, h * 0.48), h * 0.16, h * 0.20);
                return true;
            case "AU":
            case "NZ":
                ctx.FillRectangle(B("#00247D"), new Rect(0, 0, w, h));
                ctx.DrawLine(new Pen(B("#FFFFFF"), h * 0.11), new Point(0, 0), new Point(w * 0.48, h * 0.5));
                ctx.DrawLine(new Pen(B("#FFFFFF"), h * 0.11), new Point(w * 0.48, 0), new Point(0, h * 0.5));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(w * 0.19, 0, w * 0.10, h * 0.5));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, h * 0.20, w * 0.48, h * 0.10));
                ctx.FillRectangle(B("#CF142B"), new Rect(w * 0.215, 0, w * 0.05, h * 0.5));
                ctx.FillRectangle(B("#CF142B"), new Rect(0, h * 0.225, w * 0.48, h * 0.05));
                var starColor = code == "NZ" ? B("#CC142B") : B("#FFFFFF");
                Star(ctx, starColor, w * 0.76, h * 0.28, h * 0.09);
                Star(ctx, starColor, w * 0.84, h * 0.48, h * 0.08);
                Star(ctx, starColor, w * 0.75, h * 0.72, h * 0.10);
                Star(ctx, starColor, w * 0.65, h * 0.50, h * 0.08);
                return true;
            case "HK":
                ctx.FillRectangle(B("#DE2910"), new Rect(0, 0, w, h));
                Star(ctx, B("#FFFFFF"), w / 2, h / 2, h * 0.24);
                return true;
            case "TW":
                ctx.FillRectangle(B("#FE0000"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#000095"), new Rect(0, 0, w * 0.5, h * 0.5));
                ctx.DrawEllipse(B("#FFFFFF"), null, new Point(w * 0.25, h * 0.25), h * 0.13, h * 0.13);
                return true;
            case "IN":
                H3(ctx, w, h, "#FF9933", "#FFFFFF", "#138808");
                ctx.DrawEllipse(null, new Pen(B("#000080"), 1.0), new Point(w / 2, h / 2), h * 0.13, h * 0.13);
                return true;
            case "BR":
                ctx.FillRectangle(B("#009B3A"), new Rect(0, 0, w, h));
                var dg = new StreamGeometry();
                using (var sc = dg.Open())
                {
                    sc.BeginFigure(new Point(w / 2, h * 0.14), true);
                    sc.LineTo(new Point(w * 0.86, h / 2));
                    sc.LineTo(new Point(w / 2, h * 0.86));
                    sc.LineTo(new Point(w * 0.14, h / 2));
                    sc.EndFigure(true);
                }
                ctx.DrawGeometry(B("#FEDF00"), null, dg);
                ctx.DrawEllipse(B("#002776"), null, new Point(w / 2, h / 2), h * 0.20, h * 0.20);
                return true;
            case "CZ":
                H2(ctx, w, h, "#FFFFFF", "#D7141A");
                Tri(ctx, B("#11457E"), new Point(0, 0), new Point(w * 0.46, h / 2), new Point(0, h));
                return true;
            case "SK":
                H3(ctx, w, h, "#FFFFFF", "#0B4EA2", "#EE1C25");
                ctx.FillRectangle(B("#EE1C25"), new Rect(w * 0.20, h * 0.26, w * 0.18, h * 0.44));
                return true;
            case "PT":
                ctx.FillRectangle(B("#006600"), new Rect(0, 0, w * 0.40, h));
                ctx.FillRectangle(B("#FF0000"), new Rect(w * 0.40, 0, w * 0.60, h));
                ctx.DrawEllipse(B("#FFCC00"), null, new Point(w * 0.40, h * 0.5), h * 0.18, h * 0.18);
                return true;
            case "GR":
                ctx.FillRectangle(B("#0D5EAF"), new Rect(0, 0, w, h));
                double gs = h / 9.0;
                for (int i = 1; i < 9; i += 2) ctx.FillRectangle(B("#FFFFFF"), new Rect(0, i * gs, w, gs));
                ctx.FillRectangle(B("#0D5EAF"), new Rect(0, 0, w * 0.40, gs * 5));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(w * 0.16, 0, w * 0.08, gs * 5));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, gs * 2, w * 0.40, gs));
                return true;
            case "IL":
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#0038B8"), new Rect(0, h * 0.12, w, h * 0.16));
                ctx.FillRectangle(B("#0038B8"), new Rect(0, h * 0.72, w, h * 0.16));
                Star(ctx, B("#0038B8"), w / 2, h / 2, h * 0.18);
                return true;
            case "AE":
                H3(ctx, w, h, "#00732F", "#FFFFFF", "#111111");
                ctx.FillRectangle(B("#FF0000"), new Rect(0, 0, w * 0.25, h));
                return true;
            case "GE":
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#FF0000"), new Rect(w / 2 - h * 0.11, 0, h * 0.22, h));
                ctx.FillRectangle(B("#FF0000"), new Rect(0, h / 2 - h * 0.11, w, h * 0.22));
                return true;
            case "BY":
                ctx.FillRectangle(B("#D22730"), new Rect(0, 0, w, h * 0.67));
                ctx.FillRectangle(B("#009739"), new Rect(0, h * 0.67, w, h * 0.33));
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w * 0.14, h));
                return true;
            case "UZ":
                H3(ctx, w, h, "#1EB53A", "#FFFFFF", "#0099B5");
                ctx.FillRectangle(B("#CE1126"), new Rect(0, h / 3 - 0.5, w, 1.0));
                ctx.FillRectangle(B("#CE1126"), new Rect(0, h * 2 / 3 - 0.5, w, 1.0));
                ctx.FillRectangle(B("#0099B5"), new Rect(0, 0, w, h / 3 - 0.5));
                ctx.FillRectangle(B("#1EB53A"), new Rect(0, h * 2 / 3 + 0.5, w, h / 3));
                return true;
            case "HR":
                H3(ctx, w, h, "#FF0000", "#FFFFFF", "#171796");
                ctx.FillRectangle(B("#FF0000"), new Rect(w * 0.42, h * 0.32, w * 0.16, h * 0.34));
                return true;
            case "RS":
                H3(ctx, w, h, "#C6363C", "#0C4076", "#FFFFFF");
                return true;
            case "CY":
                ctx.FillRectangle(B("#FFFFFF"), new Rect(0, 0, w, h));
                ctx.DrawEllipse(B("#D57800"), null, new Point(w / 2, h * 0.46), w * 0.24, h * 0.16);
                return true;
            case "VN":
                ctx.FillRectangle(B("#DA251D"), new Rect(0, 0, w, h));
                Star(ctx, B("#FFFF00"), w / 2, h / 2, h * 0.26);
                return true;
            case "TH":
                ctx.FillRectangle(B("#A51931"), new Rect(0, 0, w, h));
                ctx.FillRectangle(B("#F4F5F8"), new Rect(0, h * 0.17, w, h * 0.66));
                ctx.FillRectangle(B("#2D2A4A"), new Rect(0, h * 0.33, w, h * 0.34));
                return true;
            case "MX":
                V3(ctx, w, h, "#006847", "#FFFFFF", "#CE1126");
                ctx.DrawEllipse(B("#8C5A2B"), null, new Point(w / 2, h / 2), h * 0.11, h * 0.11);
                return true;
            case "AR":
                H3(ctx, w, h, "#74ACDF", "#FFFFFF", "#74ACDF");
                ctx.DrawEllipse(B("#F6B40E"), null, new Point(w / 2, h / 2), h * 0.12, h * 0.12);
                return true;
            case "CL":
                H2(ctx, w, h, "#FFFFFF", "#D52B1E");
                ctx.FillRectangle(B("#0039A6"), new Rect(0, 0, w * 0.36, h / 2));
                Star(ctx, B("#FFFFFF"), w * 0.18, h * 0.25, h * 0.13);
                return true;
            case "ZA":
                H2(ctx, w, h, "#E03C31", "#001489");
                ctx.FillRectangle(B("#007749"), new Rect(0, h * 0.36, w, h * 0.28));
                Tri(ctx, B("#007749"), new Point(0, 0), new Point(w * 0.45, h / 2), new Point(0, h));
                Tri(ctx, B("#111111"), new Point(0, h * 0.15), new Point(w * 0.28, h / 2), new Point(0, h * 0.85));
                return true;
            default:
                return false;
        }
    }
}
