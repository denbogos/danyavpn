using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using PathShape = Avalonia.Controls.Shapes.Path;

namespace DanyaVPN.UI;

/// <summary>Все SVG-иконки из wwwroot/index.html, отрисованные векторно через Avalonia Geometry.</summary>
public static class Icons
{
    static readonly Dictionary<string, (double ViewBox, string Data)> Paths = new()
    {
        ["logo"] = (24, "M7 15.5L15.5 7 M8.5 20L20 8.5 M4 11L11 4"),
        ["plus"] = (24, "M12 5v14 M5 12h14"),
        ["gear"] = (24, "M15 12a3 3 0 1 1-6 0a3 3 0 1 1 6 0 M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"),
        ["power"] = (24, "M12 3v8 M6.3 7.3a8 8 0 1 0 11.4 0"),
        ["gauge"] = (24, "M4.5 16a8 8 0 1 1 15 0 M12 16l4-5 M13 16a1 1 0 1 1-2 0a1 1 0 1 1 2 0"),
        ["dots"] = (24, "M6.3 12a1.3 1.3 0 1 1-2.6 0a1.3 1.3 0 1 1 2.6 0 M13.3 12a1.3 1.3 0 1 1-2.6 0a1.3 1.3 0 1 1 2.6 0 M20.3 12a1.3 1.3 0 1 1-2.6 0a1.3 1.3 0 1 1 2.6 0"),
        ["chev"] = (24, "M9 6l6 6-6 6"),
        ["search"] = (24, "M17.5 11a6.5 6.5 0 1 1-13 0a6.5 6.5 0 1 1 13 0 M20 20l-4-4"),
        ["check"] = (24, "M4 12l5 5L20 6"),
        ["okc"] = (24, "M21 12a9 9 0 1 1-18 0a9 9 0 1 1 18 0 M8 12.2l2.7 2.7L16 9.6"),
        ["down"] = (24, "M12 4v12 M6 10l6 6 6-6 M5 20h14"),
        ["clip"] = (24, "M9 2h6a1 1 0 0 1 1 1v2a1 1 0 0 1-1 1H9a1 1 0 0 1-1-1V3a1 1 0 0 1 1-1z M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"),
        ["link"] = (24, "M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7-7l-1.7 1.7 M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7 7l1.7-1.7"),
        ["wifi"] = (24, "M4 9.5a12 12 0 0 1 16 0 M7 13a7.5 7.5 0 0 1 10 0 M10 16.5a3 3 0 0 1 4 0 M12.6 19.5a0.6 0.6 0 1 1-1.2 0a0.6 0.6 0 1 1 1.2 0"),
        ["arrDown"] = (24, "M12 4v15 M6 13l6 6 6-6"),
        ["arrUp"] = (24, "M12 20V5 M6 11l6-6 6 6"),
        ["arrDownOpen"] = (16, "M8 2.5v10.5 M3.8 8.8L8 13l4.2-4.2"),
        ["arrUpOpen"] = (16, "M8 13.5V3 M3.8 7.2L8 3l4.2 4.2"),
        ["info"] = (24, "M21 12a9 9 0 1 1-18 0a9 9 0 1 1 18 0 M12 11v5 M12 8h.01"),
        ["x"] = (24, "M6 6l12 12 M18 6L6 18"),
        ["refresh"] = (24, "M20 11a8 8 0 1 0-2.3 5.7 M20 4v7h-7"),
        ["bolt"] = (24, "M13 2L3 14h9l-1 8 10-12h-9l1-8z"),
        ["file"] = (24, "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M12 18v-6 M9 15l3-3 3 3"),
        ["shield"] = (24, "M12 3l7 4v5c0 4.6-3 7.8-7 9-4-1.2-7-4.4-7-9V7l7-4z M9 12l2 2 4-4"),
        ["winMin"] = (20, "M3 10h14"),
        ["appearance"] = (24, "M12 2 A10 10 0 1 0 12 22 H13 C16 22 17 19 15 17 C13 15 14 13 17 13 H19 C24 13 22 2 12 2 Z M7 11 h1 M10 7 h1 M15 7 h1 M18 10 h1"),
        ["winExpand"] = (20, "M4 4h12v12H4Z"),
        ["winRestore"] = (20, "M3 7h10v10H3Z M7 7V3h10v10h-4"),
        ["winClose"] = (20, "M3 3l14 14 M17 3 3 17"),
    };

    public static Control Make(string name, double size = 18, double strokeWidth = 1.9, string? brushKey = null, IBrush? stroke = null, bool fillDots = false)
    {
        var (vb, data) = Paths[name];
        var canvas = new Canvas { Width = vb, Height = vb };
        var path = new PathShape
        {
            Data = Geometry.Parse(data),
            StrokeThickness = strokeWidth,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        if (stroke is not null) path.Stroke = stroke;
        else if (brushKey is not null) path.Bind(Shape.StrokeProperty, path.GetResourceObservable(brushKey));
        else path.Bind(Shape.StrokeProperty, path.GetResourceObservable("TextBrush"));
        if (fillDots)
        {
            if (stroke is not null) path.Fill = stroke;
            else if (brushKey is not null) path.Bind(Shape.FillProperty, path.GetResourceObservable(brushKey));
        }
        canvas.Children.Add(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas,
            IsHitTestVisible = false,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
    }

    public static PathShape MakePath(string name, double strokeWidth = 1.9)
    {
        var (_, data) = Paths[name];
        return new PathShape
        {
            Data = Geometry.Parse(data),
            StrokeThickness = strokeWidth,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
    }

    public static Control MakeDualArrows(double size = 16)
    {
        var canvas = new Canvas { Width = 20, Height = 20 };
        var down = new PathShape
        {
            Data = Geometry.Parse("M6.5 3.5v13 M3.5 13.5l3 3 3-3"),
            StrokeThickness = 1.75,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        down.Bind(Shape.StrokeProperty, down.GetResourceObservable("AccBrush"));
        var up = new PathShape
        {
            Data = Geometry.Parse("M13.5 16.5v-13 M10.5 6.5l3-3 3 3"),
            StrokeThickness = 1.75,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        up.Bind(Shape.StrokeProperty, up.GetResourceObservable("UpBrush"));
        canvas.Children.Add(down);
        canvas.Children.Add(up);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas,
            IsHitTestVisible = false,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
    }
}
