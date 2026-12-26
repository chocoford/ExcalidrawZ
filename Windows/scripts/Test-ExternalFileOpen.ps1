param([string]$BuildDirectory = (Join-Path $PSScriptRoot '../src/ExcalidrawZ.App/obj/ExternalFileVerify'))
$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $BuildDirectory).Path
$executable = Join-Path $directory 'ExcalidrawZ.App.exe'
$testRoot = Join-Path (Join-Path $PSScriptRoot '../.build') ('external-file-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $testRoot
$testRoot = (Resolve-Path -LiteralPath $testRoot).Path
$cold = Join-Path $testRoot '外部 drawing.excalidraw'
$warm = Join-Path $testRoot 'Another drawing.EXCALIDRAW'
$scene = '{"type":"excalidraw","version":2,"elements":[{"id":"external-rectangle","type":"rectangle","x":30,"y":40,"width":160,"height":90,"strokeColor":"#000000","backgroundColor":"transparent","fillStyle":"hachure","strokeWidth":1,"strokeStyle":"solid","roughness":1,"opacity":100,"seed":1,"version":1,"versionNonce":1,"isDeleted":false,"angle":0,"groupIds":[],"boundElements":null,"link":null,"locked":false,"updated":1}],"appState":{},"files":{}}'
[IO.File]::WriteAllText($cold, $scene)
[IO.File]::WriteAllText($warm, $scene.Replace('external-rectangle', 'second-external-rectangle'))
$receiver = $null; $sender = $null
try {
    $receiver = Start-Process -FilePath $executable -ArgumentList @('--verify-external-files', 'receiver', ('"' + $testRoot + '"'), ('"' + $cold + '"')) -WindowStyle Hidden -WorkingDirectory $directory -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    while (-not (Test-Path -LiteralPath (Join-Path $testRoot 'receiver.ready'))) {
        $reportPath = Join-Path $testRoot 'receiver.report.json'
        if (Test-Path -LiteralPath $reportPath) { throw ([IO.File]::ReadAllText($reportPath) | ConvertFrom-Json).error }
        if ($receiver.HasExited -or [DateTime]::UtcNow -gt $deadline) { throw 'The isolated receiver did not become ready.' }
        Start-Sleep -Milliseconds 100
    }
    $sender = Start-Process -FilePath $executable -ArgumentList @('--verify-external-files', 'sender', ('"' + $testRoot + '"'), ('"' + $warm + '"'), ('"' + $warm.ToUpperInvariant() + '"')) -WindowStyle Hidden -WorkingDirectory $directory -PassThru
    if (-not $sender.WaitForExit(35000)) { throw 'The second invisible canvas check timed out.' }
    if (-not $receiver.WaitForExit(50000)) { throw 'The invisible canvas check timed out.' }
    $sent = Get-Content -LiteralPath (Join-Path $testRoot 'sender.report.json') -Raw | ConvertFrom-Json
    $received = Get-Content -LiteralPath (Join-Path $testRoot 'receiver.report.json') -Raw | ConvertFrom-Json
    if (-not $sent.success) { throw $sent.error }
    if (-not $received.success) { throw $received.error }
    if ([IO.File]::ReadAllText($cold) -ne $scene -or [IO.File]::ReadAllText($warm) -ne $scene.Replace('external-rectangle', 'second-external-rectangle')) { throw 'The check modified a source drawing.' }
    [PSCustomObject]@{ success = $true; firstWindow = $received; secondWindow = $sent } | ConvertTo-Json
} finally {
    if ($sender -and -not $sender.HasExited) { $sender.Kill() }
    if ($receiver -and -not $receiver.HasExited) { $receiver.Kill() }
}
