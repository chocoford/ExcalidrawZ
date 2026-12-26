[CmdletBinding()]
param(
    [string]$SourcePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$windowsRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$repositoryRoot = (Resolve-Path (Join-Path $windowsRoot '..')).Path
$sharedCanvas = Join-Path $repositoryRoot 'ExcalidrawZ\Resources\excalidraw-latest'
$target = Join-Path $windowsRoot 'src\ExcalidrawZ.App\Content\Canvas'

if ([string]::IsNullOrWhiteSpace($SourcePath)) {
    $SourcePath = $sharedCanvas
}

if (-not (Test-Path -LiteralPath $SourcePath -PathType Container)) {
    throw "The shared Excalidraw bundle was not found at '$SourcePath'."
}

$SourcePath = (Resolve-Path $SourcePath).Path
if (-not (Test-Path -LiteralPath (Join-Path $SourcePath 'index.html') -PathType Leaf)) {
    throw "The shared Excalidraw bundle at '$SourcePath' does not contain index.html."
}

$resolvedTargetParent = (Resolve-Path (Split-Path $target)).Path
if (-not $resolvedTargetParent.StartsWith(
    $windowsRoot + [IO.Path]::DirectorySeparatorChar,
    [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Canvas output escaped the Windows workspace.'
}

if (Test-Path -LiteralPath $target) {
    Remove-Item -LiteralPath $target -Recurse -Force
}
New-Item -ItemType Directory -Path $target | Out-Null
Copy-Item -Path (Join-Path $SourcePath '*') -Destination $target -Recurse -Force
Get-ChildItem -LiteralPath $target -Recurse -Filter '*.map' | Remove-Item -Force

# WinUI PRI treats a second dot in names such as `zh-CN.json-*.js` as a
# resource qualifier. Normalize only those names and update bundle references.
$renames = @(
    Get-ChildItem -LiteralPath $target -Recurse -File |
        Where-Object { $_.BaseName.Contains('.') } |
        ForEach-Object {
            [pscustomobject]@{
                Path = $_.FullName
                OldName = $_.Name
                NewName = $_.BaseName.Replace('.', '-') + $_.Extension
            }
        }
)
$textFiles = @(
    Get-ChildItem -LiteralPath $target -Recurse -File |
        Where-Object { $_.Extension -in @('.html', '.js', '.css', '.json') }
)

foreach ($textFile in $textFiles) {
    $content = [IO.File]::ReadAllText($textFile.FullName)
    $updated = $content
    foreach ($rename in $renames) {
        $updated = $updated.Replace($rename.OldName, $rename.NewName)
    }
    if (-not [String]::Equals($content, $updated, [StringComparison]::Ordinal)) {
        [IO.File]::WriteAllText($textFile.FullName, $updated)
    }
}

foreach ($rename in $renames) {
    Rename-Item -LiteralPath $rename.Path -NewName $rename.NewName
}

$fileCount = (Get-ChildItem -LiteralPath $target -Recurse -File).Count
Write-Host "Synchronized $SourcePath into $target ($fileCount files)."
