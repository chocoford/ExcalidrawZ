[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

$assetDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\ExcalidrawZ.App\Assets\Toolbar'
[xml]$source = Get-Content -LiteralPath (Join-Path $assetDirectory 'export.svg') -Raw
$svg = $source.DocumentElement
$culture = [System.Globalization.CultureInfo]::InvariantCulture
$viewBox = @($svg.GetAttribute('viewBox').Split(' ') | ForEach-Object { [double]::Parse($_, $culture) })
if ($viewBox.Count -ne 4 -or $viewBox[2] -le 0 -or $viewBox[2] -ne $viewBox[3]) {
    throw 'The export icon must have a square SVG view box.'
}

$pen = [System.Windows.Media.Pen]::new([System.Windows.Media.Brushes]::Black, [double]::Parse($svg.GetAttribute('stroke-width'), $culture))
$pen.StartLineCap = $pen.EndLineCap = [System.Windows.Media.PenLineCap]::Round
$pen.LineJoin = [System.Windows.Media.PenLineJoin]::Round
$size = 64
$scale = $size / $viewBox[2]
$visual = [System.Windows.Media.DrawingVisual]::new()
$drawing = $visual.RenderOpen()
$drawing.PushTransform([System.Windows.Media.MatrixTransform]::new($scale, 0, 0, $scale, -$viewBox[0] * $scale, -$viewBox[1] * $scale))
foreach ($path in $svg.SelectNodes("*[local-name()='path']")) {
    $geometry = [System.Windows.Media.Geometry]::Parse($path.GetAttribute('d'))
    $bounds = $geometry.GetRenderBounds($pen)
    if ($bounds.Left -le $viewBox[0] -or $bounds.Top -le $viewBox[1] -or
        $bounds.Right -ge $viewBox[0] + $viewBox[2] -or $bounds.Bottom -ge $viewBox[1] + $viewBox[3]) {
        throw 'The export icon path would be clipped by its SVG view box.'
    }
    $drawing.DrawGeometry($null, $pen, $geometry)
}
$drawing.Pop()
$drawing.Close()
$bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($visual)
$encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
$encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$outputPath = Join-Path $assetDirectory 'export.png'
$stream = [System.IO.File]::Create($outputPath)
try { $encoder.Save($stream) } finally { $stream.Dispose() }
Write-Output "Generated export icon at $outputPath ($size x $size)."
