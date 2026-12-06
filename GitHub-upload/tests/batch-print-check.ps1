# Self-check for core\BatchPrint.cs. Needs Excel and the built V-TOOL.exe; prints nothing on paper.
#   powershell -NoProfile -STA -ExecutionPolicy Bypass -File tests\batch-print-check.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'V-TOOL.exe'))
$bf = [Reflection.BindingFlags]'Static,NonPublic,Public,Instance'
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }

# A workbook with two 3+ page sheets (only the first is active when opened), one hidden sheet with data.
$dir = Join-Path $env:TEMP ('vtool-print-check-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir | Out-Null
$xlsx = Join-Path $dir 'check.xlsx'
$xl = New-Object -ComObject Excel.Application; $xl.DisplayAlerts = $false
$wb = $xl.Workbooks.Add(); while ($wb.Sheets.Count -lt 3) { [void]$wb.Sheets.Add() }
$wb.Sheets.Item(1).Range('A1:A150').Value2 = 'x'
$wb.Sheets.Item(2).Range('A1:A150').Value2 = 'x'
$wb.Sheets.Item(3).Range('A1:A150').Value2 = 'x'; $wb.Sheets.Item(3).Visible = 0
$wb.Sheets.Item(1).Activate()
$wb.SaveAs($xlsx, 51); $wb.Close($false); $xl.Quit(); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($xl)

$printer = (New-Object System.Drawing.Printing.PrinterSettings).PrinterName
$type = $asm.GetType('VietDang.VTool.FilePrinter')

# File search ignores case and Vietnamese accents, keeping positions so the found part can be marked.
$find = $asm.GetType('VietDang.VTool.Wpf.Ui').GetMethod('FindFolded', $bf)
function VN($s) { [regex]::Unescape($s) } # this file is plain ASCII, which PowerShell 5 reads right
Assert ($find.Invoke($null, [object[]]@((VN 'B\u00e1o c\u00e1o \u0110\u01a1n h\u00e0ng.xlsx'), 'don hang')) -eq 8) 'search without accents finds the accented name'
Assert ($find.Invoke($null, [object[]]@((VN 'T\u00e0i li\u1ec7u.docx'), (VN 'T\u00c0I'))) -eq 0) 'search ignores case'
Assert ($find.Invoke($null, [object[]]@((VN 'T\u00e0i li\u1ec7u.docx'), 'tai lieu x')) -eq -1) 'search misses what is not there'
$a4 = $asm.GetType('VietDang.VTool.PaperChoice').GetField('All', $bf).GetValue($null) | Where-Object { $_.GetType().GetField('Name', $bf).GetValue($_) -eq 'A4' }
$office = [Activator]::CreateInstance($type, $bf, $null, [object[]]@([string]$printer, $a4.psobject.BaseObject), $null)
try {
    $pages = $type.GetMethod('CountPages', $bf).Invoke($office, [object[]]@([string]$xlsx))
    Assert ($pages -ge 6 -and $pages -le 12) "counts every visible sheet, skips the hidden one ($pages pages)"
    Assert ($type.GetField('Sheets', $bf).GetValue($office) -eq 2) 'sheet count leaves out the hidden sheet'
    # "Only sheet 2": the 2nd visible tab; a sheet the file does not have leaves nothing to print.
    $parse = $type.GetMethod('TryParseNumbers', $bf)
    $call = [object[]]@('1, 3-5', $null); Assert ($parse.Invoke($null, $call) -and (@($call[1]) -join ',') -eq '1,3,4,5') 'sheet list "1, 3-5" reads as 1,3,4,5'
    $call = [object[]]@('', $null); Assert ($parse.Invoke($null, $call) -and $call[1] -eq $null) 'blank sheet list means every sheet'
    foreach ($bad in '0', 'a', '5-3', '1-2-3') { $call = [object[]]@($bad, $null); Assert (-not $parse.Invoke($null, $call)) "sheet list '$bad' is refused" }
    $only = $type.GetField('OnlySheets', $bf)
    $only.SetValue($office, [Collections.Generic.HashSet[int]][int[]]@(2))
    $second = $type.GetMethod('CountPages', $bf).Invoke($office, [object[]]@([string]$xlsx))
    Assert ($second -gt 0 -and $second -lt $pages -and $type.GetField('Sheets', $bf).GetValue($office) -eq 2) "only sheet 2: $second of $pages pages, sheet count still 2"
    $only.SetValue($office, [Collections.Generic.HashSet[int]][int[]]@(3))
    Assert ($type.GetMethod('CountPages', $bf).Invoke($office, [object[]]@([string]$xlsx)) -eq 0) 'only sheet 3 (hidden, so not a tab): nothing to print'
    $only.SetValue($office, $null)
    $pdf = Join-Path $dir 'check.pdf'
    $xl = New-Object -ComObject Excel.Application; $wb = $xl.Workbooks.Open($xlsx, 0, $true); $wb.ExportAsFixedFormat(0, $pdf); $wb.Close($false); $xl.Quit(); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($xl)
    $pdfPages = $type.GetMethod('CountPages', $bf).Invoke($office, [object[]]@([string]$pdf))
    Assert ($pdfPages -ge 3) "reads PDF page count ($pdfPages pages)"
    Assert ($type.GetField('Sheets', $bf).GetValue($office) -eq 0) 'a PDF has no sheets'
    $missing = $null
    try { $type.GetMethod('CountPages', $bf).Invoke($office, [object[]]@([string](Join-Path $dir 'none.xlsx'))) } catch { $missing = $_.Exception.InnerException }
    Assert ($missing -is [InvalidOperationException]) 'missing file gives a readable error'
} finally { $office.Dispose() }

# Changing 1-sided/2-sided must leave the printer's per-user setting exactly as it was.
$dup = $asm.GetType('VietDang.VTool.DuplexOverride')
function Get-UserDevMode {
    $h = $dup.GetMethod('Open', $bf).Invoke($null, [object[]]@([string]$printer))
    try { $b = $dup.GetMethod('ReadUserDevMode', $bf).Invoke($null, [object[]]@($h)); if ($b) { [Convert]::ToBase64String($b) } else { '' } }
    finally { [void]$dup.GetMethod('ClosePrinter', $bf).Invoke($null, [object[]]@($h)) }
}
$before = Get-UserDevMode
$oneSided = [Enum]::Parse($asm.GetType('VietDang.VTool.DuplexChoice'), 'OneSided')
$trays = @((New-Object System.Drawing.Printing.PrinterSettings).PaperSources)
$tray = [int16]$(if ($trays.Count -gt 1) { $trays[1].RawKind } else { 0 }) # 0 (no change) on a printer without trays
$override = $dup.GetMethod('Apply', $bf).Invoke($null, [object[]]@([string]$printer, $oneSided, $tray))
$override.Dispose()
Assert ((Get-UserDevMode) -eq $before) "printer setting (1-sided, tray $tray) restored on $printer"
Assert ((Get-ItemProperty 'HKCU:\Software\VietDang\V-TOOL' -Name PrintDuplexRestore).PrintDuplexRestore -eq '') 'crash-recovery marker cleared'

# A sheet's saved printer settings (2-sided) must be rewritten to the chosen mode, or Excel ignores the app's choice.
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$saved = Join-Path $dir 'saved.xlsx'
$xl = New-Object -ComObject Excel.Application; $xl.DisplayAlerts = $false
$wb = $xl.Workbooks.Add(); $wb.Sheets.Item(1).PageSetup.Orientation = 2 # makes Excel save the printer settings in the file
$wb.SaveAs($saved, 51); $wb.Close($false)
$long = [Enum]::Parse($asm.GetType('VietDang.VTool.DuplexChoice'), 'LongEdge')
function Get-Saved($offset) { # dmDuplex at 94, dmDefaultSource at 88
    $zip = [IO.Compression.ZipFile]::OpenRead($saved)
    try { $zip.Entries | Where-Object FullName -like 'xl/printerSettings/*' | ForEach-Object { $s = $_.Open(); $m = New-Object IO.MemoryStream; $s.CopyTo($m); $s.Dispose(); [BitConverter]::ToInt16($m.ToArray(), $offset) } }
    finally { $zip.Dispose() }
}
$dup.GetMethod('PatchPackage', $bf).Invoke($null, [object[]]@([string]$saved, [string]$printer, $long, [int16]0))
$dup.GetMethod('PatchPackage', $bf).Invoke($null, [object[]]@([string]$saved, [string]$printer, $oneSided, $tray))
$modes = @(Get-Saved 94)
Assert ($modes.Count -gt 0 -and -not ($modes -ne 1)) "saved sheet printer settings rewritten 2-sided -> 1-sided ($($modes.Count) found)"
if ($tray -ne 0) { $bins = @(Get-Saved 88); Assert (-not ($bins -ne $tray)) "saved sheet printer settings take tray $tray" }
$wb = $xl.Workbooks.Open($saved, 0, $true); $wb.Close($false); $xl.Quit(); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($xl)
Assert $true 'rewritten file still opens in Excel'
Remove-Item $dir -Recurse -Force
