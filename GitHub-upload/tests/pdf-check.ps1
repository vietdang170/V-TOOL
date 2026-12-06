# Self-check for core\PdfMaker.cs and FilePrinter.SavePdf. Needs Word, Excel and the built V-TOOL.exe.
#   powershell -NoProfile -STA -ExecutionPolicy Bypass -File tests\pdf-check.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $root 'V-TOOL.exe'))
$bf = [Reflection.BindingFlags]'Static,NonPublic,Public,Instance'
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }
function Call($obj, $name, $arguments) { $obj.GetType().GetMethod($name, $bf).Invoke($obj, [object[]]@(foreach ($a in $arguments) { [string]$a })) } # every argument here is a path
$countPages = $asm.GetType('VietDang.VTool.PdfFile').GetMethod('CountPages', $bf)
function Pages($pdf) { $countPages.Invoke($null, [object[]]@([string]$pdf)) } # Windows' own PDF engine must read our output

$dir = Join-Path $env:TEMP ('vtool-pdf-check-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir | Out-Null
try {
    # A 2-page Word file, a 1-sheet Excel file, a wide PNG with transparency.
    $docx = Join-Path $dir 'a.docx'; $xlsx = Join-Path $dir 'b.xlsx'; $png = Join-Path $dir 'c.png'
    $wd = New-Object -ComObject Word.Application; $wdPath = [string]$docx; $wdFormat = 16; $wdNoSave = 0
    try {
        $doc = $wd.Documents.Add(); $doc.Content.Text = 'Trang 1'; $doc.Content.InsertBreak(7); $doc.Content.InsertAfter('Trang 2')
        $doc.SaveAs([ref]$wdPath, [ref]$wdFormat); $doc.Close([ref]$wdNoSave)
    } finally { $wd.Quit([ref]$wdNoSave); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($wd) }
    $xl = New-Object -ComObject Excel.Application; $xl.DisplayAlerts = $false
    $wb = $xl.Workbooks.Add(); $wb.Sheets.Item(1).Range('A1').Value2 = 'x'; $wb.Sheets.Item(1).PageSetup.PaperSize = 9 # A4
    $wb.SaveAs($xlsx, 51); $wb.Close($false); $xl.Quit(); [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($xl)
    $bmp = New-Object Drawing.Bitmap 400, 200, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp); $g.FillEllipse([Drawing.Brushes]::Red, 0, 0, 400, 200); $g.Dispose(); $bmp.Save($png); $bmp.Dispose()

    $office = [Activator]::CreateInstance($asm.GetType('VietDang.VTool.FilePrinter'), $true)
    try {
        Call $office 'SavePdf' @([string]$docx, (Join-Path $dir 'a.pdf'))
        Call $office 'SavePdf' @([string]$xlsx, (Join-Path $dir 'b.pdf'))
        # A printer whose default paper is Letter must not turn an A4 sheet into a shrunk Letter page.
        if (Get-Printer -Name 'Microsoft Print to PDF' -ErrorAction SilentlyContinue) {
            $excel = $office.GetType().GetProperty('Excel', $bf).GetValue($office)
            $blank = $excel.Workbooks.Add() # Excel takes a printer only while a workbook is open
            [void]$office.GetType().GetMethod('SelectExcelPrinter', $bf).Invoke($null, [object[]]@($excel, 'Microsoft Print to PDF'))
            $blank.Close($false)
            Call $office 'SavePdf' @([string]$xlsx, (Join-Path $dir 'b-letter-printer.pdf'))
            $box = [regex]::Match([IO.File]::ReadAllText((Join-Path $dir 'b-letter-printer.pdf'), [Text.Encoding]::GetEncoding(28591)), '/MediaBox\s*\[\s*0 0 ([\d.]+) ([\d.]+)').Groups
            Assert ([math]::Abs([double]$box[1].Value - 595) -lt 2 -and [math]::Abs([double]$box[2].Value - 842) -lt 2) "A4 sheet stays A4 with a Letter printer ($($box[1].Value) x $($box[2].Value))"
            Assert ($excel.MapPaperSize) "Excel's own A4/Letter setting is put back"
        }
    } finally { $office.Dispose() }
    Assert ((Pages (Join-Path $dir 'a.pdf')) -eq 2) 'Word file saved as a 2-page PDF'
    Assert ((Pages (Join-Path $dir 'b.pdf')) -eq 1) 'Excel file saved as a 1-page PDF'

    $joinType = $asm.GetType('VietDang.VTool.PdfJoin')
    function Join-Pdf($target, $parts) {
        $join = $joinType.GetConstructor($bf, $null, [Type[]]@([string]), $null).Invoke([object[]]@([string]$target))
        try {
            foreach ($p in $parts) { if ($p -like '*.pdf') { [void](Call $join 'AddPdf' @([string]$p)) } else { [void](Call $join 'AddImage' @([string]$p)) } }
            Call $join 'Finish' @()
        } finally { $join.Dispose() }
    }
    $merged = Join-Path $dir 'merged.pdf'
    Join-Pdf $merged @((Join-Path $dir 'a.pdf'), (Join-Path $dir 'b.pdf'), $png)
    Assert ((Pages $merged) -eq 4) 'Word + Excel + picture merge into 4 pages, readable by Windows'
    $again = Join-Path $dir 'again.pdf'
    Join-Pdf $again @($merged, $merged)
    Assert ((Pages $again) -eq 8) 'a merged file merges again (its own output reads back)'
    $text = [IO.File]::ReadAllText($merged, [Text.Encoding]::GetEncoding(28591))
    Assert ($text -match '/MediaBox \[0 0 300(\.\d+)? 150(\.\d+)?\]') 'a 400x200 picture at 96 dpi keeps its own size (300x150 pt), not A4'

    $broken = Join-Path $dir 'broken.pdf'; [IO.File]::WriteAllText($broken, '%PDF-1.4 nothing here')
    $failed = $false
    try { Join-Pdf (Join-Path $dir 'x.pdf') @($broken) } catch { $failed = $true }
    Assert ($failed -and -not (Test-Path (Join-Path $dir 'x.pdf'))) 'a broken PDF fails and leaves no output file'
    'ALL PASSED'
}
finally { Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue }
