param(
    [string]$OutFile = ''
)
# Draws the "Suisheng Tingxie" app icon natively: a 16x16 pixel master
# (stone block + off-white pixel microphone + grass-green highlight), scaled
# with nearest-neighbour into a multi-size .ico (16/20/24/32/40/48/64/256).
# No external images or third-party libraries are used.
# Usage (from the repo root):
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\generate-app-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutFile)) {
    $OutFile = Join-Path $root 'src\TinyAsr.Wpf\Assets\app.ico'
}
$OutFile = [IO.Path]::GetFullPath($OutFile)

# 16x16 pixel master:
#   '#' dark outline, 'H' top/left bevel highlight, 'D' bottom/right bevel shade,
#   'S' stone, 'G' grass-green highlight, 'W' off-white microphone.
$map = @(
    '################',
    '#HHHHHHHHHHHHHH#',
    '#HGGSSSWWSSSSSD#',
    '#HGGSSWWWWSSSSD#',
    '#HSSSSWWWWSSSSD#',
    '#HSSWSWWWWSWSSD#',
    '#HSSWSWWWWSWSSD#',
    '#HSSWSWWWWSWSSD#',
    '#HSSWSSSSSSWSSD#',
    '#HSSWSSSSSSWSSD#',
    '#HSSWWWWWWWWSSD#',
    '#HSSSSSWWSSSSSD#',
    '#HSSSSSWWSSSSSD#',
    '#HSSSWWWWWWSSSD#',
    '#DDDDDDDDDDDDDD#',
    '################'
)
$palette = @{
    '#' = @(0x0E, 0x12, 0x0F)
    'H' = @(0x6C, 0x78, 0x6F)
    'D' = @(0x24, 0x2C, 0x28)
    'S' = @(0x3D, 0x46, 0x42)
    'G' = @(0x9B, 0xE0, 0x6A)
    'W' = @(0xF3, 0xF5, 0xEF)
}
foreach ($row in $map) {
    if ($row.Length -ne 16) { throw "icon row length must be 16: $row" }
}
$sizes = @(16, 20, 24, 32, 40, 48, 64, 256)

$frames = New-Object System.Collections.Generic.List[byte[]]
foreach ($size in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        for ($y = 0; $y -lt $size; $y++) {
            $sy = [int][Math]::Min(15, [Math]::Floor($y * 16 / $size))
            for ($x = 0; $x -lt $size; $x++) {
                $sx = [int][Math]::Min(15, [Math]::Floor($x * 16 / $size))
                $ch = [string]$map[$sy][$sx]
                $rgb = $palette[$ch]
                if ($null -eq $rgb) { throw "unknown palette char '$ch'" }
                $bmp.SetPixel($x, $y, [System.Drawing.Color]::FromArgb(255, $rgb[0], $rgb[1], $rgb[2]))
            }
        }
        $rect = New-Object System.Drawing.Rectangle 0, 0, $size, $size
        $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $stride = $data.Stride
            $raw = New-Object byte[] ($stride * $size)
            [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $raw, 0, $raw.Length)
        }
        finally {
            $bmp.UnlockBits($data)
        }
    }
    finally {
        $bmp.Dispose()
    }

    $andStride = [int]([Math]::Floor(($size + 31) / 32) * 4)
    $xorBytes = $size * $size * 4
    $andBytes = $andStride * $size
    $ms = New-Object IO.MemoryStream
    $bw = New-Object IO.BinaryWriter $ms
    try {
        # BITMAPINFOHEADER (height is XOR + AND = 2x; 32-bit BGRA, bottom-up rows)
        $bw.Write([uint32]40)
        $bw.Write([int32]$size)
        $bw.Write([int32]($size * 2))
        $bw.Write([int16]1)
        $bw.Write([int16]32)
        $bw.Write([uint32]0)
        $bw.Write([uint32]($xorBytes + $andBytes))
        $bw.Write([int32]0)
        $bw.Write([int32]0)
        $bw.Write([uint32]0)
        $bw.Write([uint32]0)
        for ($y = $size - 1; $y -ge 0; $y--) {
            $bw.Write($raw, $y * $stride, $size * 4)
        }
        # AND mask all zero: the icon is fully opaque, alpha is carried by the 32-bit pixels.
        $bw.Write((New-Object byte[] $andBytes))
        $bw.Flush()
        $frames.Add($ms.ToArray())
    }
    finally {
        $bw.Dispose()
        $ms.Dispose()
    }
}

$dir = Split-Path -Parent $OutFile
if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
try {
    $w.Write([uint16]0)               # idReserved
    $w.Write([uint16]1)               # idType = ICO
    $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $size = $sizes[$i]
        $len = $frames[$i].Length
        $dimByte = if ($size -ge 256) { 0 } else { $size }
        $w.Write([byte]$dimByte)
        $w.Write([byte]$dimByte)
        $w.Write([byte]0)             # bColorCount
        $w.Write([byte]0)             # bReserved
        $w.Write([uint16]1)           # wPlanes
        $w.Write([uint16]32)          # wBitCount
        $w.Write([uint32]$len)
        $w.Write([uint32]$offset)
        $offset += $len
    }
    for ($i = 0; $i -lt $frames.Count; $i++) {
        $w.Write($frames[$i])
    }
    $w.Flush()
    [IO.File]::WriteAllBytes($OutFile, $out.ToArray())
}
finally {
    $w.Dispose()
    $out.Dispose()
}
Write-Host "generated $OutFile ($([math]::Round((Get-Item -LiteralPath $OutFile).Length / 1KB, 1)) KB, sizes: $($sizes -join '/'))"
