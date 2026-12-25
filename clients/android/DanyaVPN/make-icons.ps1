# Рисует значок приложения (зелёный щит с буквой D на белом круге) для всех плотностей экрана.
Add-Type -AssemblyName System.Drawing
$sizes = @{ 'mdpi' = 48; 'hdpi' = 72; 'xhdpi' = 96; 'xxhdpi' = 144; 'xxxhdpi' = 192 }
foreach ($k in $sizes.Keys) {
    $s = $sizes[$k]
    $bmp = [Drawing.Bitmap]::new($s, $s)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.FillEllipse([Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(0xF3, 0xF2, 0xEE)), 1, 1, $s - 2, $s - 2)
    $m = $s * .2; $w = $s - 2 * $m
    $p = [Drawing.Drawing2D.GraphicsPath]::new()
    $pt = { param($x, $y) [Drawing.PointF]::new($m + $w * $x, $m + $w * $y) }
    $p.AddLines([Drawing.PointF[]]@((& $pt .5 .04), (& $pt .9 .18), (& $pt .9 .48)))
    $a = & $pt .9 .74; $b = & $pt .72 .88; $c = & $pt .5 .97; $p.AddBezier((& $pt .9 .48), $a, $b, $c)
    $a = & $pt .28 .88; $b = & $pt .1 .74; $c = & $pt .1 .48; $p.AddBezier((& $pt .5 .97), $a, $b, $c)
    $p.AddLines([Drawing.PointF[]]@((& $pt .1 .48), (& $pt .1 .18)))
    $p.CloseFigure()
    $g.FillPath([Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(0x1D, 0x9E, 0x75)), $p)
    $f = [Drawing.Font]::new('Segoe UI', [float]($w * .42), [Drawing.FontStyle]::Bold, [Drawing.GraphicsUnit]::Pixel)
    $sf = [Drawing.StringFormat]::new(); $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString('D', $f, [Drawing.Brushes]::White, [Drawing.RectangleF]::new($m, $m + $w * .02, $w, $w * .9), $sf)
    $g.Dispose()
    $dir = Join-Path $PSScriptRoot "res\mipmap-$k"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $bmp.Save((Join-Path $dir 'ic_launcher.png'), [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
'Значки готовы'

