$releaseVersionPattern = '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z'

function Get-DefaultReleaseConfig {
    param([switch]$IncludeMissing)

    $config = Join-Path (Split-Path -Parent $PSScriptRoot) 'src/ExcalidrawZ.App/Config/Release.json'
    if ($IncludeMissing -or (Test-Path -LiteralPath $config -PathType Leaf)) { return $config }
}

function Get-ReleaseDestination {
    param([string]$Root, [string]$Version, [ValidateRange(1, 65535)][int]$BuildNumber)

    if ($Version -notmatch $releaseVersionPattern) { throw 'Enter a release version such as 1.0.0 or 1.0.0-beta.1.' }
    Join-Path $Root "$Version.build-$BuildNumber"
}

function Get-ReleaseWebsitePublicDirectory {
    Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'WebPage/public'
}

function Get-GitHubReleaseIndexes {
    param([string]$Directory, [string]$Version)

    if (!(Test-Path -LiteralPath $Directory -PathType Container)) { return }
    $suffix = if ($Version.Contains('-')) { '-preview' } else { '' }
    Get-ChildItem -LiteralPath $Directory -File -Filter 'releases.*.json' |
        Where-Object Name -match "^releases\.win-(?:x64|arm64)$suffix\.json\z"
}

function Get-GitHubReleaseDirectory {
    param([string]$Root, [string]$Version)

    if ($Version -notmatch $releaseVersionPattern -or !(Test-Path -LiteralPath $Root -PathType Container)) { return }
    $directoryPattern = '^' + [regex]::Escape($Version) + '(?:\.build-[1-9][0-9]*)?\z'
    Get-ChildItem -LiteralPath $Root -Directory -Filter "$Version*" |
        Where-Object Name -match $directoryPattern |
        ForEach-Object { Get-GitHubReleaseIndexes (Join-Path $_.FullName 'github') $Version } |
        Sort-Object LastWriteTimeUtc, FullName -Descending |
        Select-Object -First 1 -ExpandProperty DirectoryName
}

function Get-ReleaseArtifact {
    param([string]$Directory, [string]$Target)

    $filter = switch ($Target) {
        'GitHub' { '*-Setup.exe' }
        'Store' { '*.msix' }
        'Index' { 'releases.*.json' }
    }
    if (!$filter) { return }
    Get-ChildItem -LiteralPath $Directory -File -Filter $filter -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -First 1
}

function Publish-ReleaseOutput {
    param([string]$Staging, [string]$Destination)

    $staged = Get-Item -LiteralPath $Staging -Force
    $existing = Get-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
    $destination = [IO.Path]::GetFullPath($Destination)
    $outputRoot = Split-Path -Parent $destination
    if (!$staged.PSIsContainer -or ($staged.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $staged.Parent.FullName -ne $outputRoot -or $staged.Name -notmatch '^release-output-[0-9a-f]{32}$') {
        throw 'Invalid release output staging directory.'
    }
    if ($existing -and (!$existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
        throw "The release destination is not a regular directory: $destination"
    }

    $incoming = Get-Item -LiteralPath (Join-Path $staged.FullName 'artifacts') -Force
    if (!$incoming.PSIsContainer -or ($incoming.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Invalid staged release artifacts directory.'
    }
    $sources = @(Get-ChildItem -LiteralPath $incoming.FullName -Directory)
    if (!$sources -or ($sources | Where-Object { $_.Name -notin 'github', 'store' -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) })) {
        throw 'Unexpected release output directories.'
    }
    foreach ($source in $sources) {
        if (!(Get-ReleaseArtifact $source.FullName $source.Name)) { throw "No packages were produced in $($source.Name)." }
    }
    if (!$existing) {
        [IO.Directory]::Move($incoming.FullName, $destination)
        return
    }

    $backup = Join-Path $staged.FullName 'previous'
    $null = New-Item -Path $backup -ItemType Directory
    $changes = @(foreach ($source in $sources) {
        $target = Join-Path $destination $source.Name
        $current = Get-Item -LiteralPath $target -Force -ErrorAction SilentlyContinue
        if ($current -and (!$current.PSIsContainer -or ($current.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw "The release target is not a regular directory: $target"
        }
        if (!$current) {
            [pscustomobject]@{ Item = $source; Original = $source.FullName; Destination = $target }
            continue
        }

        # Keep the existing output directory so an open Explorer window continues to show its contents.
        $saved = Join-Path $backup $source.Name
        $null = New-Item -ItemType Directory -Path $saved
        foreach ($item in Get-ChildItem -LiteralPath $target -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Unexpected link in release output: $($item.FullName)"
            }
            [pscustomobject]@{ Item = $item; Original = $item.FullName; Destination = (Join-Path $saved $item.Name) }
        }
        foreach ($item in Get-ChildItem -LiteralPath $source.FullName -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Unexpected link in staged release output: $($item.FullName)"
            }
            [pscustomobject]@{ Item = $item; Original = $item.FullName; Destination = (Join-Path $target $item.Name) }
        }
    })

    $completed = 0
    try {
        foreach ($change in $changes) {
            $change.Item.MoveTo($change.Destination)
            $completed++
        }
    }
    catch {
        $publishError = $_.Exception
        $restoreErrors = @(for ($index = $completed - 1; $index -ge 0; $index--) {
            $change = $changes[$index]
            try { $change.Item.MoveTo($change.Original) }
            catch { $_.Exception }
        })
        if ($restoreErrors.Count) {
            throw [AggregateException]::new('Release publication failed and some outputs could not be restored.',
                [Exception[]](@($publishError) + $restoreErrors))
        }
        throw
    }
}

function Remove-ReleaseStaging {
    param([string]$Path, [string]$Root)

    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($item.PSIsContainer -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        $item.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Root)) -and
        $item.Name -match '^release-(stage|output)-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $item.FullName -Recurse -Force -ErrorAction Continue
    }
}
