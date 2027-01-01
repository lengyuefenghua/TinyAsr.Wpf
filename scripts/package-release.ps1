param(
    [string]$Configuration = 'Release',
    [string]$OutDir = 'publish'
)
# Build the portable release zip from an existing build output.
# Usage (from the repo root, after `dotnet build ... -c Release -p:Platform=x64`):
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$proj = Join-Path $root 'src\TinyAsr.Wpf\TinyAsr.Wpf.csproj'
[xml]$xml = Get-Content -Raw -Encoding UTF8 $proj
$version = @($xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
if (-not $version) { throw 'Version not found in TinyAsr.Wpf.csproj' }

$bin = Join-Path $root "src\TinyAsr.Wpf\bin\x64\$Configuration\net472"
$required = @('TinyAsr.Wpf.exe', 'TinyAsr.Wpf.exe.config', 'tinyasr.dll', 'TinyAsr.Updater.exe')
foreach ($f in $required) {
    if (-not (Test-Path (Join-Path $bin $f))) {
        throw "Missing build output '$f' in $bin (build $Configuration first)"
    }
}

# Both the zip file name and the top-level folder inside it are fixed to
# TinyAsr.Wpf-win-x64, so each update extracts to / overwrites the same folder
# instead of creating a new versioned folder. The project version is still
# checked by the release workflow and recorded in the packaged CHANGELOG.
# Keep this script ASCII-only: Windows PowerShell 5.1 misreads BOM-less UTF-8.
$name = 'TinyAsr.Wpf-win-x64'
$outFull = Join-Path $root $OutDir
$stage = Join-Path $outFull $name
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
if (-not (Test-Path $outFull)) { New-Item -ItemType Directory -Force -Path $outFull | Out-Null }
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'docs') | Out-Null

foreach ($f in $required) { Copy-Item (Join-Path $bin $f) (Join-Path $stage $f) }
foreach ($f in @('LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.md', 'CHANGELOG.md')) {
    Copy-Item (Join-Path $root $f) (Join-Path $stage $f)
}
Copy-Item (Join-Path $root 'docs\USAGE.md') (Join-Path $stage 'docs\USAGE.md')

$zip = Join-Path $outFull "$name.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$hash  $name.zip" -Encoding ASCII

Write-Host "packaged $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 2)) MB)"
Write-Host "sha256 $hash"
