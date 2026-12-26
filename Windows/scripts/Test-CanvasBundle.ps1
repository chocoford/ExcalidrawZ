[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$RootPath,
    [switch]$RequireNativePng
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $RootPath -PathType Container)) {
    throw "The canvas bundle directory was not found at '$RootPath'."
}

$resolvedRoot = (Resolve-Path -LiteralPath $RootPath).Path
$indexPath = Join-Path $resolvedRoot 'index.html'
if (-not (Test-Path -LiteralPath $indexPath -PathType Leaf)) {
    throw "The canvas bundle at '$resolvedRoot' does not contain index.html."
}

$index = [IO.File]::ReadAllText($indexPath)
$referencePattern = '(?:src|href)=["''](?<path>/assets/[^"''?#]+\.(?:js|css))'
$references = @(
    [regex]::Matches($index, $referencePattern) |
        ForEach-Object { $_.Groups['path'].Value } |
        Where-Object { $_ -ne '/' } |
        Sort-Object -Unique
)

if ($references.Count -eq 0) {
    throw "The canvas index at '$indexPath' does not reference any local JavaScript or CSS assets."
}

$missing = @(
    foreach ($reference in $references) {
        $relativePath = [Uri]::UnescapeDataString($reference.TrimStart('/'))
        $candidate = Join-Path $resolvedRoot ($relativePath.Replace('/', [IO.Path]::DirectorySeparatorChar))
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            $reference
        }
    }
)

if ($missing.Count -gt 0) {
    throw "Canvas index references missing resources: $($missing -join ', ')"
}

if ($RequireNativePng) {
    $requiredMethods = @(
        'measureNativePngExport',
        'startNativePngExport',
        'readNativePngExportChunk',
        'cancelNativePngExport',
        'releaseNativePngExport'
    )
    foreach ($reference in $references.Where({ $_.EndsWith('.js', [StringComparison]::OrdinalIgnoreCase) })) {
        $entryPath = Join-Path $resolvedRoot ([Uri]::UnescapeDataString($reference.TrimStart('/')))
        $source = [IO.File]::ReadAllText($entryPath)
        $requiredMethods = @($requiredMethods.Where({ -not $source.Contains($_) }))
        if ($requiredMethods.Count -eq 0) { break }
    }
    if ($requiredMethods.Count -gt 0) {
        throw "This canvas bundle does not support tiled PNG export ($($requiredMethods -join ', ')). Run Windows\scripts\Build-Canvas.ps1 with the macOS 3.1.2 or later canvas bundle."
    }
}

Write-Host "Validated canvas bundle at $resolvedRoot ($($references.Count) entry assets)."
