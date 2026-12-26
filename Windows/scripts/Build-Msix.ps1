#Requires -Version 7.0
[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [ValidateSet('x64','ARM64')][string]$Architecture = 'x64',
    [version]$Version = '0.1.0.0',
    [string]$IdentityName = 'ExcalidrawZ.Windows',
    [string]$Publisher = 'CN=ExcalidrawZ',
    [string]$OutputDirectory,
    [Parameter(Mandatory, ParameterSetName = 'Published')][string]$PublishDirectory,
    [Parameter(ParameterSetName = 'Build')][string]$ReleaseConfig,
    [ValidateNotNullOrEmpty()][string]$PublisherDisplayName = 'ExcalidrawZ'
)
$ErrorActionPreference = 'Stop'
$windowsRoot = Split-Path -Parent $PSScriptRoot
if ($PublishDirectory) {
    $published = (Resolve-Path -LiteralPath $PublishDirectory).Path
    & (Join-Path $PSScriptRoot 'Test-CanvasBundle.ps1') -RootPath (Join-Path $published 'CanvasContent') -RequireNativePng
}
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $windowsRoot '.build/packages' }
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$staging = Join-Path (Join-Path $windowsRoot '.build') ('msix-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $staging
$staging = (Resolve-Path -LiteralPath $staging).Path
$payload = Join-Path $staging 'payload'
if ($PublishDirectory) {
    if (-not (Test-Path -LiteralPath (Join-Path $published 'coreclr.dll')) -or
        -not (Test-Path -LiteralPath (Join-Path $published 'Microsoft.UI.Xaml.dll'))) {
        throw 'Supply a self-contained publish directory containing .NET and Windows App SDK runtimes.'
    }
    Copy-Item -LiteralPath $published -Destination $payload -Recurse
} else {
    & (Join-Path $PSScriptRoot 'Publish-ReleasePayload.ps1') -Architecture $Architecture -Version $Version.ToString() `
        -Destination $payload -ReleaseConfig $ReleaseConfig
}
[xml]$manifest = Get-Content -LiteralPath (Join-Path $windowsRoot 'packaging/AppxManifest.xml') -Raw
$manifest.Package.Identity.SetAttribute('Name', $IdentityName)
$manifest.Package.Identity.SetAttribute('Publisher', $Publisher)
$manifest.Package.Identity.SetAttribute('Version', $Version.ToString(4))
$manifest.Package.Identity.SetAttribute('ProcessorArchitecture', $Architecture.ToLowerInvariant())
$manifest.Package.Properties.PublisherDisplayName = $PublisherDisplayName
# Native OAuth schemes are deployment configuration, just as on macOS. They are
# generated from the ignored published config, never committed to this template.
$configPath = Join-Path $payload 'Config/Secrets.json'
if (Test-Path -LiteralPath $configPath) {
    $configuration = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    if ($configuration.PSObject.Properties['AI_ACCESS_TOKEN']) {
        $configuration.PSObject.Properties.Remove('AI_ACCESS_TOKEN')
        [IO.File]::WriteAllText($configPath, ($configuration | ConvertTo-Json -Depth 16))
    }
    function Read-Configuration([string]$Name, [string]$Fallback = '') {
        $property = $configuration.PSObject.Properties[$Name]
        if ($property -and $property.Value -is [string] -and -not [string]::IsNullOrWhiteSpace($property.Value)) { return $property.Value.Trim() }
        return $Fallback
    }
    $redirects = [Collections.Generic.List[string]]::new()
    $oneDrive = Read-Configuration 'ONEDRIVE_CLIENT_ID'
    $dropbox = Read-Configuration 'DROPBOX_APP_KEY'
    if ($oneDrive) { $redirects.Add((Read-Configuration 'ONEDRIVE_REDIRECT_URI' ('msal' + $oneDrive + '://auth'))) }
    if ($dropbox) { $redirects.Add((Read-Configuration 'DROPBOX_REDIRECT_URI' ('db-' + $dropbox + '://2/token'))) }
    if (Read-Configuration 'AI_CLIENT_ID') { $redirects.Add((Read-Configuration 'AI_REDIRECT_URI' 'excalidrawz-auth://oauth/ai')) }
    # v10 supports long native callback schemes such as msal<client-guid>.
    $protocolNamespace = 'http://schemas.microsoft.com/appx/manifest/uap/windows10/10'
    $extensions = $manifest.Package.Applications.Application.Extensions
    $schemes = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($redirect in $redirects) {
        $uri = [uri]$redirect
        if (-not $uri.IsAbsoluteUri) { throw 'OAuth redirect URIs must be absolute.' }
        if ($uri.Scheme -in @('http','https','file') -or -not $schemes.Add($uri.Scheme)) { continue }
        $extension = $manifest.CreateElement('uap10', 'Extension', $protocolNamespace)
        $extension.SetAttribute('Category', 'windows.protocol')
        $protocol = $manifest.CreateElement('uap10', 'Protocol', $protocolNamespace)
        $protocol.SetAttribute('Name', $uri.Scheme)
        $null = $extension.AppendChild($protocol)
        $null = $extensions.AppendChild($extension)
    }
}
$manifest.Save((Join-Path $payload 'AppxManifest.xml'))
foreach ($asset in @('ExcalidrawZ.App.exe','ExcalidrawZ.App.pri','Assets/FileTypes/ExcalidrawDocument.ico','Assets/Package/StoreLogo.png','Assets/Package/Square44x44Logo.png','Assets/Package/Square150x150Logo.png','CanvasContent/index.html')) {
    if (-not (Test-Path -LiteralPath (Join-Path $payload $asset))) { throw "The package payload is missing $asset" }
}
[xml]$packageVersions = Get-Content -LiteralPath (Join-Path $windowsRoot 'Directory.Packages.props') -Raw
$sdkVersion = $packageVersions.SelectSingleNode("//PackageVersion[@Include='Microsoft.Windows.SDK.BuildTools']").GetAttribute('Version')
$packageRoots = @($env:NUGET_PACKAGES, (Join-Path $env:USERPROFILE '.nuget/packages')) | Where-Object { $_ } | Select-Object -Unique
$makeAppx = $packageRoots | ForEach-Object {
    Get-ChildItem -Path (Join-Path $_ "microsoft.windows.sdk.buildtools/$sdkVersion/bin/*/x64/makeappx.exe") -File -ErrorAction SilentlyContinue
} | Select-Object -First 1 -ExpandProperty FullName
if (-not $makeAppx) { throw 'Install/restore Microsoft.Windows.SDK.BuildTools to obtain MakeAppx.exe.' }
$package = Join-Path $OutputDirectory ("ExcalidrawZ_{0}_{1}.msix" -f $Version.ToString(4), $Architecture.ToLowerInvariant())
$packLog = Join-Path $staging 'makeappx.log'
& $makeAppx pack /d $payload /p $package /o *> $packLog
if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $packLog -Tail 25; throw "MSIX validation/packaging failed; see $packLog" }
$stage = (Resolve-Path -LiteralPath $staging).Path
if ((Split-Path -Parent $stage) -eq (Join-Path $windowsRoot '.build') -and
    (Split-Path -Leaf $stage) -match '^msix-[0-9a-f]{32}$') {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Continue
}
Write-Output "Validated unsigned package: $package"
Write-Output 'Sign with the matching publisher certificate before sideloading, or submit with the Store-assigned identity.'
