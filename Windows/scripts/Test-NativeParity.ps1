param([string]$BuildDirectory = (Join-Path $PSScriptRoot '../src/ExcalidrawZ.App/obj/ParityVerify'))
$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $BuildDirectory).Path
$report = Join-Path $directory 'parity-native-check.json'
if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
$process = Start-Process -FilePath (Join-Path $directory 'ExcalidrawZ.App.exe') -ArgumentList '--verify-native-parity' -WindowStyle Hidden -WorkingDirectory $directory -PassThru
try {
    if (-not $process.WaitForExit(60000)) { throw 'The isolated native parity check timed out.' }
    if (-not (Test-Path -LiteralPath $report)) { throw 'The native parity check did not write its report.' }
    $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if (-not $result.success) { throw $result.error }
    $result | ConvertTo-Json -Depth 8
} finally {
    if (-not $process.HasExited) { $process.Kill() }
}
