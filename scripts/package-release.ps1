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
$required = @('TinyAsr.Wpf.exe', 'TinyAsr.Wpf.exe.config', 'tinyasr.dll')
foreach ($f in $required) {
    if (-not (Test-Path (Join-Path $bin $f))) {
        throw "Missing build output '$f' in $bin (build $Configuration first)"
    }
}

$name = "TinyAsr.Wpf-v$version-win-x64"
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
