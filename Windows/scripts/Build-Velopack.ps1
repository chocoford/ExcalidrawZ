#Requires -Version 7.0
[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')]
    [string]$Version,
    [ValidateSet('x64', 'ARM64')]
    [string]$Architecture = 'x64',
    [switch]$Preview,
    [string]$OutputDirectory,
    [Parameter(ParameterSetName = 'Build')][string]$ReleaseConfig,
    [Parameter(Mandatory, ParameterSetName = 'Published')][string]$PublishDirectory
)

$ErrorActionPreference = 'Stop'
$windowsRoot = Split-Path -Parent $PSScriptRoot
$appRoot = Join-Path $windowsRoot 'src/ExcalidrawZ.App'
$buildRoot = Join-Path $windowsRoot '.build'
$runtime = "win-$($Architecture.ToLowerInvariant())"
$channel = if ($Preview -or $Version.Contains('-')) { "$runtime-preview" } else { $runtime }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $buildRoot "velopack/$channel" }
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$publish = if ($PublishDirectory) { (Resolve-Path -LiteralPath $PublishDirectory).Path }
    else { Join-Path $buildRoot ('velopack-stage-' + [guid]::NewGuid().ToString('N')) }

try {
    if (!$PublishDirectory) {
        & (Join-Path $PSScriptRoot 'Publish-ReleasePayload.ps1') -Version $Version -Architecture $Architecture `
            -Destination $publish -ReleaseConfig $ReleaseConfig
    }
    & (Join-Path $PSScriptRoot 'Test-CanvasBundle.ps1') -RootPath (Join-Path $publish 'CanvasContent') -RequireNativePng
    $configPath = Join-Path $publish 'Config/Secrets.json'
    if ((Test-Path -LiteralPath $configPath) -and
        (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json -AsHashtable).Contains('AI_ACCESS_TOKEN')) {
        throw 'The published payload contains AI_ACCESS_TOKEN. Publish a clean release payload.'
    }

    Push-Location $windowsRoot
    try {
        dotnet tool restore
        if ($LASTEXITCODE -ne 0) { throw 'Could not restore the Velopack tool.' }
        # Keep the installer root separate from %LocalAppData%\ExcalidrawZ, which holds user data.
        dotnet tool run vpk --allow-roll-forward -- pack --runtime $runtime --channel $channel `
            --packId 'Chocoford.ExcalidrawZ.Windows' --packTitle 'ExcalidrawZ' --packAuthors 'Chocoford' `
            --packVersion $Version --packDir $publish --mainExe ExcalidrawZ.App.exe `
            --icon (Join-Path $appRoot 'Assets/AppIcon.ico') --framework webview2 `
            --shortcuts StartMenuRoot --noPortable --msi --instLocation PerMachine --outputDir $OutputDirectory
        if ($LASTEXITCODE -ne 0) { throw 'Could not build the Velopack installer.' }
    }
    finally { Pop-Location }

    Write-Output "GitHub release assets ($channel): $OutputDirectory"
}
finally {
    if (!$PublishDirectory -and (Test-Path -LiteralPath $publish)) {
        $stage = (Resolve-Path -LiteralPath $publish).Path
        if ((Split-Path -Parent $stage) -eq [IO.Path]::GetFullPath($buildRoot) -and
            (Split-Path -Leaf $stage) -match '^velopack-stage-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Continue
        }
    }
}
