# Creates all icons of the app from the drawing "AppIcon" in Styles.xaml.
# Usage: powershell -ExecutionPolicy Bypass -STA -File tools\make-icons.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$root = Split-Path $PSScriptRoot
$app = Join-Path $root 'src\LocalBackup.App\Assets'
$pkg = Join-Path $root 'packaging\Assets'
New-Item -ItemType Directory -Force $app, $pkg | Out-Null

[xml]$styles = Get-Content (Join-Path $root 'src\LocalBackup.App\Styles.xaml') -Encoding UTF8
$node = $styles.ResourceDictionary.DrawingImage | Where-Object { $_.Key -eq 'AppIcon' }
$xaml = $node.OuterXml -replace 'x:Key="AppIcon"', ''
$image = [Windows.Markup.XamlReader]::Parse($xaml)

# Draws the icon centred on a canvas and returns PNG bytes.
function New-Png([int]$w, [int]$h, [double]$icon) {
    $v = New-Object Windows.Media.DrawingVisual
    $c = $v.RenderOpen()
    $c.DrawImage($image, (New-Object Windows.Rect (($w - $icon) / 2), (($h - $icon) / 2), $icon, $icon))
    $c.Close()
    $b = New-Object Windows.Media.Imaging.RenderTargetBitmap $w, $h, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($v)
    $e = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
    $m = New-Object IO.MemoryStream
    $e.Save($m)
    , $m.ToArray()
}
function Save($name, $w, $h, $icon) { [IO.File]::WriteAllBytes((Join-Path $pkg $name), (New-Png $w $h $icon)) }

# App.ico with all sizes Windows asks for
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = $sizes | ForEach-Object { , (New-Png $_ $_ $_) }
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$pos = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = [byte]($sizes[$i] % 256)
    $w.Write($s); $w.Write($s); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$pos)
    $pos += $pngs[$i].Length
}
$pngs | ForEach-Object { $w.Write([byte[]]$_) }
[IO.File]::WriteAllBytes((Join-Path $app 'App.ico'), $o.ToArray())

# Store package: tiles in every scale, app list icons in every size
foreach ($scale in 100, 125, 150, 200, 400) {
    $f = $scale / 100
    foreach ($t in @(@('Square44x44Logo', 44, 44, 40), @('Square71x71Logo', 71, 71, 44), @('Square150x150Logo', 150, 150, 80), @('Square310x310Logo', 310, 310, 150), @('Wide310x150Logo', 310, 150, 84), @('SplashScreen', 620, 300, 150), @('StoreLogo', 50, 50, 46))) {
        Save "$($t[0]).scale-$scale.png" ([int][Math]::Round($t[1] * $f)) ([int][Math]::Round($t[2] * $f)) ($t[3] * $f)
    }
}
foreach ($s in 16, 20, 24, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 256) {
    Save "Square44x44Logo.targetsize-$s.png" $s $s $s
    Save "Square44x44Logo.targetsize-${s}_altform-unplated.png" $s $s $s
    Save "Square44x44Logo.targetsize-${s}_altform-lightunplated.png" $s $s $s
}
# For the Store page
$listing = Join-Path $root 'store'
New-Item -ItemType Directory -Force $listing | Out-Null
# Store art on a light background, so the white drive stays visible in the light and the dark Store.
function New-Art([int]$w, [int]$h, [double]$icon, [double]$centerY, [string]$title) {
    $v = New-Object Windows.Media.DrawingVisual
    $c = $v.RenderOpen()
    $from = [Windows.Media.ColorConverter]::ConvertFromString('#F3F9FF'); $to = [Windows.Media.ColorConverter]::ConvertFromString('#A9D3F7')
    $c.DrawRectangle((New-Object Windows.Media.LinearGradientBrush $from, $to, 90), $null, (New-Object Windows.Rect 0, 0, $w, $h))
    $c.DrawImage($image, (New-Object Windows.Rect (($w - $icon) / 2), ($centerY - $icon / 2), $icon, $icon))
    if ($title) {
        $face = New-Object Windows.Media.Typeface (New-Object Windows.Media.FontFamily 'Segoe UI'), ([Windows.FontStyles]::Normal), ([Windows.FontWeights]::SemiBold), ([Windows.FontStretches]::Normal)
        $ink = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString('#0B3A66'))
        $t = New-Object Windows.Media.FormattedText $title, ([Globalization.CultureInfo]::InvariantCulture), ([Windows.FlowDirection]::LeftToRight), $face, 76, $ink, 1.0
        $c.DrawText($t, (New-Object Windows.Point (($w - $t.Width) / 2), ($h * 0.68)))
    }
    $c.Close()
    $b = New-Object Windows.Media.Imaging.RenderTargetBitmap $w, $h, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($v)
    $e = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
    $m = New-Object IO.MemoryStream
    $e.Save($m)
    , $m.ToArray()
}
[IO.File]::WriteAllBytes((Join-Path $listing 'StoreLogo-300.png'), (New-Art 300 300 230 150 ''))
[IO.File]::WriteAllBytes((Join-Path $listing 'StoreLogo-1080.png'), (New-Art 1080 1080 800 540 ''))
foreach ($resw in Get-ChildItem (Join-Path $root 'packaging\Strings') -Recurse -Filter Resources.resw) {
    [xml]$r = Get-Content $resw.FullName -Encoding UTF8
    $name = ($r.root.data | Where-Object { $_.name -eq 'AppName' }).value
    [IO.File]::WriteAllBytes((Join-Path $listing "$($resw.Directory.Name)\Poster-720x1080.png"), (New-Art 720 1080 520 420 $name))
}
"$((Get-ChildItem $pkg).Count) package images"
