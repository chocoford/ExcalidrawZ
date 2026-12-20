[CmdletBinding()]
param(
    [string]$BuildDirectory,
    [switch]$Unregister,
    [switch]$Verify
)
$ErrorActionPreference = 'Stop'
if (!$BuildDirectory) {
    $configuration = if ($Verify) { 'Debug' } else { 'Release' }
    $BuildDirectory = Join-Path $PSScriptRoot "../src/ExcalidrawZ.App/bin/x64/$configuration/net10.0-windows10.0.26100.0"
}
$directory = (Resolve-Path -LiteralPath $BuildDirectory).Path
$executable = Join-Path $directory 'ExcalidrawZ.App.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the Windows app first.' }
$reports = Join-Path (Split-Path -Parent $PSScriptRoot) '.build'
$null = New-Item -ItemType Directory -Path $reports -Force
$report = Join-Path (Resolve-Path -LiteralPath $reports).Path ('file-types-' + [Guid]::NewGuid().ToString('N') + '.json')
$mode = if ($Verify) { '--verify-file-types' } elseif ($Unregister) { '--unregister-file-types' } else { '--register-file-types' }
$process = Start-Process -FilePath $executable -ArgumentList @($mode, ('"' + $report + '"')) -WorkingDirectory $directory -WindowStyle Hidden -PassThru
if (-not $process.WaitForExit(20000)) { $process.Kill(); throw 'File type registration timed out.' }
if (-not (Test-Path -LiteralPath $report)) { throw 'File type registration did not produce a report.' }
$result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
if (-not $result.success -or $process.ExitCode -ne 0) { throw $result.error }
$result | ConvertTo-Json -Depth 5
