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
    [Parameter(DontShow)][string]$ResultPath,
    [ValidateRange(1, 65535)][int]$BuildNumber = 1
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Release-Output.ps1')
if ($ResultPath) {
    # The release window reads both redirected streams as UTF-8.
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
}
if (!$PSBoundParameters.ContainsKey('Version')) { $Version = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1') }
if (!$PSBoundParameters.ContainsKey('ReleaseConfig')) { $ReleaseConfig = Get-DefaultReleaseConfig }
if (!$ReleaseConfig) { Write-Warning 'No release configuration was selected. OneDrive, Dropbox, and Google Drive will be unavailable in this build.' }
$windowsRoot = Split-Path -Parent $PSScriptRoot
$buildRoot = Join-Path $windowsRoot '.build'
$github = $Target -in 'GitHub', 'Both'
$store = $Target -in 'Store', 'Both'
$preview = $Version.Contains('-')
if ($store) {
    $versionNumber = $null
    if (![version]::TryParse($Version, [ref]$versionNumber) -or
        $versionNumber.Major -lt 1 -or
        @($versionNumber.Major, $versionNumber.Minor, $versionNumber.Build).Where({ $_ -gt 65535 }).Count -gt 0) {
        throw 'Store builds require a three-part release version with major 1–65535 and minor and patch 0–65535.'
    }
    if ([bool]$StoreIdentityName -ne [bool]$StorePublisher) {
        throw 'Supply both -StoreIdentityName and -StorePublisher from Partner Center.'
    }
}
if ($PreviousReleaseDirectory) { $PreviousReleaseDirectory = (Resolve-Path -LiteralPath $PreviousReleaseDirectory).Path }
if (!$OutputRoot) { $OutputRoot = Join-Path $buildRoot 'releases' }
$OutputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
$destination = Get-ReleaseDestination $OutputRoot $Version $BuildNumber
$null = New-Item -ItemType Directory -Path $OutputRoot -Force
$null = New-Item -ItemType Directory -Path $buildRoot -Force
$staging = Join-Path $buildRoot ('release-stage-' + [guid]::NewGuid().ToString('N'))
$outputStaging = Join-Path $OutputRoot ('release-output-' + [guid]::NewGuid().ToString('N'))
$artifacts = Join-Path $outputStaging 'artifacts'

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

function Prepare-GitHubMsi {
    param([string]$Path)

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $view = $record = $productView = $productRecord = $null
    try {
        $database = $installer.OpenDatabase($Path, 1) # MSIDBOPEN_TRANSACT
        $view = $database.OpenView('SELECT * FROM `Upgrade` WHERE `ActionProperty` = ''WIX_UPGRADE_DETECTED''')
        $view.Execute()
        $record = $view.Fetch()
        if ($null -eq $record) { throw 'The Velopack MSI is missing its upgrade rule.' }
        # WiX AllowSameVersionUpgrades: replace existing products with the same version and a different ProductCode.
        $attributesColumn = 5
        $attributes = $record.IntegerData($attributesColumn)
        $inclusive = $attributes -bor 0x200 # msidbUpgradeAttributesVersionMaxInclusive
        if ($inclusive -ne $attributes) {
            # Attributes is part of the row key, so MSI requires replacing the row.
            $view.Modify(6, $record) # MSIMODIFY_DELETE
            [void]$record.GetType().InvokeMember('IntegerData', 'SetProperty', $null, $record, @($attributesColumn, $inclusive))
            $view.Modify(1, $record) # MSIMODIFY_INSERT
            $database.Commit()
        }
        $view.Close()

        $productView = $database.OpenView('SELECT `Value` FROM `Property` WHERE `Property` = ''ProductCode''')
        $productView.Execute()
        $productRecord = $productView.Fetch()
        if ($null -eq $productRecord) { throw 'The Velopack MSI is missing its product code.' }
        [guid]::Parse($productRecord.StringData(1)).ToString('B')
        $productView.Close()
    }
    finally {
        foreach ($com in @($productRecord, $productView, $record, $view, $database, $installer)) {
            if ($null -ne $com) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) }
        }
    }
}

function Copy-GitHubReleaseAssets {
    param([string]$Channel, [string]$Source, [string]$Destination, [string]$PublishDirectory)

    $assets = @(Get-Content -LiteralPath (Join-Path $Source "assets.$Channel.json") -Raw | ConvertFrom-Json)
    $indexName = "releases.$Channel.json"
    $index = Get-Content -LiteralPath (Join-Path $Source $indexName) -Raw | ConvertFrom-Json
    $installers = @($assets | Where-Object Type -eq 'Msi')
    $packages = @($assets | Where-Object Type -in 'Full', 'Delta')
    # The local vpk index also includes older packages used to build the delta.
    $index.Assets = @($index.Assets | Where-Object { $_.FileName -cin $packages.RelativeFileName })
    if ($installers.Count -ne 1 -or
        @($index.Assets | Where-Object Type -eq 'Full').Count -ne 1 -or
        @($index.Assets | Where-Object Type -eq 'Delta').Count -gt 1 -or
        $index.Assets.Count -ne $packages.Count) {
        throw "Unexpected Velopack assets for $Channel."
    }

    $null = New-Item -ItemType Directory -Path $Destination -Force
    $installerName = "ExcalidrawZ-$Channel-Setup.exe"
    # The launcher collects the destination and delegates machine-wide installation to Velopack's MSI.
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    $setup = Join-Path $Source $installers[0].RelativeFileName
    $productCode = Prepare-GitHubMsi $setup
    $icon = Join-Path $windowsRoot 'src/ExcalidrawZ.App/Assets/AppIcon.ico'
    $mark = Join-Path $PublishDirectory 'Assets/AppIcon.png'
    $manifest = Join-Path $windowsRoot 'packaging/GitHubSetup.manifest'
    $layout = Join-Path $windowsRoot 'packaging/GitHubSetup.xaml'
    $versionFile = Join-Path $Source 'setup-version.txt'
    $verificationFile = Join-Path $Source 'setup-payload.txt'
    $productCodeFile = Join-Path $Source 'setup-product-code.txt'
    $full = $index.Assets.Where({ $_.Type -eq 'Full' })[0]
    Set-Content -LiteralPath $versionFile -Value $full.Version -Encoding utf8 -NoNewline
    Set-Content -LiteralPath $productCodeFile -Value $productCode -Encoding utf8 -NoNewline
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $Source $full.FileName))
    try {
        $hashes = foreach ($name in 'ExcalidrawZ.App.dll', 'ExcalidrawZ.Canvas.dll') {
            $entry = $archive.GetEntry("lib/app/$name")
            if (!$entry) { throw "The Velopack package is missing $name." }
            $stream = $entry.Open()
            try { (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
        }
        Set-Content -LiteralPath $verificationFile -Value $hashes -Encoding utf8
    }
    finally { $archive.Dispose() }
    $setupSources = 'GitHubSetup.cs', 'GitHubSetup.Installation.cs', 'GitHubSetup.Progress.cs', 'GitHubSetup.Msi.cs', 'GitHubSetup.Finish.cs', 'SetupFolderPicker.cs' |
        ForEach-Object { Join-Path $windowsRoot "packaging/$_" }
    $setupSources += Join-Path $windowsRoot 'src/ExcalidrawZ.App/ShellPreview/PreviewProcessLifetime.cs'
    $setupReferences = 'WPF/WindowsBase.dll', 'WPF/PresentationCore.dll', 'WPF/PresentationFramework.dll', 'System.Xaml.dll', 'Microsoft.CSharp.dll' |
        ForEach-Object { "/reference:$(Join-Path $framework $_)" }
    $previousConsoleEncoding = [Console]::OutputEncoding
    try {
        # The legacy compiler otherwise writes diagnostics in the Windows code page.
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        & $compiler /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /utf8output `
            @setupReferences "/win32icon:$icon" `
            "/win32manifest:$manifest" "/resource:$setup,MachineInstaller,private" "/resource:$mark,AppMark,private" `
            "/resource:$layout,SetupLayout,private" "/resource:$versionFile,SetupVersion,private" `
            "/resource:$verificationFile,SetupPayload,private" "/resource:$productCodeFile,SetupProductCode,private" `
            "/out:$(Join-Path $Destination $installerName)" @setupSources
        if ($LASTEXITCODE -ne 0) { throw "Could not build the GitHub installer for $Channel." }
    }
    finally { [Console]::OutputEncoding = $previousConsoleEncoding }
    foreach ($package in $index.Assets) {
        $fileName = "ExcalidrawZ-$($package.Version)-$Channel-$($package.Type.ToLowerInvariant()).nupkg"
        Copy-Item -LiteralPath (Join-Path $Source $package.FileName) -Destination (Join-Path $Destination $fileName)
        $package.FileName = $fileName
    }
    $index | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Destination $indexName) -Encoding utf8
}

$originalPath = $env:Path
$originalDotnetRoot = $env:DOTNET_ROOT
$published = $false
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
            -BuildNumber $BuildNumber -Destination $payload -ReleaseConfig $ReleaseConfig

        if ($github) {
            $channel = if ($preview) { "$runtime-preview" } else { $runtime }
            $packOutput = Join-Path $staging "velopack-$channel"
            $null = New-Item -ItemType Directory -Path $packOutput -Force
            if ($PreviousReleaseDirectory) {
                Get-ChildItem -LiteralPath $PreviousReleaseDirectory -File -Filter "*-$channel-full.nupkg" |
                    Where-Object { $_.Name -like 'ExcalidrawZ-*' -or $_.Name -like 'Chocoford.ExcalidrawZ.Windows-*' } |
                    Where-Object Name -notlike "*-$Version-$channel-full.nupkg" |
                    Copy-Item -Destination $packOutput
            }
            & (Join-Path $PSScriptRoot 'Build-Velopack.ps1') -Version $Version -Architecture $arch `
                -PublishDirectory $payload -OutputDirectory $packOutput
            Copy-GitHubReleaseAssets -Channel $channel -Source $packOutput -Destination (Join-Path $artifacts 'github') `
                -PublishDirectory $payload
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

    Publish-ReleaseOutput $outputStaging $destination
    $published = $true
    if ($ResultPath) { Set-Content -LiteralPath $ResultPath -Value $destination -Encoding utf8 }
    Write-Host ""
    Write-Host "Release $Version (Build $BuildNumber)"
    if ($github) { Write-Host "GitHub assets: $(Join-Path $destination 'github')" }
    if ($store) { Write-Host "MSIX packages: $(Join-Path $destination 'store')" }
}
finally {
    $env:Path = $originalPath
    $env:DOTNET_ROOT = $originalDotnetRoot
    $releaseLock.Dispose()
    Remove-ReleaseStaging $staging $buildRoot
    $savedOutput = Get-ChildItem -LiteralPath (Join-Path $outputStaging 'previous') -Directory -Force -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Force } |
        Select-Object -First 1
    if ($published -or !$savedOutput) { Remove-ReleaseStaging $outputStaging $OutputRoot }
    else { Write-Warning "Previous release files were retained in '$outputStaging\previous'." }
}
