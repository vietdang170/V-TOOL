# Self-check for the region picker: where the magnifier goes near the screen edges, and Esc closing the picker when
# another app has the keyboard. Shows no window. Needs the built V-TOOL.exe:
#   powershell -NoProfile -STA -ExecutionPolicy Bypass -File tests\capture-overlay-check.ps1 [-Picture lens.png]
param([string]$Picture)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, PresentationFramework, WindowsBase
$asm = [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $PSScriptRoot) 'V-TOOL.exe'))
$bf = [Reflection.BindingFlags]'Static,NonPublic,Public,Instance'
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }
$type = $asm.GetType('VietDang.VTool.Wpf.CaptureOverlay')
function Bare($list) { , [object[]]@($list | ForEach-Object { $_.PSObject.BaseObject }) } # reflection does not take PowerShell's wrapped objects
function Call($target, $name, [object[]]$with) { $target.GetType().GetMethod($name, $bf).Invoke($target, (Bare $with)) }
function New-Picker { $type.GetConstructors('Instance,NonPublic,Public')[0].Invoke([object[]]@($false, [Drawing.Rectangle]::Empty)) }

# --- Magnifier position, on a second monitor left of the main one ---
$bounds = $type.GetMethod('LensBounds', $bf)
$area = New-Object Drawing.Rectangle -1920, 0, 1920, 1080
$size = New-Object Drawing.Size 120, 144
function Lens($x, $y) { $bounds.Invoke($null, (Bare @((New-Object Drawing.Point $x, $y), $size, 20, $area))) }
$r = Lens -1000 500; Assert ($r.X -eq -980 -and $r.Y -eq 520) 'mid-screen: below right of the pointer'
foreach ($x in -1920, -1000, -141, -140, -139, -1) { foreach ($y in 0, 500, 915, 916, 917, 1079) {
    $r = Lens $x $y
    if (-not $area.Contains($r) -or $r.Contains($x, $y)) { throw "FAIL: at $x,$y the magnifier is at $r" }
} }
Assert $true 'every edge and corner: on the monitor and clear of the pointer'

# --- What is painted while dragging ---
$picker = New-Picker
Assert ($type.GetProperty('Choosing', $bf).GetValue($picker, $null)) 'a new picker is waiting for a region'
$mouse = { param($name, $x, $y) Call $picker $name @((New-Object Windows.Forms.MouseEventArgs ([Windows.Forms.MouseButtons]::Left), 1, $x, $y, 0)) }
& $mouse OnMouseMove 300 300
& $mouse OnMouseDown 300 300
& $mouse OnMouseMove 700 600
$lens = $type.GetField('_lens', $bf)
Assert (-not $lens.GetValue($picker).IsEmpty) 'magnifier shows while dragging'
if ($Picture) {
    $image = New-Object Drawing.Bitmap $picker.ClientSize.Width, $picker.ClientSize.Height
    $g = [Drawing.Graphics]::FromImage($image)
    Call $picker OnPaint @((New-Object Windows.Forms.PaintEventArgs $g, $picker.ClientRectangle))
    $g.Dispose()
    $part = $image.Clone((New-Object Drawing.Rectangle 250, 250, 650, 550), $image.PixelFormat)
    $part.Save($Picture); $part.Dispose(); $image.Dispose()
}
& $mouse OnMouseUp 700 600
Assert $lens.GetValue($picker).IsEmpty 'magnifier is gone once the region is chosen'
& $mouse OnMouseDown 702 450   # the right edge, grabbed 2 px off
& $mouse OnMouseMove 752 450
Assert ($type.GetField('_lensAt', $bf).GetValue($picker).X -eq 750 -and $type.GetField('_sel', $bf).GetValue($picker).Right -eq 750) 'resizing: the magnifier is on the edge itself'
& $mouse OnMouseUp 752 450
Assert $lens.GetValue($picker).IsEmpty 'magnifier is gone after resizing'

# --- Esc through the keyboard hook ---
$page = $asm.GetType('VietDang.VTool.Wpf.CapturePage').GetConstructors('Instance,NonPublic,Public')[0].Invoke((Bare @((New-Object Windows.Window))))
try {
    $key = [Runtime.InteropServices.Marshal]::AllocHGlobal(24)
    function Send($message, $vk) {
        0..5 | ForEach-Object { [Runtime.InteropServices.Marshal]::WriteInt32($key, $_ * 4, 0) }
        [Runtime.InteropServices.Marshal]::WriteInt32($key, $vk)
        $taken = (Call $page OnKey @(0, [IntPtr]$message, $key)).ToInt64() -eq 1
        [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Action] {}, [Windows.Threading.DispatcherPriority]::Background)
        $taken
    }
    $open = $page.GetType().GetField('_overlay', $bf)
    Assert (-not (Send 0x100 0x1B)) 'no picker open: Esc goes to the app in front'
    $open.SetValue($page, $picker.PSObject.BaseObject)
    Assert (-not (Send 0x100 0x1B) -and -not $picker.IsDisposed) 'region chosen: Esc is left to the picker itself'
    $fresh = New-Picker; [void]$fresh.Handle
    $open.SetValue($page, $fresh.PSObject.BaseObject)
    Assert ((Send 0x100 0x1B) -and $fresh.IsDisposed) 'choosing: Esc closes the picker without it having the keyboard'
    $open.SetValue($page, $null)
    Assert ((Send 0x100 0x1B) -and (Send 0x101 0x1B)) 'Esc held down, then released: kept from the app in front'
    Assert (-not (Send 0x100 0x1B)) 'the next Esc goes to the app in front again'
}
finally { $page.Dispose(); $picker.Dispose() }
