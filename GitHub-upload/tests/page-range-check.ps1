# Self-check for the "only these pages" box: really prints Excel, Word and PDF files to "Microsoft Print to PDF" (into files, no paper)
# and checks which pages came out, by count and by orientation (portrait pages, then landscape ones).
# Needs Excel, Word and the built V-TOOL.exe:
#   powershell -NoProfile -STA -ExecutionPolicy Bypass -File tests\page-range-check.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'V-TOOL.exe'))
$bf = [Reflection.BindingFlags]'Static,NonPublic,Public,Instance'
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }
function Set-Of([int[]]$n) { if ($n.Count -eq 0) { return $null }; , ([Collections.Generic.HashSet[int]]$n) } # the comma keeps PowerShell from unrolling the set

$fp = $asm.GetType('VietDang.VTool.FilePrinter')
$printer = 'Microsoft Print to PDF'
# With "Let Windows manage my default printer" on, printing makes this the default printer: put the user's back at the end.
$defaultBefore = Get-CimInstance Win32_Printer -Filter 'Default=TRUE'
if (-not ([System.Drawing.Printing.PrinterSettings]::InstalledPrinters -contains $printer)) { throw "$printer is not installed" }

# --- Page lists ---
$runs = $fp.GetMethod('Runs', $bf)
function Show-Runs($only, $total) { ($runs.Invoke($null, [object[]]@($only, $total)) | ForEach-Object { "$($_[0])-$($_[1])" }) -join ',' }
Assert ((Show-Runs (Set-Of 1, 2, 3, 5) 10) -eq '1-3,5-5') 'runs of 1,2,3,5 are 1-3 and 5-5'
Assert ((Show-Runs $null 3) -eq '1-3') 'no list: every page in one run'
Assert ((Show-Runs (Set-Of 4, 9) 5) -eq '4-4') 'pages past the end are left out'
Assert ((Show-Runs (Set-Of 8) 5) -eq '') 'only pages past the end: nothing'
$chosen = $fp.GetMethod('Chosen', $bf)
Assert ($chosen.Invoke($null, [object[]]@((Set-Of 1, 3, 9), 5)) -eq 2) 'chosen of 1,3,9 in 5 pages is 2'
Assert ($chosen.Invoke($null, [object[]]@($null, 5)) -eq 5) 'chosen with no list is every page'
$parse = $fp.GetMethod('TryParseNumbers', $bf)
$call = [object[]]@('2-4, 7', $null); Assert ($parse.Invoke($null, $call) -and (@($call[1]) -join ',') -eq '2,3,4,7') 'page list "2-4, 7" reads as 2,3,4,7'
$call = [object[]]@('1-2000', $null); Assert ($parse.Invoke($null, $call) -and $call[1].Count -eq 2000) 'a long range such as 1-2000 is taken'

# --- Test files: 3 portrait pages, then 5 landscape ones ---
$dir = Join-Path $env:TEMP ('vtool-pages-check-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir | Out-Null
$xlsx = Join-Path $dir 'pages.xlsx'
$xl = New-Object -ComObject Excel.Application; $xl.DisplayAlerts = $false
$wb = $xl.Workbooks.Add(); while ($wb.Sheets.Count -lt 2) { [void]$wb.Sheets.Add() }
foreach ($s in 1, 2) {
    $sheet = $wb.Sheets.Item($s); $n = if ($s -eq 1) { 3 } else { 5 }
    for ($r = 1; $r -le $n; $r++) { $sheet.Cells.Item($r, 1).Value2 = "sheet $s page $r"; if ($r -gt 1) { [void]$sheet.HPageBreaks.Add($sheet.Cells.Item($r, 1)) } }
    $sheet.PageSetup.Orientation = $(if ($s -eq 1) { 1 } else { 2 }) # portrait, landscape
}
$wb.Sheets.Item(1).Activate()
$wb.SaveAs($xlsx, 51)
$pdf = Join-Path $dir 'pages.pdf'
$wb.ExportAsFixedFormat(0, $pdf)
$wb.Close($false); $xl.Quit(); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($xl)

# Word: 2 portrait pages, then a section of 2 landscape pages whose numbering restarts at 1, so "3" alone would miss.
# Written by hand: saving from a hidden Word can hang on add-ins hooked to saving (seen with Acrobat's).
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$w = 'xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"'
$margins = '<w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="708" w:footer="708" w:gutter="0"/>'
function New-Docx($path, $numbering) {
$parts = @{
    '[Content_Types].xml' = '<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>'
    '_rels/.rels' = '<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>'
    'word/document.xml' = "<?xml version=`"1.0`" encoding=`"UTF-8`"?><w:document $w><w:body>" +
        '<w:p><w:r><w:t>page 1</w:t></w:r></w:p><w:p><w:r><w:br w:type="page"/><w:t>page 2</w:t></w:r></w:p>' +
        "<w:p><w:pPr><w:sectPr><w:pgSz w:w=`"11906`" w:h=`"16838`"/>$margins</w:sectPr></w:pPr></w:p>" +
        '<w:p><w:r><w:t>page 3</w:t></w:r></w:p><w:p><w:r><w:br w:type="page"/><w:t>page 4</w:t></w:r></w:p>' +
        "<w:sectPr><w:type w:val=`"nextPage`"/><w:pgSz w:w=`"16838`" w:h=`"11906`" w:orient=`"landscape`"/>$margins$numbering</w:sectPr>" +
        '</w:body></w:document>'
}
$zip = [IO.Compression.ZipFile]::Open($path, 'Create')
try { foreach ($name in $parts.Keys) { $s = New-Object IO.StreamWriter($zip.CreateEntry($name).Open()); $s.Write($parts[$name]); $s.Dispose() } }
finally { $zip.Dispose() }
}
$docx = Join-Path $dir 'pages.docx'; New-Docx $docx '<w:pgNumType w:start="1"/>'
$plainDocx = Join-Path $dir 'plain.docx'; New-Docx $plainDocx '' # same pages, numbered 1-4 straight through
"made test files"

# --- Printing ---
$keep = $asm.GetType('VietDang.VTool.PaperChoice').GetField('All', $bf).GetValue($null) | Select-Object -Last 1 # keep each file's own paper
$optionsType = $asm.GetType('VietDang.VTool.PrintOptions')
$open = $asm.GetType('VietDang.VTool.PdfFile').GetMethod('Open', $bf)
[void][Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType = WindowsRuntime]

# Prints a file and returns the pages V-TOOL reported and the shapes of the pages that came out: P = portrait, L = landscape.
function Invoke-Print($path, $only, $copies = 1, $collate = $true, $perSheet = $false, $known = -1, $sheets = $null) {
    $out = Join-Path $dir ('out-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $out | Out-Null
    $files = [Activator]::CreateInstance($fp, $bf, $null, [object[]]@($printer, $keep.psobject.BaseObject), $null)
    try {
        $fp.GetField('OnlyPages', $bf).SetValue($files, $only)
        $fp.GetField('OnlySheets', $bf).SetValue($files, $sheets)
        $fp.GetField('OutputFolder', $bf).SetValue($files, $out)
        $options = [Activator]::CreateInstance($optionsType, $true)
        $optionsType.GetField('Copies', $bf).SetValue($options, [int]$copies)
        $optionsType.GetField('Collate', $bf).SetValue($options, [bool]$collate)
        $optionsType.GetField('SheetPerPaper', $bf).SetValue($options, [bool]$perSheet)
        $status = [Action[string]] { param($s) }
        $pages = $fp.GetMethod('Print', $bf).Invoke($files, [object[]]@([string]$path, $options, [int]$known, $status, [Threading.CancellationToken]::None))
    } finally { $files.Dispose() }
    # The spooler writes the files after the jobs are queued: wait until the queue is empty and every file can be opened alone.
    $deadline = (Get-Date).AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 300
        $busy = @(Get-PrintJob -PrinterName $printer -ErrorAction SilentlyContinue).Count -gt 0
        foreach ($f in Get-ChildItem $out -Filter *.pdf) { try { [IO.File]::Open($f.FullName, 'Open', 'Read', 'None').Dispose() } catch { $busy = $true } }
    } while ($busy -and (Get-Date) -lt $deadline)
    if ($busy) { throw "FAIL: $printer did not finish writing within 60 s" }
    $shapes = ''
    $jobs = @(Get-ChildItem $out -Filter *.pdf | Sort-Object { [int]$_.BaseName })
    foreach ($job in $jobs) {
        $d = $open.Invoke($null, [object[]]@($job.FullName))
        for ($i = 0; $i -lt $d.PageCount; $i++) { $size = $d.GetPage($i).Size; $shapes += $(if ($size.Width -gt $size.Height) { 'L' } else { 'P' }) }
    }
    [pscustomobject]@{ Pages = $pages; Shapes = $shapes; Jobs = $jobs.Count }
}

try {
    foreach ($case in @(
            @{ Name = 'Excel'; Path = $xlsx }, @{ Name = 'Word'; Path = $docx; All = 'PPLL' }, @{ Name = 'PDF'; Path = $pdf })) {
        $all = if ($case.All) { $case.All } else { 'PPPLLLLL' }
        $r = Invoke-Print $case.Path $null
        Assert ($r.Pages -eq $all.Length -and $r.Shapes -eq $all) "$($case.Name): no page list prints every page ($($r.Shapes))"
        $r = Invoke-Print $case.Path (Set-Of 2, 3)
        $want = $all.Substring(1, 2)
        Assert ($r.Pages -eq 2 -and $r.Shapes -eq $want) "$($case.Name): pages 2-3 print physical pages 2 and 3 ($($r.Shapes), want $want)"
        $r = Invoke-Print $case.Path (Set-Of 1, ($all.Length))
        $want = $all.Substring(0, 1) + $all.Substring($all.Length - 1)
        Assert ($r.Pages -eq 2 -and $r.Shapes -eq $want) "$($case.Name): pages 1,$($all.Length) print the first and the last ($($r.Shapes))"
        $r = Invoke-Print $case.Path (Set-Of ($all.Length + 1))
        Assert ($r.Pages -eq 0 -and $r.Jobs -eq 0) "$($case.Name): a page past the end prints nothing"
    }
    # Pages already counted (as the app does): Excel takes its quicker path.
    $r = Invoke-Print $xlsx (Set-Of 2, 3, 7) -known 8
    Assert ($r.Pages -eq 3 -and $r.Shapes -eq 'PPL') "Excel, pages known: 2,3,7 ($($r.Shapes))"
    # Word with a restarted section: physical page 4 is shown as page 2 of section 2.
    $r = Invoke-Print $docx (Set-Of 4)
    Assert ($r.Pages -eq 1 -and $r.Shapes -eq 'L') "Word: page 4 is the last physical page, not the one numbered 4 ($($r.Shapes))"
    $r = Invoke-Print $docx (Set-Of 2, 3) -known 4
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'PL') "Word with a restart, pages known: 2-3 are physical pages 2 and 3 ($($r.Shapes))"
    # Numbering that never restarts: the list goes to Word as plain numbers, the document itself never asked.
    $r = Invoke-Print $plainDocx (Set-Of 2, 3) -known 4
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'PL') "Word, plain numbering, pages known: 2-3 ($($r.Shapes))"
    $r = Invoke-Print $plainDocx (Set-Of 1, 4) -known 4
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'PL') "Word, plain numbering, pages known: 1,4 ($($r.Shapes))"
    $r = Invoke-Print $plainDocx (Set-Of 3, 4)
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'LL') "Word, plain numbering, pages not known: 3-4 ($($r.Shapes))"

    # Excel numbers pages through all printed sheets: 3-4 is the last of sheet 1 and the first of sheet 2.
    $r = Invoke-Print $xlsx (Set-Of 3, 4)
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'PL') "Excel: pages 3-4 run across sheets ($($r.Shapes))"
    $r = Invoke-Print $xlsx (Set-Of 3, 4) -perSheet $true
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'PL' -and $r.Jobs -eq 2) "Excel, one job per sheet: pages 3-4 still the same pages ($($r.Shapes), $($r.Jobs) jobs)"
    $r = Invoke-Print $xlsx (Set-Of 1, 2, 6) -perSheet $true
    Assert ($r.Pages -eq 3 -and $r.Shapes -eq 'PPL' -and $r.Jobs -eq 2) "Excel, one job per sheet: 1,2,6 is 1-2 of sheet 1 and page 3 of sheet 2 ($($r.Shapes))"
    # Two runs and 2 collated copies: run 1, run 2, run 1, run 2.
    $r = Invoke-Print $xlsx (Set-Of 1, 4) -copies 2
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'PLPL' -and $r.Jobs -eq 4) "Excel: 1,4 in 2 collated copies is 4 jobs in order ($($r.Shapes))"

    # Only sheet 2, then page 2: page 2 of sheet 2.
    $files = [Activator]::CreateInstance($fp, $bf, $null, [object[]]@($printer, $keep.psobject.BaseObject), $null)
    try { $fp.GetField('OnlySheets', $bf).SetValue($files, (Set-Of 2)); $counted = $fp.GetMethod('CountPages', $bf).Invoke($files, [object[]]@([string]$xlsx)) } finally { $files.Dispose() }
    Assert ($counted -eq 5) "Excel with only sheet 2 counts its 5 pages"

    # Sheet and page lists together: pages count within the chosen sheets only (sheet 1 portrait, sheet 2 landscape).
    # Were the sheet list ignored, pages 2-3 would be portrait and page 6 would exist.
    $two = Set-Of 2
    foreach ($perSheet in $false, $true) {
        $how = if ($perSheet) { 'one job per sheet' } else { 'one job' }
        $r = Invoke-Print $xlsx (Set-Of 2, 3) -sheets $two -perSheet $perSheet
        Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'LL') "Excel, only sheet 2, pages 2-3 ($how): 2 pages of sheet 2 ($($r.Shapes))"
        $r = Invoke-Print $xlsx (Set-Of 1, 5) -sheets $two -perSheet $perSheet
        Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'LL') "Excel, only sheet 2, pages 1,5 ($how): first and last of sheet 2 ($($r.Shapes))"
        $r = Invoke-Print $xlsx (Set-Of 6) -sheets $two -perSheet $perSheet
        Assert ($r.Pages -eq 0 -and $r.Jobs -eq 0) "Excel, only sheet 2, page 6 ($how): sheet 2 has 5 pages, nothing printed"
    }
    $r = Invoke-Print $xlsx (Set-Of 2, 3) -sheets $two -known 5
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'LL') "Excel, only sheet 2, pages 2-3, pages known: 2 pages of sheet 2 ($($r.Shapes))"
    $r = Invoke-Print $xlsx (Set-Of 3) -sheets (Set-Of 1)
    Assert ($r.Pages -eq 1 -and $r.Shapes -eq 'P') "Excel, only sheet 1, page 3: the last page of sheet 1 ($($r.Shapes))"
    $r = Invoke-Print $xlsx (Set-Of 3, 4) -sheets (Set-Of 1, 2)
    Assert ($r.Pages -eq 2 -and $r.Shapes -eq 'PL') "Excel, sheets 1,2, pages 3-4: across the two sheets ($($r.Shapes))"
} finally {
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    if ($defaultBefore) { [void](Invoke-CimMethod -InputObject $defaultBefore -MethodName SetDefaultPrinter) }
}
