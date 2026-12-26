using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace DanyaVPN.UI;

/// <summary>
/// Пункт контекстного меню трея с DPI-независимым расчётом размеров и отступов.
/// </summary>
public sealed class TrayMenuItem : WinForms.ToolStripMenuItem
{
    public TrayMenuItem() : this("") { }

    public TrayMenuItem(string text) : base(text)
    {
        Margin = WinForms.Padding.Empty;
        Padding = WinForms.Padding.Empty;
    }

    public TrayMenuItem(string text, Image? image, EventHandler? onClick) : base(text, image, onClick)
    {
        Margin = WinForms.Padding.Empty;
        Padding = WinForms.Padding.Empty;
    }

    public override Size GetPreferredSize(Size constrainingSize)
    {
        float s = TrayMenuRenderer.ScaleFor(Owner);
        var font = Font ?? Owner?.Font ?? SystemFonts.MenuFont!;
        var measured = WinForms.TextRenderer.MeasureText(
            Text ?? "",
            font,
            new Size(int.MaxValue, int.MaxValue),
            WinForms.TextFormatFlags.SingleLine
                | WinForms.TextFormatFlags.NoPrefix
                | WinForms.TextFormatFlags.NoPadding);

        bool isStatus = Tag is string t && t.StartsWith("status:", StringComparison.Ordinal);
        bool isRoute = Tag is "route";
        int leftX = TrayMenuRenderer.S(TrayMenuRenderer.HasDotColumn(Tag) ? 32f : 16f, s);
        int rightPad = TrayMenuRenderer.S(HasDropDownItems ? 38f : 18f, s);
        int minW = TrayMenuRenderer.S(isRoute ? 176f : 236f, s);
        int maxW = TrayMenuRenderer.S(360f, s);
        int w = Math.Clamp(leftX + measured.Width + rightPad, minW, maxW);
        int h = Math.Max(
            measured.Height + TrayMenuRenderer.S(isStatus ? 10f : 14f, s),
            TrayMenuRenderer.S(isStatus ? 30f : 34f, s));
        return new Size(w, h);
    }
}

/// <summary>
/// Разделитель контекстного меню трея с фиксированной DPI-масштабированной высотой.
/// </summary>
public sealed class TrayMenuSeparator : WinForms.ToolStripSeparator
{
    public TrayMenuSeparator()
    {
        Margin = WinForms.Padding.Empty;
        Padding = WinForms.Padding.Empty;
    }

    public override Size GetPreferredSize(Size constrainingSize)
    {
        float s = TrayMenuRenderer.ScaleFor(Owner);
        return new Size(TrayMenuRenderer.S(120f, s), TrayMenuRenderer.S(11f, s));
    }
}

/// <summary>
/// Кастомный DPI-aware рендерер контекстного меню в трее под тёмную и светлую темы DanyaVPN.
/// Без импортов Avalonia во избежание конфликтов имён Color/Font.
/// </summary>
public sealed class TrayMenuRenderer(Func<bool> isDark) : WinForms.ToolStripRenderer
{
    sealed record MenuPalette(
        Color Bg,
        Color Border,
        Color Hover,
        Color Sep,
        Color Text,
        Color Muted,
        Color Dim,
        Color Acc,
        Color Warn,
        Color Err);

    static readonly MenuPalette DarkPal = new(
        Bg: Color.FromArgb(0x15, 0x1A, 0x23),
        Border: Color.FromArgb(0x2A, 0x33, 0x42),
        Hover: Color.FromArgb(0x23, 0x2B, 0x3A),
        Sep: Color.FromArgb(0x23, 0x2B, 0x38),
        Text: Color.FromArgb(0xED, 0xF2, 0xF7),
        Muted: Color.FromArgb(0xA2, 0xAE, 0xBD),
        Dim: Color.FromArgb(0x6F, 0x7C, 0x8C),
        Acc: Color.FromArgb(0x3D, 0xE4, 0xAF),
        Warn: Color.FromArgb(0xF2, 0xB3, 0x3D),
        Err: Color.FromArgb(0xFF, 0x7A, 0x7A));

    static readonly MenuPalette LightPal = new(
        Bg: Color.FromArgb(0xFF, 0xFF, 0xFF),
        Border: Color.FromArgb(0xD6, 0xDC, 0xE6),
        Hover: Color.FromArgb(0xEE, 0xF2, 0xF7),
        Sep: Color.FromArgb(0xE4, 0xE8, 0xF0),
        Text: Color.FromArgb(0x14, 0x19, 0x23),
        Muted: Color.FromArgb(0x4E, 0x5A, 0x6A),
        Dim: Color.FromArgb(0x6B, 0x76, 0x85),
        Acc: Color.FromArgb(0x0F, 0x9A, 0x6A),
        Warn: Color.FromArgb(0xA8, 0x66, 0x0A),
        Err: Color.FromArgb(0xC5, 0x30, 0x30));

    MenuPalette Pal => isDark() ? DarkPal : LightPal;

    public static Color BackColorFor(bool dark) => dark ? DarkPal.Bg : LightPal.Bg;

    internal static float ScaleFor(WinForms.ToolStrip? owner) =>
        (owner?.DeviceDpi is > 0 ? owner.DeviceDpi : 96) / 96f;

    static float ScaleFor(Graphics g) =>
        (g.DpiX > 0 ? g.DpiX : 96f) / 96f;

    internal static int S(float px, float scale) => (int)Math.Round(px * scale);

    internal static bool HasDotColumn(object? tag) =>
        tag is "route" or "status:on" or "status:wait" or "status:err" or "status:off";

    protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
    {
        using var b = new SolidBrush(Pal.Bg);
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderImageMargin(WinForms.ToolStripRenderEventArgs e)
    {
        // Без дефолтной светлой полосы слева
    }

    protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
    {
        // На Windows 11 нативную скруглённую рамку рисует DWM через Gfx.DarkTitleBar.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

        var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        using var p = new Pen(Pal.Border, 1f);
        e.Graphics.DrawRectangle(p, r);
    }

    protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || (!e.Item.Selected && !e.Item.Pressed))
            return;

        var g = e.Graphics;
        float s = e.Item.Owner is not null ? ScaleFor(e.Item.Owner) : ScaleFor(g);
        float mx = 6f * s;
        float my = 2f * s;
        float rad = 8f * s;
        var prevSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(mx, my, Math.Max(0f, e.Item.Width - mx * 2f), Math.Max(0f, e.Item.Height - my * 2f));
        using var path = Gfx.Round(rect, rad);
        using var brush = new SolidBrush(Pal.Hover);
        g.FillPath(brush, path);
        g.SmoothingMode = prevSmooth;
    }

    protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
    {
        var g = e.Graphics;
        float s = e.Item.Owner is not null ? ScaleFor(e.Item.Owner) : ScaleFor(g);
        int xPad = S(12f, s);
        int y = e.Item.Height / 2;
        using var p = new Pen(Pal.Sep, 1f);
        g.DrawLine(p, xPad, y, e.Item.Width - xPad, y);
    }

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        var p = Pal;
        var tag = e.Item.Tag as string;
        var g = e.Graphics;
        float s = e.Item.Owner is not null ? ScaleFor(e.Item.Owner) : ScaleFor(g);

        bool hasDotCol = HasDotColumn(tag);
        int leftX = S(hasDotCol ? 32f : 16f, s);
        int rightPad = S(e.Item is WinForms.ToolStripMenuItem { HasDropDownItems: true } ? 38f : 18f, s);

        Color? dotColor = tag switch
        {
            "status:on" => p.Acc,
            "status:wait" => p.Warn,
            "status:err" => p.Err,
            "status:off" => p.Dim,
            "route" when e.Item is WinForms.ToolStripMenuItem { Checked: true } => p.Acc,
            _ => null,
        };

        if (dotColor is { } dc)
        {
            var prevSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float d = 7f * s;
            float dx = 16f * s;
            float dy = (e.Item.Height - d) / 2f;
            using var b = new SolidBrush(dc);
            g.FillEllipse(b, dx, dy, d, d);
            g.SmoothingMode = prevSmooth;
        }

        var textColor = tag switch
        {
            "danger" => p.Err,
            "accent" => p.Acc,
            "status:on" or "status:wait" or "status:err" or "status:off" => p.Muted,
            _ when !e.Item.Enabled => p.Dim,
            _ => p.Text,
        };

        var rect = new Rectangle(leftX, 0, Math.Max(0, e.Item.Width - leftX - rightPad), e.Item.Height);
        var font = e.TextFont ?? e.Item.Font;
        var flags = WinForms.TextFormatFlags.VerticalCenter
            | WinForms.TextFormatFlags.Left
            | WinForms.TextFormatFlags.SingleLine
            | WinForms.TextFormatFlags.EndEllipsis
            | WinForms.TextFormatFlags.NoPrefix
            | WinForms.TextFormatFlags.NoPadding;
        WinForms.TextRenderer.DrawText(g, e.Text, font, rect, textColor, flags);
    }

    protected override void OnRenderArrow(WinForms.ToolStripArrowRenderEventArgs e)
    {
        if (e.Item is null)
            return;

        var g = e.Graphics;
        float s = e.Item.Owner is not null ? ScaleFor(e.Item.Owner) : ScaleFor(g);
        var prevSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cx = e.Item.Width - 18f * s;
        float cy = e.Item.Height / 2f;
        float hw = 2.4f * s;
        float hh = 4.4f * s;
        using var pen = new Pen(e.Item.Selected ? Pal.Text : Pal.Muted, 1.6f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        g.DrawLines(pen, [new PointF(cx - hw, cy - hh), new PointF(cx + hw, cy), new PointF(cx - hw, cy + hh)]);
        g.SmoothingMode = prevSmooth;
    }
}
