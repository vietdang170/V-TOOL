# Publishes a new version: sets version.txt, builds V-TOOL, then prepares the file to upload to a GitHub
# release: release\vX.Y.Z\V-TOOL.exe (plus V-TOOL.exe.sha256, optional).
param([Parameter(Mandatory = $true)][string]$Version)
$ErrorActionPreference = 'Stop'
$Version = $Version.Trim().TrimStart('v', 'V')
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "The version must look like 2.0.1 (got '$Version')." }
$versionFile = Join-Path $PSScriptRoot 'version.txt'
$previous = (Get-Content -LiteralPath $versionFile -Raw).Trim()
if ([version]$Version -le [version]$previous) { throw "The new version ($Version) must be higher than the current one ($previous)." }

Set-Content -LiteralPath $versionFile -Value $Version -Encoding ASCII -NoNewline
try { & (Join-Path $PSScriptRoot 'build.ps1') }
catch {
    Set-Content -LiteralPath $versionFile -Value $previous -Encoding ASCII -NoNewline
    throw
}

$out = Join-Path $PSScriptRoot "release\v$Version"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe = Join-Path $out 'V-TOOL.exe'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'V-TOOL.exe') -Destination $exe -Force
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()
Set-Content -LiteralPath (Join-Path $out 'V-TOOL.exe.sha256') -Value "$hash  V-TOOL.exe" -Encoding ASCII

Write-Host ""
Write-Host "Version $Version is ready in: $out"
Write-Host "On GitHub: Releases > Draft a new release > tag v$Version, attach V-TOOL.exe from that folder (V-TOOL.exe.sha256 is optional), Publish."
