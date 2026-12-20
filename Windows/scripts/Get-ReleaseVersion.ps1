$projectPath = Join-Path $PSScriptRoot '../src/ExcalidrawZ.App/ExcalidrawZ.App.csproj'
[xml]$project = Get-Content -LiteralPath $projectPath -Raw -ErrorAction Stop
$versions = $project.SelectNodes('/Project/PropertyGroup[not(@Condition)]/Version[not(@Condition)]')
if ($versions.Count -ne 1 -or [string]::IsNullOrWhiteSpace($versions[0].InnerText)) {
    throw 'Set one default <Version> in ExcalidrawZ.App.csproj.'
}
$versions[0].InnerText.Trim()
