# Runs production freeze/resume state transitions without showing a window, a browser or user content.
param([string]$BuildDirectory = (Join-Path $PSScriptRoot '../src/ExcalidrawZ.App/obj/FeatureParityVerify'))
$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $BuildDirectory).Path
$executable = Join-Path $directory 'ExcalidrawZ.App.exe'
$reportPath = Join-Path $directory 'annotation-freeze-check.json'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw 'Build the x64 Debug app first.' }
if (Test-Path -LiteralPath $reportPath -PathType Leaf) { Remove-Item -LiteralPath $reportPath }
$process = Start-Process -FilePath $executable -ArgumentList '--verify-annotation-freeze' -WorkingDirectory $directory -WindowStyle Hidden -PassThru
if (-not $process.WaitForExit(20000)) { $process.Kill(); throw 'The invisible freeze check timed out.' }
if (-not (Test-Path -LiteralPath $reportPath -PathType Leaf)) { throw 'The Debug freeze check did not produce a report.' }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
if (-not $report.success) { throw $report.error }
$report | ConvertTo-Json -Depth 5
