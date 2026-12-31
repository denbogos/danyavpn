using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace DanyaVPN.UI;

/// <summary>
/// Точные цветовые токены из wwwroot/index.html для тёмной (#0A0D13, мята #3DE4AF)
/// и светлой (#EEF1F6, изумруд #0F9A6A) тем с радиальными световыми пятнами без прожорливого blur.
/// </summary>
public static class ThemeResources
{
    static Color C(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
    static Color Hex(string hex) => Color.Parse(hex);
    static Color Alpha(string hex, double opacity)
    {
        var c = Color.Parse(hex);
        return Color.FromArgb((byte)Math.Clamp(Math.Round(opacity * 255), 0, 255), c.R, c.G, c.B);
    }

    static SolidColorBrush Solid(Color c) => new(c);

    static RadialGradientBrush Blob(Color core, double radius = 0.50) => new()
    {
        Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
        RadiusX = new RelativeScalar(radius, RelativeUnit.Relative),
        RadiusY = new RelativeScalar(radius, RelativeUnit.Relative),
        GradientStops = new GradientStops
        {
            new(core, 0.0),
            new(C((byte)(core.A * 0.62), core.R, core.G, core.B), 0.34),
            new(C((byte)(core.A * 0.22), core.R, core.G, core.B), 0.68),
            new(C(0, core.R, core.G, core.B), 1.0),
        }
    };

    public static void Apply(IResourceDictionary res, bool dark, bool amoled=false)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        if (dark)
        {
            res["BgColor"] = Hex("#090D14");
            res["BgBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Hex("#0F382F"), 0.0),
                    new(Hex("#080F13"), 0.48),
                    new(Hex("#07100E"), 1.0),
                }
            };
            res["PanelBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 1.0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#1C3034", 0.88), 0.0),
                    new(Alpha("#10191F", 0.95), 1.0),
                }
            };
            res["PanelSheenBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.028), 0.0),
                    new(Alpha("#FFFFFF", 0.006), 0.48),
                    new(Alpha("#FFFFFF", 0.0), 0.85),
                }
            };
            res["Panel2Brush"] = Solid(Alpha("#1C2431", 0.88));
            res["LineBrush"] = Solid(Alpha("#FFFFFF", 0.065));
            res["LineSoftBrush"] = Solid(Alpha("#FFFFFF", 0.055));
            res["Line2Brush"] = Solid(Alpha("#FFFFFF", 0.048));
            res["RimTopBrush"] = Solid(Alpha("#FFFFFF", 0.11));
            res["HoverBrush"] = Solid(Alpha("#FFFFFF", 0.06));
            res["TextBrush"] = Solid(Hex("#EDF2F7"));
            res["TextSoftBrush"] = Solid(Alpha("#EDF2F7", 0.88));
            res["MutedBrush"] = Solid(Hex("#A2AEBD"));
            res["DimBrush"] = Solid(Hex("#8A97A8"));
            res["AccBrush"] = Solid(Hex("#3DE4AF"));
            res["AccTextBrush"] = Solid(Hex("#3DE4AF"));
            res["AccBgBrush"] = Solid(Alpha("#3DE4AF", 0.13));
            res["AccBorderBrush"] = Solid(Alpha("#3DE4AF", 0.44));
            res["AccTintBgBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#3DE4AF", 0.145), 0.0),
                    new(Alpha("#3DE4AF", 0.068), 0.50),
                    new(Alpha("#3DE4AF", 0.032), 1.0),
                }
            };
            res["AccTintBorderBrush"] = Solid(Alpha("#3DE4AF", 0.0));
            res["AccRowBorderBrush"] = Solid(Alpha("#3DE4AF", 0.16));
            res["AccBarGlow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 10, Spread = 0, Color = Alpha("#3DE4AF", 0.65) });
            res["RowHoverBrush"] = Solid(Alpha("#FFFFFF", 0.042));
            res["CountBgBrush"] = Solid(Alpha("#FFFFFF", 0.07));
            res["SegActiveBorderBrush"] = Solid(Alpha("#3DE4AF", 0.24));
            res["ShimmerBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.15, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.85, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.0), 0.0),
                    new(Alpha("#3DE4AF", 0.11), 0.46),
                    new(Alpha("#FFFFFF", 0.08), 0.54),
                    new(Alpha("#FFFFFF", 0.0), 1.0),
                }
            };
            res["AccFillBrush"] = Solid(Hex("#1FAE7C"));
            res["WarnBrush"] = Solid(Hex("#F2B33D"));
            res["ErrBrush"] = Solid(Hex("#FF7A7A"));
            res["MenuBgBrush"] = Solid(Alpha("#151A23", 0.99));
            res["DlgBgBrush"] = Solid(Hex("#131922"));
            res["VeilBrush"] = Solid(Alpha("#04080F", 0.72));
            res["CardShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 12, Blur = 30, Spread = 0, Color = C(86, 0, 0, 0) });
            res["PwShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 24, Spread = 0, Color = C(95, 0, 0, 0) });
            res["PwOnShadow"] = new BoxShadows(
                new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 26, Spread = 0, Color = Alpha("#2FC391", 0.24) },
                [new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 26, Spread = 0, Color = Alpha("#0F5F44", 0.34) }]);
            res["DlgShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 20, Blur = 48, Spread = 0, Color = C(175, 0, 4, 12) });
            res["VeilLightBrush"] = Solid(Alpha("#000000", 0.01));
            res["SegBgBrush"] = Solid(Alpha("#060A10", 0.42));
            res["SegActiveBgBrush"] = Solid(Alpha("#3DE4AF", 0.14));
            res["SegActiveShadow"] = default(BoxShadows);
            res["SegActiveHighlightBrush"] = Solid(Alpha("#FFFFFF", 0.18));
            res["TileBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 1.0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.048), 0.0),
                    new(Alpha("#FFFFFF", 0.026), 1.0),
                }
            };
            res["TileHoverBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 1.0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.085), 0.0),
                    new(Alpha("#FFFFFF", 0.048), 1.0),
                }
            };
            res["UpBrush"] = Solid(Hex("#60A5FA"));
            res["DotGlowAcc"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 6, Spread = 0, Color = Alpha("#3DE4AF", 0.42) });
            res["DotGlowWarn"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 6, Spread = 0, Color = Alpha("#F2B33D", 0.38) });
            res["DotGlowErr"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 6, Spread = 0, Color = Alpha("#FF7A7A", 0.38) });
            res["Blob1Brush"] = Blob(C(104, 18, 124, 92), 0.54);
            res["Blob2Brush"] = Blob(C(82, 30, 74, 164), 0.52);
            res["Blob3Brush"] = Blob(C(64, 84, 46, 142), 0.50);
            res["PwOffBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.15, 0.1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 0.95, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.14), 0.0),
                    new(Alpha("#FFFFFF", 0.03), 1.0),
                }
            };
            res["PwOffBorderBrush"] = Solid(Alpha("#FFFFFF", 0.20));
            res["PwIconBrush"] = Solid(Hex("#B8C2CF"));
            res["PwOnBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.32, 0.26, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.32, 0.26, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Hex("#CDFFF1"), 0.0),
                    new(Hex("#60EFC4"), 0.39),
                    new(Hex("#109F77"), 1.0),
                }
            };
            res["PwOnBorderBrush"] = Solid(Alpha("#44CCA0", 0.24));
            res["PwHaloBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#3DE4AF", 0.40), 0.0),
                    new(Alpha("#3DE4AF", 0.12), 0.48),
                    new(Alpha("#3DE4AF", 0.0), 0.74),
                }
            };
            res["PwOnIconBrush"] = Solid(Hex("#041912"));
            res["PwWaitBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.15, 0.1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 0.95, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#A5DCC8", 0.22), 0.0),
                    new(Alpha("#5A9684", 0.07), 1.0),
                }
            };
            res["WinHoverBrush"] = Solid(Alpha("#FFFFFF", 0.12));
            res["BtnShadowColor"] = C(66, 0, 0, 0);
            res["CardShadowColor"] = C(42, 0, 0, 0);
            res["DlgShadowColor"] = C(164, 0, 4, 12);
            res["InputBgBrush"] = Solid(Alpha("#FFFFFF", 0.06));
            res["PillBgBrush"] = Solid(Alpha("#62C7A3", 0.13));
            res["PillBorderBrush"] = Solid(Alpha("#62C7A3", 0.34));
            res["ToggleOffBrush"] = Solid(Alpha("#FFFFFF", 0.18));
            res["NoteBgBrush"] = Solid(Alpha("#E8B35A", 0.10));
            res["NoteBorderBrush"] = Solid(Alpha("#E8B35A", 0.35));
            res["ScrollThumbBrush"] = Solid(Alpha("#FFFFFF", 0.18));
            res["BadgeBgBrush"] = Solid(Alpha("#62C7A3", 0.11));
        }
        else
        {
            res["BgColor"] = Hex("#EAEEF5");
            res["BgBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Hex("#F3F6FB"), 0.0),
                    new(Hex("#EAEEF5"), 0.52),
                    new(Hex("#E4EFEA"), 1.0),
                }
            };
            res["PanelBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 1.0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.92), 0.0),
                    new(Alpha("#F6F9FD", 0.86), 1.0),
                }
            };
            res["PanelSheenBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.22), 0.0),
                    new(Alpha("#FFFFFF", 0.05), 0.50),
                    new(Alpha("#FFFFFF", 0.0), 0.85),
                }
            };
            res["Panel2Brush"] = Solid(Alpha("#FFFFFF", 0.94));
            res["LineBrush"] = Solid(Alpha("#0F172A", 0.07));
            res["LineSoftBrush"] = Solid(Alpha("#0F172A", 0.055));
            res["Line2Brush"] = Solid(Alpha("#0F172A", 0.045));
            res["RimTopBrush"] = Solid(Alpha("#FFFFFF", 1.0));
            res["HoverBrush"] = Solid(Alpha("#0F172A", 0.045));
            res["TextBrush"] = Solid(Hex("#141923"));
            res["TextSoftBrush"] = Solid(Alpha("#141923", 0.88));
            res["MutedBrush"] = Solid(Hex("#4E5A6A"));
            res["DimBrush"] = Solid(Hex("#556173"));
            res["AccBrush"] = Solid(Hex("#0F9A6A"));
            res["AccTextBrush"] = Solid(Hex("#0B7A53"));
            res["AccBgBrush"] = Solid(Alpha("#0F9A6A", 0.10));
            res["AccBorderBrush"] = Solid(Alpha("#0F9A6A", 0.36));
            res["AccTintBgBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#0F9A6A", 0.13), 0.0),
                    new(Alpha("#0F9A6A", 0.055), 0.50),
                    new(Alpha("#0F9A6A", 0.02), 1.0),
                }
            };
            res["AccTintBorderBrush"] = Solid(Alpha("#0F9A6A", 0.0));
            res["AccRowBorderBrush"] = Solid(Alpha("#0F9A6A", 0.18));
            res["AccBarGlow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 8, Spread = 0, Color = Alpha("#0F9A6A", 0.42) });
            res["RowHoverBrush"] = Solid(Alpha("#0F172A", 0.036));
            res["CountBgBrush"] = Solid(Alpha("#0F172A", 0.065));
            res["SegActiveBorderBrush"] = Solid(Alpha("#0F172A", 0.07));
            res["ShimmerBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.15, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.85, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.0), 0.0),
                    new(Alpha("#0F9A6A", 0.12), 0.46),
                    new(Alpha("#FFFFFF", 0.50), 0.54),
                    new(Alpha("#FFFFFF", 0.0), 1.0),
                }
            };
            res["AccFillBrush"] = Solid(Hex("#12A06F"));
            res["WarnBrush"] = Solid(Hex("#8C5808"));
            res["ErrBrush"] = Solid(Hex("#C53030"));
            res["MenuBgBrush"] = Solid(Alpha("#FFFFFF", 0.99));
            res["DlgBgBrush"] = Solid(Hex("#FFFFFF"));
            res["VeilBrush"] = Solid(Alpha("#0F172A", 0.42));
            res["CardShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 26, Spread = 0, Color = C(20, 15, 23, 42) });
            res["PwShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 24, Spread = 0, Color = C(42, 15, 23, 42) });
            res["PwOnShadow"] = new BoxShadows(
                new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 20, Spread = 0, Color = Alpha("#0F9A6A", 0.18) },
                [new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 22, Spread = 0, Color = Alpha("#0F9A6A", 0.24) }]);
            res["DlgShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 20, Blur = 48, Spread = 0, Color = C(54, 15, 23, 42) });
            res["VeilLightBrush"] = Solid(Alpha("#000000", 0.01));
            res["SegBgBrush"] = Solid(Alpha("#0F172A", 0.055));
            res["SegActiveBgBrush"] = Solid(Hex("#FFFFFF"));
            res["SegActiveShadow"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 2, Blur = 8, Spread = 0, Color = C(22, 15, 23, 42) });
            res["SegActiveHighlightBrush"] = Solid(Alpha("#FFFFFF", 0.65));
            res["TileBrush"] = Solid(Alpha("#0F172A", 0.038));
            res["TileHoverBrush"] = Solid(Alpha("#0F172A", 0.068));
            res["UpBrush"] = Solid(Hex("#2563EB"));
            res["DotGlowAcc"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 6, Spread = 0, Color = Alpha("#0F9A6A", 0.32) });
            res["DotGlowWarn"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 6, Spread = 0, Color = Alpha("#8C5808", 0.28) });
            res["DotGlowErr"] = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 6, Spread = 0, Color = Alpha("#C53030", 0.28) });
            res["Blob1Brush"] = Blob(C(96, 127, 224, 189));
            res["Blob2Brush"] = Blob(C(92, 156, 192, 255));
            res["Blob3Brush"] = Blob(C(78, 206, 178, 252));
            res["PwOffBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.15, 0.1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 0.95, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#FFFFFF", 0.96), 0.0),
                    new(Alpha("#E6EAF0", 0.84), 1.0),
                }
            };
            res["PwOffBorderBrush"] = Solid(Alpha("#0F172A", 0.11));
            res["PwIconBrush"] = Solid(Hex("#5B6472"));
            res["PwOnBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.32, 0.26, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.32, 0.26, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Hex("#39BD8F"), 0.0),
                    new(Hex("#169569"), 0.56),
                    new(Hex("#0E714F"), 1.0),
                }
            };
            res["PwOnBorderBrush"] = Solid(Alpha("#0F9A6A", 0.22));
            res["PwHaloBrush"] = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#0F9A6A", 0.28), 0.0),
                    new(Alpha("#0F9A6A", 0.08), 0.50),
                    new(Alpha("#0F9A6A", 0.0), 0.74),
                }
            };
            res["PwOnIconBrush"] = Solid(Hex("#FFFFFF"));
            res["PwWaitBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.15, 0.1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.85, 0.95, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Alpha("#62C7A3", 0.22), 0.0),
                    new(Alpha("#62C7A3", 0.07), 1.0),
                }
            };
            res["WinHoverBrush"] = Solid(Alpha("#0F172A", 0.08));
            res["BtnShadowColor"] = C(24, 15, 23, 42);
            res["CardShadowColor"] = C(20, 15, 23, 42);
            res["DlgShadowColor"] = C(44, 15, 23, 42);
            res["InputBgBrush"] = Solid(Alpha("#0F172A", 0.045));
            res["PillBgBrush"] = Solid(Alpha("#0F9A6A", 0.10));
            res["PillBorderBrush"] = Solid(Alpha("#0F9A6A", 0.30));
            res["ToggleOffBrush"] = Solid(Alpha("#0F172A", 0.16));
            res["NoteBgBrush"] = Solid(Alpha("#E8B35A", 0.14));
            res["NoteBorderBrush"] = Solid(Alpha("#8C5808", 0.30));
            res["ScrollThumbBrush"] = Solid(Alpha("#0F172A", 0.18));
            res["BadgeBgBrush"] = Solid(Alpha("#0F9A6A", 0.10));
        }
        res["AtlasOpacity"] = dark ? 1.0 : 0.84;
        if (dark && amoled)
        {
            res["BgColor"]=Colors.Black;
            res["BgBrush"]=Brushes.Black;
            res["Blob1Brush"]=res["Blob2Brush"]=res["Blob3Brush"]=Brushes.Transparent;
        }
    }
}
