#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(DontShow)][string]$ResultPath
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($ResultPath) { [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false) }
. (Join-Path $PSScriptRoot 'Release-Output.ps1')
$packageId = 'Chocoford.ExcalidrawZ.Windows'
if ($Version -notmatch $releaseVersionPattern) { throw 'Enter a release version such as 1.0.0 or 1.0.0-beta.1.' }
$releaseRoot = Join-Path (Split-Path -Parent $PSScriptRoot) '.build/releases'
$assets = Get-GitHubReleaseDirectory $releaseRoot $Version
if (!$assets) { throw "No GitHub build for $Version was found in $releaseRoot." }
$public = Get-ReleaseWebsitePublicDirectory
if (!(Test-Path -LiteralPath $public -PathType Container)) { throw "Website public directory does not exist: $public" }
$indexes = @(Get-GitHubReleaseIndexes $assets $Version)
if (!$indexes) { throw "No Windows update indexes were found in $assets." }

$website = Split-Path -Parent $public
$paths = @($indexes | ForEach-Object { "public/downloads/windows/$($_.Name)" })
$message = "Publish Windows $Version update indexes"

function Get-WebsiteGit {
    $command = Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $installRoots = @(
        (Get-ItemPropertyValue -LiteralPath 'HKCU:\SOFTWARE\GitForWindows' -Name InstallPath -ErrorAction SilentlyContinue)
        (Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\GitForWindows' -Name InstallPath -ErrorAction SilentlyContinue)
        (Join-Path $env:ProgramFiles 'Git')
        (Join-Path $env:LOCALAPPDATA 'Programs/Git')
    )
    foreach ($root in $installRoots) {
        if (!$root) { continue }
        $candidate = Join-Path $root 'cmd/git.exe'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $candidate = & $vswhere -products '*' -find 'Common7\IDE\CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git\cmd\git.exe' |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if ($candidate) { return $candidate }
    }
    throw 'Git could not be found. Install Git for Windows or add your existing git.exe to PATH, then try again.'
}

$git = Get-WebsiteGit
Write-Host "Git: $git"

function Invoke-WebsiteGit {
    $PSNativeCommandUseErrorActionPreference = $false
    & $git -C $website @args
    if ($LASTEXITCODE -ne 0) { throw "WebPage git $($args[0]) failed (exit $LASTEXITCODE)." }
}

function Assert-CleanUpdateIndexes {
    if (Invoke-WebsiteGit status --porcelain=v1 --untracked-files=all -- @paths) {
        throw 'The Windows update indexes have local changes in WebPage. Commit or move those changes before publishing.'
    }
}

$repository = Invoke-WebsiteGit rev-parse --show-toplevel
if ([IO.Path]::GetFullPath($repository) -ne [IO.Path]::GetFullPath($website)) {
    throw 'WebPage must be its own Git checkout.'
}
$local = Invoke-WebsiteGit rev-parse HEAD
Assert-CleanUpdateIndexes

$downloadBase = "https://github.com/chocoford/ExcalidrawZ/releases/download/v$Version"
Write-Host "GitHub release: v$Version"
Write-Host "Local artifacts: $assets"
$download = Join-Path ([IO.Path]::GetTempPath()) ('excalidrawz-release-verify-' + [guid]::NewGuid().ToString('N') + '.nupkg')
try {
    $verified = foreach ($index in $indexes) {
        $channel = $index.BaseName.Substring('releases.'.Length)
        $feed = Get-Content -LiteralPath $index.FullName -Raw | ConvertFrom-Json
        $full = @($feed.Assets | Where-Object Type -eq 'Full')
        if ($full.Count -ne 1) { throw "$($index.Name) must contain one full package." }

        if ($channel -in 'win-x64', 'win-arm64') {
            $installer = "ExcalidrawZ-$channel-Setup.exe"
            Write-Host "Verifying GitHub download: $installer"
            Invoke-WebRequest -Uri "$downloadBase/$installer" -Method Head -TimeoutSec 30 | Out-Null
        }

        foreach ($asset in $feed.Assets) {
            $name = [string]$asset.FileName
            $expected = "ExcalidrawZ-$($asset.Version)-$channel-$($asset.Type.ToString().ToLowerInvariant()).nupkg"
            if ($asset.PackageId -cne $packageId -or $asset.Version -ne $Version -or
                $asset.Type -notin 'Full', 'Delta' -or $name -cne $expected -or
                $name -notmatch '^[A-Za-z0-9._-]+\.nupkg$' -or $asset.SHA256 -notmatch '^[A-Fa-f0-9]{64}$' -or $asset.Size -le 0) {
                throw "Invalid package in $($index.Name)."
            }

            $url = "$downloadBase/$([Uri]::EscapeDataString($name))"
            Write-Host "Verifying GitHub download: $name"
            Invoke-WebRequest -Uri $url -OutFile $download -TimeoutSec 300
            if ((Get-Item -LiteralPath $download).Length -ne $asset.Size -or
                (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $asset.SHA256) {
                throw "The GitHub asset '$name' differs from this build. Publish the matching package before updating the website."
            }
            $asset.FileName = $url
        }

        [pscustomobject]@{ Name = $index.Name; Json = $feed | ConvertTo-Json -Depth 8 }
    }
}
finally { if (Test-Path -LiteralPath $download -PathType Leaf) { Remove-Item -LiteralPath $download } }

# Publish the indexes only after every referenced package is publicly downloadable and verified.
if ((Invoke-WebsiteGit rev-parse HEAD) -ne $local) {
    throw 'WebPage changed while the packages were being verified. Run publishing again.'
}
Assert-CleanUpdateIndexes
$destination = Join-Path $public 'downloads/windows'
$null = New-Item -ItemType Directory -Path $destination -Force
foreach ($index in $verified) {
    $path = Join-Path $destination $index.Name
    $temporary = "$path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllText($temporary, $index.Json)
        [IO.File]::Move($temporary, $path, $true)
    }
    finally { if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary } }
    Write-Host "Updated $path"
}
Invoke-WebsiteGit add -- @paths
if (Invoke-WebsiteGit diff --cached --name-only -- @paths) {
    Invoke-WebsiteGit commit --only -m $message -- @paths
    Write-Host "Windows update indexes committed in WebPage ($(Invoke-WebsiteGit rev-parse --short HEAD))."
}
else { Write-Host 'The Windows update indexes are already committed in WebPage.' }
if ($ResultPath) { Set-Content -LiteralPath $ResultPath -Value $destination -Encoding utf8 }
