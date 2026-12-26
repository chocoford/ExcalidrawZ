#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][ValidateSet('x64', 'ARM64')][string]$Architecture,
    [Parameter(Mandatory)][string]$Destination,
    [string]$ReleaseConfig,
    [ValidateRange(1, 65535)][int]$BuildNumber
)

$ErrorActionPreference = 'Stop'
$windowsRoot = Split-Path -Parent $PSScriptRoot
$appRoot = Join-Path $windowsRoot 'src/ExcalidrawZ.App'
$runtime = "win-$($Architecture.ToLowerInvariant())"
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$configuration = $null
if ($ReleaseConfig) {
    $configuration = Get-Content -LiteralPath $ReleaseConfig -Raw | ConvertFrom-Json -AsHashtable
    if ($configuration -isnot [System.Collections.IDictionary]) { throw 'The release config must be a JSON object.' }
    if ($configuration.Contains('AI_ACCESS_TOKEN')) {
        if ($configuration['AI_ACCESS_TOKEN']) { throw 'AI_ACCESS_TOKEN is a development token and cannot be released.' }
        $configuration.Remove('AI_ACCESS_TOKEN')
    }
    $clientFields = (Get-Content -LiteralPath (Join-Path $appRoot 'Config/Secrets.example.json') -Raw |
        ConvertFrom-Json -AsHashtable).Keys | Where-Object { $_ -cne 'AI_ACCESS_TOKEN' }
    foreach ($key in $configuration.Keys) {
        if ($key -cnotin $clientFields -or $configuration[$key] -isnot [string]) {
            throw "The release config contains an unsupported field: $key"
        }
    }
}

Push-Location $windowsRoot
try {
    $buildProperties = @()
    if ($PSBoundParameters.ContainsKey('BuildNumber')) {
        $baseVersion = [version]($Version.Split('-')[0])
        $buildProperties = @("-p:FileVersion=$($baseVersion.ToString(3)).$BuildNumber")
    }
    dotnet publish (Join-Path $appRoot 'ExcalidrawZ.App.csproj') -c Release -r $runtime --self-contained true `
        "-p:Platform=$Architecture" "-p:Version=$Version" @buildProperties -p:BuildStandalonePackage=true `
        -p:IncludeLocalServiceConfiguration=false -p:PublishSingleFile=false -o $Destination
    if ($LASTEXITCODE -ne 0) { throw "Could not publish the Windows application for $Architecture." }
}
finally { Pop-Location }

$configPath = Join-Path $Destination 'Config/Secrets.json'
if (Test-Path -LiteralPath $configPath) { throw 'The development config must not be in the published output.' }
if ($null -ne $configuration) {
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $configPath) -Force
    [IO.File]::WriteAllText($configPath, ($configuration | ConvertTo-Json))
}
