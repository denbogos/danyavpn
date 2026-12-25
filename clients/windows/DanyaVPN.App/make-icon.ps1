# Рисует app.ico (зелёный щит с буквой D) в размерах 16–256. Запуск: pwsh -File make-icon.ps1
Add-Type -AssemblyName System.Drawing
$sizes = 16, 24, 32, 48, 64, 256
$pngs = foreach ($s in $sizes) {
    $bmp = [Drawing.Bitmap]::new($s, $s)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $p = [Drawing.Drawing2D.GraphicsPath]::new()
    $p.AddLines([Drawing.PointF[]]@([Drawing.PointF]::new($s*.5,$s*.04),[Drawing.PointF]::new($s*.9,$s*.18),[Drawing.PointF]::new($s*.9,$s*.48)))
    $p.AddBezier($s*.9,$s*.48,$s*.9,$s*.74,$s*.72,$s*.88,$s*.5,$s*.97)
    $p.AddBezier($s*.5,$s*.97,$s*.28,$s*.88,$s*.1,$s*.74,$s*.1,$s*.48)
    $p.AddLines([Drawing.PointF[]]@([Drawing.PointF]::new($s*.1,$s*.48),[Drawing.PointF]::new($s*.1,$s*.18)))
    $p.CloseFigure()
    $g.FillPath([Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(0x1D,0x9E,0x75)), $p)
    $f = [Drawing.Font]::new('Segoe UI', [float]($s*.42), [Drawing.FontStyle]::Bold, [Drawing.GraphicsUnit]::Pixel)
    $sf = [Drawing.StringFormat]::new(); $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString('D', $f, [Drawing.Brushes]::White, [Drawing.RectangleF]::new(0, $s*.02, $s, $s*.9), $sf)
    $g.Dispose()
    $ms = [IO.MemoryStream]::new(); $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}
$out = [IO.MemoryStream]::new(); $w = [IO.BinaryWriter]::new($out)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $pngs[$i]
    $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$d.Length); $w.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $w.Write($d) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'app.ico'), $out.ToArray())
'app.ico готов'
