using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DanyaVPN;

public sealed record Palette(
    Color Bg, Color Surface, Color Text, Color Muted, Color Border,
    Color SelBg, Color SelBorder, Color SelText, Color On, Color Off, Color OffText, Color Error, Color Hover)
{
    public static readonly Palette Light = new(
        Color.FromArgb(0xF3, 0xF2, 0xEE), Color.White, Color.FromArgb(0x1F, 0x1F, 0x1D), Color.FromArgb(0x6B, 0x6A, 0x65),
        Color.FromArgb(0xD9, 0xD7, 0xCF), Color.FromArgb(0xE6, 0xF1, 0xFB), Color.FromArgb(0x37, 0x8A, 0xDD), Color.FromArgb(0x0C, 0x44, 0x7C),
        Color.FromArgb(0x1D, 0x9E, 0x75), Color.FromArgb(0xD3, 0xD1, 0xC7), Color.FromArgb(0x5F, 0x5E, 0x5A), Color.FromArgb(0xA3, 0x2D, 0x2D),
        Color.FromArgb(0xF1, 0xEF, 0xE8));

    public static readonly Palette Dark = new(
        Color.FromArgb(0x12, 0x12, 0x12), Color.FromArgb(0x1E, 0x1E, 0x1E), Color.FromArgb(0xEC, 0xEC, 0xEA), Color.FromArgb(0x9A, 0x99, 0x93),
        Color.FromArgb(0x3D, 0x3D, 0x3B), Color.FromArgb(0x0C, 0x2F, 0x52), Color.FromArgb(0x4A, 0x9B, 0xE8), Color.FromArgb(0xCF, 0xE4, 0xFA),
        Color.FromArgb(0x1D, 0x9E, 0x75), Color.FromArgb(0x3A, 0x3A, 0x38), Color.FromArgb(0xB4, 0xB2, 0xA9), Color.FromArgb(0xF0, 0x95, 0x95),
        Color.FromArgb(0x2A, 0x2A, 0x28));

    public static bool SystemIsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    public static Palette For(string theme) => theme switch
    {
        "dark" => Dark,
        "light" => Light,
        _ => SystemIsDark() ? Dark : Light,
    };
}

static class Gfx
{
    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        var d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>
    /// Логотип DanyaVPN: тёмная скруглённая плитка и три зелёные косые линии (как в окне программы).
    /// tray = true — упрощённый вид для трея: плитка цвета состояния, две белые линии (читаются в 16 px).
    /// </summary>
    public static Bitmap Logo(int size, VpnState st = VpnState.On, bool tray = false)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var bg = !tray ? Color.FromArgb(0x10, 0x14, 0x19) : st switch
        {
            VpnState.On => Color.FromArgb(0x16, 0xB9, 0x85),
            VpnState.Connecting => Color.FromArgb(0xEF, 0x9F, 0x27),
            VpnState.Error => Color.FromArgb(0xE2, 0x4B, 0x4A),
            _ => Color.FromArgb(0x6B, 0x72, 0x80),
        };
        var fg = tray ? Color.White : Color.FromArgb(0x2F, 0xD5, 0x9A);
        float s = size / 24f;
        using (var path = Round(new RectangleF(0, 0, size - 0.01f, size - 0.01f), size * (tray ? .26f : .24f)))
        using (var b = new SolidBrush(bg)) g.FillPath(b, path);
        (float, float, float, float)[] lines = tray
            ? [(6f, 13.5f, 13.5f, 6f), (10.5f, 18f, 18f, 10.5f)]
            : [(6f, 11.25f, 11.25f, 6f), (8.25f, 14.6f, 14.6f, 8.25f), (9.4f, 18f, 18f, 9.4f)]; // знак из шапки окна, уменьшенный в плитку
        using var pen = new Pen(fg, (tray ? 3.4f : 2.5f) * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        foreach (var (x1, y1, x2, y2) in lines) g.DrawLine(pen, x1 * s, y1 * s, x2 * s, y2 * s);
        // Трей, подключено: белая точка в свободном нижнем правом углу — отличие по форме, не только по цвету
        if (tray && st == VpnState.On)
        {
            float r = 3.4f * s, cx = 18.6f * s, cy = 18.6f * s;
            g.FillEllipse(Brushes.White, cx - r, cy - r, 2 * r, 2 * r);
        }
        return bmp;
    }

    public static Icon LogoIcon(int size = 32, VpnState st = VpnState.On, bool tray = false)
    {
        using var bmp = Logo(size, st, tray);
        return Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Файл .ico с несколькими размерами (PNG внутри) — значок программы.</summary>
    public static void WriteIco(string path)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
        var pngs = sizes.Select(z => { using var b = Logo(z); using var ms = new MemoryStream(); b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); }).ToList();
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int off = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(off); off += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }

    /// <summary>Старый значок-щит (больше не используется).</summary>
    public static Icon ShieldIcon(VpnState st, int size = 32)
    {
        var color = st switch
        {
            VpnState.On => Color.FromArgb(0x1D, 0x9E, 0x75),
            VpnState.Connecting => Color.FromArgb(0xEF, 0x9F, 0x27),
            VpnState.Error => Color.FromArgb(0xE2, 0x4B, 0x4A),
            _ => Color.FromArgb(0x88, 0x87, 0x80),
        };
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = size;
            using var path = new GraphicsPath();
            path.AddLines(new PointF[]
            {
                new(s * .5f, s * .04f), new(s * .9f, s * .18f), new(s * .9f, s * .48f),
            });
            path.AddBezier(s * .9f, s * .48f, s * .9f, s * .74f, s * .72f, s * .88f, s * .5f, s * .97f);
            path.AddBezier(s * .5f, s * .97f, s * .28f, s * .88f, s * .1f, s * .74f, s * .1f, s * .48f);
            path.AddLines(new PointF[] { new(s * .1f, s * .48f), new(s * .1f, s * .18f) });
            path.CloseFigure();
            using var b = new SolidBrush(color);
            g.FillPath(b, path);
            using var f = new Font("Segoe UI", s * .42f, FontStyle.Bold, GraphicsUnit.Pixel);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("D", f, Brushes.White, new RectangleF(0, s * .02f, s, s * .9f), sf);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void DarkTitleBar(IntPtr hwnd, bool dark)
    {
        int v = dark ? 1 : 0;
        int round = 2; // DWMWCP_ROUND
        int borderColor = dark ? 0x00382A22 : 0x00DED1C8; // COLORREF 0x00BBGGRR: #222A38 / #C8D1DE
        try { DwmSetWindowAttribute(hwnd, 20, ref v, 4); } catch { }
        try { DwmSetWindowAttribute(hwnd, 33, ref round, 4); } catch { }
        try { DwmSetWindowAttribute(hwnd, 34, ref borderColor, 4); } catch { }
    }
}
