# Self-check for core\AgentUsage.cs. Needs the built V-TOOL.exe; add -Live to also read the real limits on this PC.
#   powershell -NoProfile -STA -ExecutionPolicy Bypass -File tests\agent-usage-check.ps1 [-Live]
param([switch]$Live)
$ErrorActionPreference = 'Stop'
$asm = [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $PSScriptRoot) 'V-TOOL.exe'))
$bf = [Reflection.BindingFlags]'Static,NonPublic,Public,Instance'
$usage = $asm.GetType('VietDang.VTool.AgentUsage')
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }
function Call($method, $arguments) { $usage.GetMethod($method, $bf).Invoke($null, [object[]]$arguments) }
function Get-Member2($of, $name) { $f = $of.GetType().GetField($name, $bf); if ($f) { $f.GetValue($of) } else { $of.GetType().GetProperty($name, $bf).GetValue($of, $null) } }
function Limits($report) { foreach ($g in (Get-Member2 $report 'Groups')) { foreach ($l in (Get-Member2 $g 'Limits')) { $l } } }
function Near($a, $b) { [Math]::Abs($a - $b) -lt 0.001 }

# --- Claude's text ---
$dot = [char]0xB7
$r = Call 'ParseClaude' @("You are using your subscription`n`nCurrent session: 25% used $dot resets Dec 11, 12:19am (Asia/Ho_Chi_Minh)`nCurrent week (all models): 3% used $dot resets Dec 17, 8:59am (Asia/Ho_Chi_Minh)`nCurrent week (Opus): 100% used`n`nLast 24h $dot 50 requests`n  94%  Start fresh")
$l = @(Limits $r)
Assert ($l.Count -eq 3) 'Claude: three limits, the tips below them left out'
Assert ((Near (Get-Member2 $l[0] 'Remaining') 0.75) -and (Get-Member2 $l[0] 'FiveHour')) 'Claude: 25% used is 75% left of the 5-hour limit'
Assert ((Get-Member2 $l[1] 'Reset').Minute -eq 59) 'Claude: reset time read'
Assert ((Get-Member2 $r 'Remaining') -eq 0) 'a used-up weekly limit makes the tray number 0'
$failed = $null; try { [void](Call 'ParseClaude' @('Not logged in')) } catch { $failed = $_.Exception.InnerException }
Assert ($failed.GetType().Name -eq 'UsageException') 'Claude: text without limits is a plain error'

$severity = $asm.GetType('VietDang.VTool.Wpf.UsageTray').GetMethod('Severity', $bf)
Assert (((0, 0.744, 0.746, 0.944, 0.946, 1 | ForEach-Object { $severity.Invoke($null, @([double]$_)) }) -join '') -eq '001122') 'colours change at 75% and 95%, as shown after rounding'

# --- Reset times, which come without a year ---
$now = [DateTime]'2026-12-31 23:00'
Assert ((Call 'ParseReset' @('Jan 1, 3am', $now)) -eq [DateTime]'2027-01-01 03:00') 'reset just after New Year is next year'
Assert ((Call 'ParseReset' @('2:30am', $now)) -eq [DateTime]'2027-01-01 02:30') 'a bare time already past today is tomorrow'
Assert ($null -eq (Call 'ParseReset' @('soon', $now))) 'an unknown form is not guessed'

# --- Antigravity's JSON (shortened from a real answer) ---
$json = '{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","description":"Models within this group: A, B","buckets":[{"id":"gemini-weekly","window":"weekly","remaining_fraction":0.46,"reset_time":"2026-12-13T03:58:10Z"},{"id":"gemini-5h","window":"5h","remaining_fraction":1,"reset_time":"2026-12-10T18:29:14Z"},{"id":"gemini-x","window":"monthly"}]},{"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":1},{"id":"3p-5h","window":"5h"}]}]}}}'
$r = Call 'ParseAntigravity' @($json)
$l = @(Limits $r)
Assert ($l.Count -eq 3 -and (Get-Member2 $l[0] 'FiveHour')) 'Antigravity: only the Gemini group, 5-hour first'
Assert ($null -eq (Get-Member2 $l[0] 'Reset')) 'Antigravity: an untouched limit shows no reset'
Assert (($l | ForEach-Object { Get-Member2 $_ 'Reset' } | Where-Object { $_ }).ToUniversalTime() -eq [DateTime]'2026-12-13 03:58:10') 'Antigravity: reset turned into local time'
Assert ((Get-Member2 $r 'Remaining') -eq 0) 'Antigravity: a fraction left out means 0'
$failed = $null; try { [void](Call 'ParseAntigravity' @('oops')) } catch { $failed = $_.Exception.InnerException }
Assert ($failed.GetType().Name -eq 'UsageException') 'Antigravity: anything else is a plain error'

Assert ((Call 'AccountIn' @('I1210 x.go:316] OAuth: authenticated successfully as someone@example.com')) -eq 'someone@example.com') 'Antigravity: account read from the log'

# --- Codex's app-server replies (shapes from its own "generate-json-schema") ---
$who = '{"id":2,"result":{"account":{"type":"chatgpt","email":"a@b.c","planType":"plus","workspaceName":"W"}}}'
$r = Call 'ParseCodex' @($who, '{"id":3,"result":{"rateLimits":{"limitId":"codex","primary":{"usedPercent":10,"windowDurationMins":300,"resetsAt":1795632488},"secondary":{"usedPercent":83,"windowDurationMins":10080,"resetsAt":null}}}}')
$l = @(Limits $r)
Assert ($l.Count -eq 2 -and (Get-Member2 $l[0] 'FiveHour') -and (Near (Get-Member2 $l[0] 'Remaining') 0.9)) 'Codex: 5-hour limit, 10% used'
Assert ((Near (Get-Member2 $l[1] 'Remaining') 0.17) -and $null -eq (Get-Member2 $l[1] 'Reset')) 'Codex: weekly limit, no reset given'
foreach ($case in @(@('{"id":2,"result":{"account":null}}', '{}', 'SignedOut'), @($who, '{"id":3,"error":{"message":"402 deactivated_workspace"}}', 'Failed'))) {
    $failed = $null; try { [void](Call 'ParseCodex' @($case[0], $case[1])) } catch { $failed = $_.Exception.InnerException }
    Assert ([string](Get-Member2 $failed 'Problem') -eq $case[2]) "Codex: $($case[2]) said plainly"
}

# --- Running a tool, with a stand-in codex.cmd found through PATH ---
Add-Type -AssemblyName WindowsBase
$temp = Join-Path ([IO.Path]::GetTempPath()) ('vtool-check-' + [Guid]::NewGuid().ToString('N'))
$path = $env:PATH
New-Item -ItemType Directory $temp | Out-Null
try {
    Set-Content "$temp\slow.cmd" -Encoding ASCII -Value '@ping -n 60 127.0.0.1 >nul'
    $tool = Call 'StartTool' @("$temp\slow.cmd", '')
    function Children { @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($tool.Id) AND Name='PING.EXE'") }
    $end = (Get-Date).AddSeconds(10); while (-not ($inner = @(Children)) -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 100 }
    Assert ($inner.Count -eq 1) 'a .cmd tool runs its program inside'
    [void](Call 'StopTool' @($tool))
    $end = (Get-Date).AddSeconds(10); while ((Get-Process -Id $inner[0].ProcessId -ErrorAction SilentlyContinue) -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 100 }
    Assert (-not (Get-Process -Id $inner[0].ProcessId -ErrorAction SilentlyContinue)) 'stopping a .cmd tool stops the program inside too'

    Set-Content "$temp\codex.cmd" -Encoding ASCII -Value '@echo run>>"%~dp0runs.txt"', '@ping -n 2 127.0.0.1 >nul'
    $env:PATH = "$temp;$env:SystemRoot\System32"
    $type = $asm.GetType('VietDang.VTool.Wpf.Agent')
    $agent = $type.GetConstructors($bf)[0].Invoke(@([Enum]::Parse($asm.GetType('VietDang.VTool.AgentKind'), 'Codex'), 'Codex'))
    $type.GetProperty('Enabled', $bf).GetSetMethod($true).Invoke($agent, @($true)) # not Enable(), which saves the setting
    [void]$type.GetEvent('Changed', $bf).GetAddMethod($true).Invoke($agent, @([Action]{ }))
    $ui = [Windows.Threading.Dispatcher]::CurrentDispatcher
    $refresh = $type.GetMethod('Refresh', $bf)
    $refresh.Invoke($agent, @($ui)); $refresh.Invoke($agent, @($ui))
    $end = (Get-Date).AddSeconds(20)
    while ((Get-Member2 $agent 'Reading') -and (Get-Date) -lt $end) { $ui.Invoke([Action]{ }, [Windows.Threading.DispatcherPriority]::Background); Start-Sleep -Milliseconds 50 }
    Assert (@(Get-Content "$temp\runs.txt").Count -eq 2) 'a refresh asked for while reading reads once more'
}
finally { $env:PATH = $path; Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue }

if ($Live) {
    foreach ($kind in 'Claude', 'Antigravity', 'Codex') {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        try { $r = Call 'Read' @([Enum]::Parse($asm.GetType('VietDang.VTool.AgentKind'), $kind)) } catch { "$kind : $($_.Exception.InnerException.Message)"; continue }
        "$kind ($($watch.ElapsedMilliseconds) ms): " + ((Limits $r | ForEach-Object { '{0}% left' -f [Math]::Round(100 * (Get-Member2 $_ 'Remaining')) }) -join ', ') + " | tray $([Math]::Round(100 * (Get-Member2 $r 'Remaining')))"
    }
}
