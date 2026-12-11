# Self-check for the look: text contrast of the shared colours in both themes, and that the menu, the stop conditions and
# icon-only buttons work for the keyboard and screen readers. Shows no window. Needs the built V-TOOL.exe:
#   powershell -NoProfile -STA -ExecutionPolicy Bypass -File tests\ui-check.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, PresentationFramework, PresentationCore, WindowsBase
$asm = [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $PSScriptRoot) 'V-TOOL.exe'))
$bf = [Reflection.BindingFlags]'Static,NonPublic,Public,Instance'
$ui = $asm.GetType('VietDang.VTool.Wpf.Ui')
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }
function Light($c) {
    $v = foreach ($n in $c.R, $c.G, $c.B) { $x = $n / 255; if ($x -le 0.03928) { $x / 12.92 } else { [Math]::Pow(($x + 0.055) / 1.055, 2.4) } }
    0.2126 * $v[0] + 0.7152 * $v[1] + 0.0722 * $v[2]
}
function Color($name) { $ui.GetField($name, $bf).GetValue($null).Color }
$resources = $ui.GetProperty('Resources', $bf).GetValue($null, $null)

# --- Contrast (WCAG AA: 4.5 for text, 3 for controls) ---
foreach ($dark in $false, $true) {
    $ui.GetMethod('ApplyTheme', $bf).Invoke($null, [object[]]@($dark))
    $pairs = foreach ($fg in 'Text', 'Body', 'Muted') { foreach ($bg in 'WindowBg', 'Surface', 'Subtle', 'BlueSoft') { , @($fg, $bg, 4.5) } }
    $pairs += , @('Green', 'GreenSoft', 4.5); $pairs += , @('GreenBright', 'Surface', 4.5); $pairs += , @('Red', 'RedSoft', 4.5)
    $pairs += , @('Amber', 'AmberSoft', 4.5); $pairs += , @('Blue', 'BlueSoft', 4.5); $pairs += , @('Navy', 'BlueTint', 4.5); $pairs += , @('ToggleOff', 'Surface', 3)
    foreach ($p in $pairs) {
        $a = Light (Color $p[0]); $b = Light (Color $p[1])
        $ratio = ([Math]::Max($a, $b) + 0.05) / ([Math]::Min($a, $b) + 0.05)
        if ($ratio -lt $p[2]) { throw ('FAIL: {0} on {1} is {2:N2}, needs {3} (dark theme: {4})' -f $p[0], $p[1], $ratio, $p[2], $dark) }
    }
    Assert $true "contrast, dark theme: $dark"
}

# --- Every control in a tree ---
function All($node) { $node; for ($i = 0; $i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($node); $i++) { All ([Windows.Media.VisualTreeHelper]::GetChild($node, $i)) } }
function Show($element) {
    $holder = New-Object Windows.Controls.Border
    $holder.Resources.MergedDictionaries.Add($resources)
    $holder.Child = $element
    $holder.Measure((New-Object Windows.Size 860, 648)); $holder.Arrange((New-Object Windows.Rect 0, 0, 860, 648))
    [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Action] {}, [Windows.Threading.DispatcherPriority]::Background)
    $holder
}

# --- Menu: built on a bare MainWindow, whose constructor would start the tray icon and the hotkeys ---
$type = $asm.GetType('VietDang.VTool.MainWindow')
$main = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
function Field($name, $value) { $type.GetField($name, $bf).SetValue($main, $value) }
Field _selected 0 # page 0 counts as open, so checking its row below does not switch pages (or save the last page)
Field _navIcons ([Windows.Controls.TextBlock[]]::new(9)); Field _navLabels ([Windows.Controls.TextBlock[]]::new(9)); Field _navRows ([Windows.Controls.RadioButton[]]::new(9))
Field _pages ([Windows.UIElement[]]::new(9))
Field _pillTransform (New-Object Windows.Media.TranslateTransform)
$menu = Show $type.GetMethod('BuildSidebar', $bf).Invoke($main, [object[]]@($null))
$rows = @(All $menu | Where-Object { $_ -is [Windows.Controls.RadioButton] })
Assert ($rows.Count -eq 9 -and -not ($rows | Where-Object { -not $_.Focusable -or -not $_.IsTabStop -or $_.ActualHeight -ne 40 })) 'menu: nine rows the keyboard can reach'
$rows[0].IsChecked = $true
Assert (-not ($rows | Where-Object { -not [Windows.Automation.AutomationProperties]::GetName($_) })) 'menu: every row has a name'

# --- Pages ---
$owner = New-Object Windows.Window
foreach ($name in 'AutoClickPage', 'PrintPage', 'PdfPage') {
    $page = $asm.GetType("VietDang.VTool.Wpf.$name").GetConstructors('Instance,NonPublic,Public')[0].Invoke([object[]]@($owner.PSObject.BaseObject))
    try {
        $controls = @(All (Show $page) | Where-Object { $_ -is [Windows.Controls.Button] })
        $silent = @($controls | Where-Object { $_.ToolTip -and $_.Content -is [Windows.Controls.TextBlock] -and -not [Windows.Automation.AutomationProperties]::GetName($_) })
        Assert ($controls.Count -gt 0 -and $silent.Count -eq 0) "${name}: icon-only buttons have names"
        if ($name -eq 'AutoClickPage') {
            $modes = '_byCount', '_byTime', '_untilStopped' | ForEach-Object { $page.GetType().GetField($_, $bf).GetValue($page) }
            $modes[1].IsChecked = $true
            Assert (-not ($modes | Where-Object { $_.ActualHeight -le 0 }) -and -not $modes[0].IsChecked -and -not $modes[2].IsChecked) 'stop conditions: shown as radio buttons, one at a time'
        }
    }
    finally { $page.Dispose() }
}

# --- Keeping the PC awake: asked of Windows while on, and given up by itself when the time is over ---
Add-Type -Namespace Check -Name Power -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);'
function Wanted { [Check.Power]::SetThreadExecutionState(0) } # changes nothing (no flags is refused when continuous ones are set) and returns them
$type = $asm.GetType('VietDang.VTool.Wpf.UtilityPage')
$page = $type.GetConstructors('Instance,NonPublic,Public')[0].Invoke(@())
function Of($name) { $type.GetField($name, $bf).GetValue($page) }
try {
    $silent = @(All (Show $page) | Where-Object { ($_ -is [Windows.Controls.Button] -or $_ -is [Windows.Controls.ComboBox]) -and -not [Windows.Automation.AutomationProperties]::GetName($_) -and $_.Content -is [Windows.Controls.TextBlock] })
    Assert ($silent.Count -eq 0) 'UtilityPage: icon-only buttons have names'
    $start = $type.GetMethod('StartAwake', $bf)
    (Of _awake).IsChecked = $true; [void]$start.Invoke($page, @())
    Assert ((Wanted) -eq 0x80000003L) 'awake: on asks Windows to keep the PC and the screen on'
    $type.GetField('_awakeUntil', $bf).SetValue($page, [DateTime]::UtcNow.AddSeconds(-1)); (Of _awakeClock).Start()
    $frame = New-Object Windows.Threading.DispatcherFrame
    $end = New-Object Windows.Threading.DispatcherTimer; $end.Interval = [TimeSpan]::FromSeconds(1.5); $end.Add_Tick({ $end.Stop(); $frame.Continue = $false }); $end.Start()
    [Windows.Threading.Dispatcher]::PushFrame($frame)
    Assert (-not (Of _awake).IsChecked -and (Wanted) -eq 0x80000000L) 'awake: switches itself off when the time is over'
    $span = $type.GetMethod('AwakeSpan', $bf)
    Assert ($span.Invoke($null, [object[]]@(90, 0)).TotalMinutes -eq 1.5 -and $span.Invoke($null, [object[]]@(60, 1)).TotalHours -eq 1 -and $span.Invoke($null, [object[]]@(86400, 2)).TotalDays -eq 3600) 'awake: seconds, minutes and hours'
}
finally { $page.Dispose() }
