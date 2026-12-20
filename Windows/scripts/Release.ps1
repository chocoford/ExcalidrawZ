#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Version,
    [ValidateSet('GitHub', 'Store', 'Both')][string]$Target = 'GitHub',
    [ValidateSet('x64', 'ARM64')][string[]]$Architecture = @('x64', 'ARM64'),
    [string]$ReleaseConfig,
    [string]$PreviousReleaseDirectory,
    [string]$StoreIdentityName,
    [string]$StorePublisher,
    [string]$StorePublisherDisplayName,
    [string]$OutputRoot,
    [Parameter(DontShow)][string]$ResultPath
)

$ErrorActionPreference = 'Stop'
if ($ResultPath) {
    # The release window reads both redirected streams as UTF-8.
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
}
if (!$PSBoundParameters.ContainsKey('Version')) { $Version = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1') }
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$') {
    throw 'Enter a release version such as 1.0.0 or 1.0.0-beta.1.'
}
$windowsRoot = Split-Path -Parent $PSScriptRoot
$buildRoot = Join-Path $windowsRoot '.build'
$github = $Target -in 'GitHub', 'Both'
$store = $Target -in 'Store', 'Both'
$preview = $Version.Contains('-')
if ($store) {
    $versionNumber = $null
    if (![version]::TryParse($Version, [ref]$versionNumber) -or
        @($versionNumber.Major, $versionNumber.Minor, $versionNumber.Build).Where({ $_ -gt 65535 }).Count -gt 0) {
        throw 'Store builds require a three-part release version with each part in the range 0–65535.'
    }
    if ([bool]$StoreIdentityName -ne [bool]$StorePublisher) {
        throw 'Supply both -StoreIdentityName and -StorePublisher from Partner Center.'
    }
}
if ($PreviousReleaseDirectory) { $PreviousReleaseDirectory = (Resolve-Path -LiteralPath $PreviousReleaseDirectory).Path }
if (!$OutputRoot) { $OutputRoot = Join-Path $buildRoot 'releases' }
$null = New-Item -ItemType Directory -Path $OutputRoot -Force
$OutputRoot = (Resolve-Path -LiteralPath $OutputRoot).Path
$null = New-Item -ItemType Directory -Path $buildRoot -Force
$staging = Join-Path $buildRoot ('release-stage-' + [guid]::NewGuid().ToString('N'))
$artifacts = Join-Path $staging 'artifacts'

function Test-ReleaseSdk {
    Push-Location $windowsRoot
    try {
        if (!(Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)) { return $false }
        $PSNativeCommandUseErrorActionPreference = $false
        $null = dotnet --version 2>$null
        return $LASTEXITCODE -eq 0
    }
    finally { Pop-Location }
}

function Copy-GitHubReleaseAssets {
    param([string]$Channel, [string]$Source, [string]$Destination)

    $assets = @(Get-Content -LiteralPath (Join-Path $Source "assets.$Channel.json") -Raw | ConvertFrom-Json)
    $indexName = "releases.$Channel.json"
    $index = Get-Content -LiteralPath (Join-Path $Source $indexName) -Raw | ConvertFrom-Json
    $installers = @($assets | Where-Object Type -eq 'Installer')
    # The local vpk index also includes older packages used to build the delta.
    $index.Assets = @($index.Assets | Where-Object { $_.FileName -cin $assets.RelativeFileName })
    if ($installers.Count -ne 1 -or
        @($index.Assets | Where-Object Type -eq 'Full').Count -ne 1 -or
        @($index.Assets | Where-Object Type -eq 'Delta').Count -gt 1 -or
        $index.Assets.Count -ne ($assets.Count - 1)) {
        throw "Unexpected Velopack assets for $Channel."
    }

    $null = New-Item -ItemType Directory -Path $Destination -Force
    $installerName = "ExcalidrawZ-$Channel-Setup.exe"
    Copy-Item -LiteralPath (Join-Path $Source $installers[0].RelativeFileName) -Destination (Join-Path $Destination $installerName)
    foreach ($package in $index.Assets) {
        $fileName = "ExcalidrawZ-$($package.Version)-$Channel-$($package.Type.ToLowerInvariant()).nupkg"
        Copy-Item -LiteralPath (Join-Path $Source $package.FileName) -Destination (Join-Path $Destination $fileName)
        $package.FileName = $fileName
    }
    $index | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Destination $indexName) -Encoding utf8
}

$originalPath = $env:Path
$originalDotnetRoot = $env:DOTNET_ROOT
try {
    $releaseLock = [IO.File]::Open((Join-Path $buildRoot 'release.lock'), 'OpenOrCreate', 'Write', 'None')
}
catch [IO.IOException] {
    throw 'Could not acquire the Windows release lock. Check whether a release build is already running.'
}
try {
    if (!(Test-ReleaseSdk)) {
        $localSdk = Join-Path $buildRoot 'dotnet'
        if (!(Test-Path -LiteralPath (Join-Path $localSdk 'dotnet.exe'))) {
            throw 'Install the .NET SDK specified by Windows/global.json, or place it in Windows/.build/dotnet.'
        }
        $env:Path = "$localSdk;$originalPath"
        $env:DOTNET_ROOT = $localSdk
        if (!(Test-ReleaseSdk)) { throw 'The SDK in Windows/.build/dotnet must match Windows/global.json.' }
    }
    foreach ($arch in ($Architecture | Select-Object -Unique)) {
        $runtime = "win-$($arch.ToLowerInvariant())"
        $payload = Join-Path $staging $runtime
        & (Join-Path $PSScriptRoot 'Publish-ReleasePayload.ps1') -Version $Version -Architecture $arch `
            -Destination $payload -ReleaseConfig $ReleaseConfig

        if ($github) {
            $channel = if ($preview) { "$runtime-preview" } else { $runtime }
            $packOutput = Join-Path $staging "velopack-$channel"
            $null = New-Item -ItemType Directory -Path $packOutput -Force
            if ($PreviousReleaseDirectory) {
                Get-ChildItem -LiteralPath $PreviousReleaseDirectory -File -Filter "*-$channel-full.nupkg" |
                    Where-Object { $_.Name -like 'ExcalidrawZ-*' -or $_.Name -like 'Chocoford.ExcalidrawZ.Windows-*' } |
                    Copy-Item -Destination $packOutput
            }
            & (Join-Path $PSScriptRoot 'Build-Velopack.ps1') -Version $Version -Architecture $arch `
                -PublishDirectory $payload -OutputDirectory $packOutput
            Copy-GitHubReleaseAssets -Channel $channel -Source $packOutput -Destination (Join-Path $artifacts 'github')
        }
        if ($store) {
            $options = @{
                Architecture = $arch
                Version = "$Version.0"
                PublishDirectory = $payload
                OutputDirectory = Join-Path $artifacts 'store'
            }
            if ($StoreIdentityName) { $options.IdentityName = $StoreIdentityName; $options.Publisher = $StorePublisher }
            if ($StorePublisherDisplayName) { $options.PublisherDisplayName = $StorePublisherDisplayName }
            & (Join-Path $PSScriptRoot 'Build-Msix.ps1') @options
        }
    }

    $destination = Join-Path $OutputRoot $Version
    for ($attempt = 2; Test-Path -LiteralPath $destination; $attempt++) {
        $destination = Join-Path $OutputRoot "$Version.build-$attempt"
    }
    $null = New-Item -ItemType Directory -Path $destination
    Get-ChildItem -LiteralPath $artifacts | Copy-Item -Destination $destination -Recurse
    if ($ResultPath) { Set-Content -LiteralPath $ResultPath -Value $destination -Encoding utf8 }
    Write-Host ""
    Write-Host "Release $Version"
    if ($github) { Write-Host "GitHub assets: $(Join-Path $destination 'github')" }
    if ($store) { Write-Host "MSIX packages: $(Join-Path $destination 'store')" }
}
finally {
    $env:Path = $originalPath
    $env:DOTNET_ROOT = $originalDotnetRoot
    $releaseLock.Dispose()
    if (Test-Path -LiteralPath $staging) {
        $stage = (Resolve-Path -LiteralPath $staging).Path
        if ((Split-Path -Parent $stage) -eq $buildRoot -and (Split-Path -Leaf $stage) -match '^release-stage-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Continue
        }
    }
}
