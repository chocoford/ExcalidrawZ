[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$windowsRoot = Split-Path -Parent $PSScriptRoot
$repositoryRoot = Split-Path -Parent $windowsRoot
$assetRoot = Join-Path $windowsRoot 'src/ExcalidrawZ.App/Assets'
$documentRoot = Join-Path $assetRoot 'FileTypes'
$packageRoot = Join-Path $assetRoot 'Package'
$null = New-Item -ItemType Directory -Path $documentRoot, $packageRoot -Force
$document = [Drawing.Bitmap]::FromFile((Join-Path $repositoryRoot 'ExcalidrawZ/Resources/DocumentIcons/ExcalidrawDocument-320.png'))
$application = [Drawing.Bitmap]::FromFile((Join-Path $repositoryRoot 'ExcalidrawZ/Assets.xcassets/AppIcon-macOS.imageset/ExcalidrawZ Icon 26-iOS-Default-83.5x83.5@3x.png'))
function Convert-ToPng([Drawing.Image]$Source, [int]$Size) {
    $bitmap = [Drawing.Bitmap]::new($Size, $Size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $stream = [IO.MemoryStream]::new()
    try {
        $graphics.Clear([Drawing.Color]::Transparent)
        $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
        $graphics.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
        $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.DrawImage($Source, [Drawing.Rectangle]::new(0, 0, $Size, $Size))
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    } finally { $stream.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
}
try {
    $sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
    $frames = @($sizes | ForEach-Object { ,(Convert-ToPng $document $_) })
    $output = [IO.File]::Create((Join-Path $documentRoot 'ExcalidrawDocument.ico'))
    $writer = [IO.BinaryWriter]::new($output)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($index = 0; $index -lt $sizes.Count; $index++) {
            $dimension = if ($sizes[$index] -eq 256) { 0 } else { $sizes[$index] }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0); $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$frames[$index].Length); $writer.Write([uint32]$offset)
            $offset += $frames[$index].Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
    } finally { $writer.Dispose(); $output.Dispose() }
    [IO.File]::WriteAllBytes((Join-Path $documentRoot 'ExcalidrawDocument.png'), (Convert-ToPng $document 256))
    foreach ($entry in @{ 'StoreLogo.png' = 50; 'Square44x44Logo.png' = 44; 'Square150x150Logo.png' = 150 }.GetEnumerator()) {
        [IO.File]::WriteAllBytes((Join-Path $packageRoot $entry.Key), (Convert-ToPng $application $entry.Value))
    }
    Write-Output "Generated the macOS document mark as a $($sizes.Count)-frame Windows ICO and MSIX assets."
} finally { $document.Dispose(); $application.Dispose() }
