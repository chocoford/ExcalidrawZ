[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$windowsRoot = Split-Path -Parent $PSScriptRoot
$atlasHtml = Join-Path $PSScriptRoot 'ToolbarIconAtlas.html'
$outputDirectory = Join-Path $windowsRoot 'src\ExcalidrawZ.App\Assets\Toolbar'
$atlasPng = Join-Path ([System.IO.Path]::GetTempPath()) 'ExcalidrawZ-toolbar-atlas.png'
$profileDirectory = Join-Path ([System.IO.Path]::GetTempPath()) 'ExcalidrawZEdgeRender'
$edgeCandidates = @(
    'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
    'C:\Program Files\Microsoft\Edge\Application\msedge.exe'
)
$edgePath = $edgeCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $edgePath) {
    throw 'Microsoft Edge is required to render the toolbar SVG atlas.'
}

$atlasUrl = 'file:///' + ((Resolve-Path -LiteralPath $atlasHtml).Path -replace '\\', '/')
$arguments = @(
    '--headless=new',
    '--disable-gpu',
    '--hide-scrollbars',
    '--default-background-color=00000000',
    '--force-device-scale-factor=2',
    '--window-size=128,128',
    "--user-data-dir=$profileDirectory",
    "--screenshot=$atlasPng",
    $atlasUrl
)
$process = Start-Process -FilePath $edgePath -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $atlasPng)) {
    throw "Toolbar icon rendering failed with exit code $($process.ExitCode)."
}

$iconNames = @(
    'selection', 'rectangle', 'diamond', 'ellipse',
    'arrow', 'line', 'freedraw', 'text',
    'image', 'eraser', 'laser', 'hand',
    'frame', 'lasso', 'embed', 'magic'
)

Add-Type -AssemblyName System.Drawing
$atlas = [System.Drawing.Bitmap]::FromFile($atlasPng)
try {
    if ($atlas.Width -ne 256 -or $atlas.Height -ne 256) {
        throw "Unexpected toolbar atlas size: $($atlas.Width)x$($atlas.Height)."
    }

    for ($index = 0; $index -lt $iconNames.Count; $index++) {
        $column = $index % 4
        $row = [Math]::Floor($index / 4)
        $rectangle = [System.Drawing.Rectangle]::new($column * 64, $row * 64, 64, 64)
        $icon = $atlas.Clone($rectangle, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $targetPath = Join-Path $outputDirectory "$($iconNames[$index]).png"
            $icon.Save($targetPath, [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $icon.Dispose()
        }
    }
}
finally {
    $atlas.Dispose()
}

Write-Output "Generated $($iconNames.Count) toolbar icons in $outputDirectory."
