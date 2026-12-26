param(
    [Parameter(Mandatory = $true)][string]$PackagePath
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $PackagePath).Path
$destination = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../src/ExcalidrawZ.App/Config/ToolContracts/Apple'))
$manifest = Get-Content -LiteralPath (Join-Path $source 'MANIFEST_AIChat.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.git_base_commit -notmatch '^[0-9a-f]{40}$' -or $manifest.original_file_count -ne $manifest.files.Count) { throw 'Invalid supplement provenance.' }

# Preserve owner resources verbatim. Prompts and local sync scripts are reference
# material; platform prompts are owned by the server and are not client assets.
$runtimePaths = @(
    'ExcalidrawZ/SidebarTrailing/AIChat/Tools/ReadFileTool/ReadFileToolSchema.json',
    'ExcalidrawZ/SidebarTrailing/AIChat/Tools/AdjustElementsTool/AdjustElementsToolSchema.json',
    'ExcalidrawZ/SidebarTrailing/AIChat/Tools/AdjustElementsTool/AdjustElementsToolDescription.md',
    'ExcalidrawZ/SidebarTrailing/AIChat/Tools/InsertMathTool/InsertMathToolSchema.json',
    'ExcalidrawZ/SidebarTrailing/AIChat/Tools/NavigateCanvasTool/NavigateCanvasToolSchema.json',
    'ExcalidrawZ/Utils/MCP/Optimized/Resources/ExcalidrawMCPOptimizedInstructions.md',
    'ExcalidrawZ/Utils/MCP/Optimized/Resources/ExcalidrawMCPOptimizedReadMe.md',
    'ExcalidrawZ/Utils/MCP/Optimized/Resources/ExcalidrawMCPOptimizedSchemas.json',
    'ExcalidrawZ/Utils/MCP/Optimized/Resources/ExcalidrawMCPOptimizedToolDescriptions.json'
)
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $manifest.files) {
    $relative = [string]$entry.path
    if ([IO.Path]::IsPathRooted($relative) -or $relative.Contains('\') -or $relative.Split('/') -contains '..' -or !$seen.Add($relative)) { throw 'Unsafe or duplicate resource path.' }
    $path = [IO.Path]::GetFullPath((Join-Path $source $relative))
    if (!$path.StartsWith($source.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Resource escaped package directory.' }
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing resource: $relative" }
    if ((Get-Item -LiteralPath $path).Length -ne $entry.size -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.sha256) { throw "Resource verification failed: $relative" }
}
$selected = @($manifest.files | Where-Object { $runtimePaths -ccontains $_.path })
if ($selected.Count -ne $runtimePaths.Count) { throw 'The supplement is missing required original runtime resources.' }
# Preflight every destination before copying; never replace a customized resource.
foreach ($entry in $selected) {
    $path = Join-Path $destination $entry.path
    if ((Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.sha256) { throw "Existing resource differs; preserve it before importing: $($entry.path)" }
}
foreach ($entry in $selected) {
    $path = Join-Path $destination $entry.path
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force
    [IO.File]::WriteAllBytes($path, [IO.File]::ReadAllBytes((Join-Path $source $entry.path)))
}
$provenance = [ordered]@{ schemaVersion = 1; gitBaseCommit = $manifest.git_base_commit; snapshotDate = $manifest.snapshot_date; files = @($selected | Select-Object path,size,sha256) }
[IO.File]::WriteAllText((Join-Path $destination 'source.json'), ($provenance | ConvertTo-Json -Depth 5))
Write-Output "Verified $($seen.Count) original resources; imported $($selected.Count) runtime assets without rewriting their contents."
Write-Output 'Original schemas alone do not enable AI or Optimized MCP; executor/routing alignment is still required.'
