# Self-check for the QR reader, with the donation code in assets: as it is, turned, tiny, tinted, light on dark, partly
# covered, two at once, and lost in a screen-sized picture. Shows no window. Needs the built V-TOOL.exe:
#   powershell -NoProfile -STA -ExecutionPolicy Bypass -File tests\qr-check.ps1 [-Picture some.png]   (prints what is in it)
param([string]$Picture)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'V-TOOL.exe'))
$bf = [Reflection.BindingFlags]'Static,NonPublic,Public,Instance'
$reader = $asm.GetType('VietDang.VTool.QrReader')
$bank = $asm.GetType('VietDang.VTool.BankTransfer')
$field = $asm.GetType('VietDang.VTool.QrCode').GetField('Text', $bf)
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }
function Read($image, $how = 'Read') {
    $m = $reader.GetMethods($bf) | Where-Object { $_.Name -eq $how -and $_.GetParameters()[0].ParameterType -eq [Drawing.Bitmap] }
    , @($m.Invoke($null, [object[]]@($image.PSObject.BaseObject)) | ForEach-Object { $field.GetValue($_) })
}
if ($Picture) {
    $image = New-Object Drawing.Bitmap $Picture
    $time = [Diagnostics.Stopwatch]::StartNew(); $texts = Read $image
    "$($texts.Count) code(s) in $($time.ElapsedMilliseconds) ms"; $texts; $image.Dispose(); return
}

$code = New-Object Drawing.Bitmap (Join-Path $root 'assets\donate-qr.png')
$text = (Read $code)[0]
Assert ($text -like '000201*858168*') 'the donation code reads'
$pay = $bank.GetMethod('Parse', $bf).Invoke($null, [object[]]@($text))
function Part($name) { $bank.GetField($name, $bf).GetValue($pay) }
Assert ((Part Bank) -eq 'Techcombank' -and (Part Account) -eq '858168') 'and gives the bank and the account'
$broken = $text.Replace('858168', '858169')
Assert ($null -eq $bank.GetMethod('Parse', $bf).Invoke($null, [object[]]@($broken))) 'a transfer code that fails its checksum is not trusted'
foreach ($bad in '', '000201', '00020163040000', 'https://example.com') { if ($null -ne $bank.GetMethod('Parse', $bf).Invoke($null, [object[]]@($bad))) { throw "FAIL: '$bad' taken for a transfer" } }

# Draws the code at a place, size and angle on a picture, in two colours.
function Canvas($width, $height, $places, $paper = 'White', $cover = 0) {
    $image = New-Object Drawing.Bitmap $width, $height
    $g = [Drawing.Graphics]::FromImage($image)
    $g.Clear([Drawing.Color]$paper); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    foreach ($p in $places) {
        $g.ResetTransform(); $g.TranslateTransform($p[0], $p[1]); $g.RotateTransform($p[3])
        $g.DrawImage($code, [Drawing.RectangleF]::new(-$p[2] / 2, -$p[2] / 2, $p[2], $p[2]))
        if ($cover) { $g.FillEllipse([Drawing.Brushes]::OrangeRed, [Drawing.RectangleF]::new(-$cover / 2, -$cover / 2, $cover, $cover)) }
    }
    $g.Dispose(); $image
}
foreach ($angle in 0, 7, 30, 45, 90, 135, 180, 290) { if ((Read (Canvas 700 700 (, @(350, 350, 420, $angle))))[0] -ne $text) { throw "FAIL: turned $angle degrees" } }
Assert $true 'turned any way'
foreach ($size in 120, 150, 200, 333, 1000) { if ((Read (Canvas 1100 1100 (, @(550, 550, $size, 0))))[0] -ne $text) { throw "FAIL: $size pixels wide" } }
Assert $true 'from 120 to 1000 pixels wide'
Assert ((Read (Canvas 100 100 (, @(50, 50, 80, 0))) 'ReadClosely')[0] -eq $text) 'looked at closely: 80 pixels wide'
Assert ((Read (Canvas 500 500 (, @(250, 250, 400, 0)) 'White' 45))[0] -eq $text) 'a mark in the middle covers part of it'
Assert ((Read (Canvas 900 500 (@(220, 250, 300, 0), @(660, 250, 300, 12)))).Count -eq 2) 'two codes at once'

function Recolour($dark, $light) {
    $image = New-Object Drawing.Bitmap 500, 500
    $m = New-Object Drawing.Imaging.ColorMatrix
    $d = [Drawing.Color]$dark; $l = [Drawing.Color]$light
    $m.Matrix00 = $m.Matrix11 = $m.Matrix22 = 0
    $m.Matrix00 = ($l.R - $d.R) / 255; $m.Matrix01 = ($l.G - $d.G) / 255; $m.Matrix02 = ($l.B - $d.B) / 255
    $m.Matrix40 = $d.R / 255; $m.Matrix41 = $d.G / 255; $m.Matrix42 = $d.B / 255
    $a = New-Object Drawing.Imaging.ImageAttributes; $a.SetColorMatrix($m)
    $g = [Drawing.Graphics]::FromImage($image); $g.Clear($l)
    $g.DrawImage($code, (New-Object Drawing.Rectangle 60, 60, 380, 380), 0, 0, $code.Width, $code.Height, 'Pixel', $a); $g.Dispose(); $image
}
Assert ((Read (Recolour 'DarkBlue' 'LightYellow'))[0] -eq $text) 'tinted'
Assert ((Read (Recolour 'DimGray' 'DarkGray'))[0] -eq $text) 'pale'
Assert ((Read (Recolour 'White' 'Black'))[0] -eq $text) 'light on dark'

# As in a photo of a card: small, soft, on a pattern, darker towards one side. The ink grows over the light squares between.
foreach ($size in 95, 110, 130, 160) {
    $photo = Canvas 900 600 (, @(600, 300, $size, 91)) 'PowderBlue'
    $small = New-Object Drawing.Bitmap $photo, 720, 480; $soft = New-Object Drawing.Bitmap $small, 900, 600
    $g = [Drawing.Graphics]::FromImage($soft)
    $g.FillRectangle((New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Rectangle 0, 0, 900, 600), ([Drawing.Color]::FromArgb(20, 0, 0, 0)), ([Drawing.Color]::FromArgb(150, 0, 0, 0)), 20.0), 0, 0, 900, 600)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(50, 0, 110, 110)), 2
    foreach ($i in 0..60) { $g.DrawEllipse($pen, 600 - $i * 9, 300 - $i * 9, $i * 18, $i * 18) }; $g.Dispose()
    if ((Read $soft 'ReadClosely')[0] -ne $text) { throw "FAIL: as in a photo, $size pixels wide" }
}
Assert $true 'as in a photo: small, soft, patterned and unevenly lit'

$screen = Canvas 1920 1080 (, @(1500, 700, 180, 0)) 'DarkSlateGray'
$g = [Drawing.Graphics]::FromImage($screen); $font = New-Object Drawing.Font 'Consolas', 9
foreach ($line in 0..60) { $g.DrawString(('|| == ' * 30), $font, [Drawing.Brushes]::White, 10, $line * 17) }; $g.Dispose()
$time = [Diagnostics.Stopwatch]::StartNew()
Assert ((Read $screen)[0] -eq $text) 'found on a whole screen of text'
"     in $($time.ElapsedMilliseconds) ms"
Assert ((Read (New-Object Drawing.Bitmap 300, 200)).Count -eq 0 -and (Read (New-Object Drawing.Bitmap 1, 1)).Count -eq 0) 'nothing in an empty picture'
