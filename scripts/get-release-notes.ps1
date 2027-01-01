param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$OutFile = '',
    [string]$Changelog = '',
    [string]$Footer = ''
)
# Builds the GitHub Release body for a version:
#   - extracts the matching "## [x.y.z] - date" section from CHANGELOG.md
#   - turns its heading into "## 更新内容 · vx.y.z（date）"
#   - appends the shared download / verify / license footer (.github\release-notes.md)
# Fails when the version section is missing, so a release can never fall back to
# a generic copy-pasted body.
# Usage (from the repo root):
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\get-release-notes.ps1 -Version 0.6.0 -OutFile publish\release-notes.md
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Changelog)) { $Changelog = Join-Path $root 'CHANGELOG.md' }
if ([string]::IsNullOrWhiteSpace($Footer)) { $Footer = Join-Path $root '.github\release-notes.md' }

$ver = $Version.Trim()
if ($ver.StartsWith('v') -or $ver.StartsWith('V')) { $ver = $ver.Substring(1) }
if ($ver -notmatch '^\d+\.\d+\.\d+([-.+][0-9A-Za-z.-]+)?$') {
    throw "Invalid version '$Version' (expected x.y.z, e.g. 0.6.0)"
}
foreach ($path in @($Changelog, $Footer)) {
    if (-not (Test-Path -LiteralPath $path)) { throw "File not found: $path" }
}
$changelogFull = [IO.Path]::GetFullPath($Changelog)
$footerFull = [IO.Path]::GetFullPath($Footer)

$lines = [IO.File]::ReadAllLines($changelogFull, [Text.Encoding]::UTF8)
$escaped = [regex]::Escape($ver)
$header = New-Object regex ("^##\s+\[?v?$escaped\]?(?:\s|$)")
$anyH2 = New-Object regex '^##\s+'
$start = -1
for ($i = 0; $i -lt $lines.Length; $i++) {
    if ($header.IsMatch($lines[$i])) { $start = $i; break }
}
if ($start -lt 0) {
    throw "CHANGELOG.md has no '## [$ver]' section. Add one before creating the release."
}
$end = $lines.Length
for ($i = $start + 1; $i -lt $lines.Length; $i++) {
    if ($anyH2.IsMatch($lines[$i])) { $end = $i; break }
}
$section = New-Object System.Collections.Generic.List[string]
for ($i = $start; $i -lt $end; $i++) { $section.Add($lines[$i]) }
while ($section.Count -gt 1 -and [string]::IsNullOrWhiteSpace($section[$section.Count - 1])) {
    $section.RemoveAt($section.Count - 1)
}
if ($section.Count -le 1) {
    throw "CHANGELOG.md section for $ver is empty. Write the user-facing changes first."
}

$date = ''
if ($section[0] -match '-\s*(\d{4}-\d{2}-\d{2})\s*$') { $date = $Matches[1] }
if ($date.Length -gt 0) { $section[0] = "## 更新内容 · v$ver（$date）" }
else { $section[0] = "## 更新内容 · v$ver" }

$footerText = ([IO.File]::ReadAllText($footerFull, [Text.Encoding]::UTF8)).Trim()
$body = (($section -join "`n").Trim()) + "`n`n---`n`n" + $footerText + "`n"

if ([string]::IsNullOrWhiteSpace($OutFile)) {
    Write-Output $body
} else {
    $outFull = [IO.Path]::GetFullPath($OutFile)
    $outDir = Split-Path -Parent $outFull
    if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
    [IO.File]::WriteAllText($outFull, $body, (New-Object Text.UTF8Encoding($false)))
    Write-Host "release notes for v$ver -> $outFull ($($body.Length) chars)"
}
