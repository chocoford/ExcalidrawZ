[CmdletBinding()]
param([switch]$Check, [switch]$Report)

$ErrorActionPreference = 'Stop'
$windows = Split-Path -Parent $PSScriptRoot
$app = Join-Path $windows 'src/ExcalidrawZ.App'
$map = Get-Content -LiteralPath (Join-Path $app 'Localization/Strings.json') -Encoding utf8 -Raw | ConvertFrom-Json -AsHashtable
$formats = @{}
$locales = [ordered]@{
    'en-US' = 'en'
    'zh-Hans' = 'zh-CN'
    'zh-Hant' = 'zh-TW'
    'ar' = 'ar-SA'
    'de' = 'de-DE'
    'es' = 'es-ES'
    'fr' = 'fr-FR'
    'hi' = 'hi-IN'
    'it' = 'it-IT'
    'ja' = 'ja-JP'
    'ko' = 'ko-KR'
    'nl' = 'nl-NL'
    'pl' = 'pl-PL'
    'pt' = 'pt-BR'
    'ru' = 'ru-RU'
    'th' = 'th-TH'
    'tr' = 'tr-TR'
    'vi' = 'vi-VN'
}
$summary = [Collections.Generic.List[object]]::new()

foreach ($locale in $locales.Keys) {
    $canvasLocale = $locales[$locale]
    if ($canvasLocale -ne 'en' -and -not (Get-ChildItem -LiteralPath (Join-Path $app 'Content/Canvas/assets/locales') -Filter "$canvasLocale-json-*.js" -File | Select-Object -First 1)) {
        throw "The bundled canvas is missing its $canvasLocale locale."
    }
    $entries = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    $entries.Add('AppLocale', $locale)
    $entries.Add('CanvasLocale', $canvasLocale)
    $fallback = [Collections.Generic.List[string]]::new()
    foreach ($entry in $map.strings.GetEnumerator()) {
        $source = $entry.Value
        $value = $source[$locale]
        $formatString = $source.format -or $source['en-US'] -match '(?<!\{)\{\d+'
        if ([string]::IsNullOrEmpty($value) -and $locale -ne 'en-US') {
            # Untranslated phrases fall back to en-US in MRT Core.
            $fallback.Add($entry.Key)
            continue
        }
        if ([string]::IsNullOrWhiteSpace($value)) { throw "Missing $locale text for '$($entry.Key)'." }
        if ($formatString) {
            $null = [Text.CompositeFormat]::Parse($value)
            $arguments = [regex]::Matches($value, '(?<!\{)\{(\d+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
            $signature = $arguments -join ','
            if ($locale -eq 'en-US') { $formats[$entry.Key] = $signature }
            elseif ($formats[$entry.Key] -cne $signature) { throw "Mismatched format arguments in '$($entry.Key)' ($locale)." }
        }
        $entries.Add($entry.Key, $value)
    }
    foreach ($property in $map.xaml.GetEnumerator()) {
        $reference = $property.Value
        $key = if ($reference -is [string]) { $reference } else { $reference.key }
        if (-not $map.strings.Contains($key)) { throw "Unknown string key '$key' for '$($property.Key)'." }
        if (-not $entries.ContainsKey($key)) { continue }
        $value = if ($reference -is [string]) { $entries[$key] } else { '{0} ({1})' -f $entries[$key], $reference.shortcut }
        $entries.Add($property.Key, $value)
    }

    $output = [Text.StringBuilder]::new()
    [void]$output.Append("<?xml version=`"1.0`" encoding=`"utf-8`"?>`n<root>`n")
    [void]$output.Append("  <resheader name=`"resmimetype`"><value>text/microsoft-resx</value></resheader>`n")
    [void]$output.Append("  <resheader name=`"version`"><value>2.0</value></resheader>`n")
    [void]$output.Append("  <resheader name=`"reader`"><value>System.Resources.ResXResourceReader, System.Windows.Forms</value></resheader>`n")
    [void]$output.Append("  <resheader name=`"writer`"><value>System.Resources.ResXResourceWriter, System.Windows.Forms</value></resheader>`n")
    foreach ($entry in $entries.GetEnumerator()) {
        $name = [Security.SecurityElement]::Escape($entry.Key)
        $value = [Security.SecurityElement]::Escape($entry.Value)
        [void]$output.Append("  <data name=`"$name`" xml:space=`"preserve`"><value>$value</value></data>`n")
    }
    [void]$output.Append("</root>`n")
    $path = Join-Path $app "Strings/$locale/Resources.resw"
    $contents = $output.ToString()
    if ($Check) {
        if (!(Test-Path -LiteralPath $path) -or [IO.File]::ReadAllText($path).Replace("`r`n", "`n") -cne $contents) {
            throw "Run Windows/scripts/Generate-Localization.ps1 to update $path."
        }
    } else {
        $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        [IO.File]::WriteAllText($path, $contents, [Text.UTF8Encoding]::new($false))
    }
    $summary.Add([pscustomobject]@{
        Language = $locale
        Available = $map.strings.Count - $fallback.Count
        Fallback = $fallback.Count
        TotalKeys = $map.strings.Count
        FallbackKeys = $fallback.ToArray()
    })
}

$manifestPath = Join-Path $windows 'packaging/AppxManifest.xml'
$manifest = [IO.File]::ReadAllText($manifestPath)
$resourceTags = ($locales.Keys | ForEach-Object { '    <Resource Language="{0}" />' -f $_ }) -join "`n"
$manifestPattern = [regex]::new('(?s)  <Resources>.*?</Resources>')
if ($manifestPattern.Matches($manifest).Count -ne 1) { throw 'Expected one MSIX manifest Resources element.' }
$generatedManifest = $manifestPattern.Replace($manifest.Replace("`r`n", "`n"), "  <Resources>`n$resourceTags`n  </Resources>", 1)
if ($Check) {
    if ($generatedManifest -cne $manifest.Replace("`r`n", "`n")) { throw 'Update the language declarations with Generate-Localization.ps1.' }
} else {
    [IO.File]::WriteAllText($manifestPath, $generatedManifest, [Text.UTF8Encoding]::new($false))
}
if ($Report) {
    $summary | ConvertTo-Json -Depth 4
}
