[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$RootPath)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$assets = Join-Path (Resolve-Path -LiteralPath $RootPath).Path 'assets'
$enabled = @('hi-IN', 'th-TH', 'vi-VN')
foreach ($language in $enabled) {
    if (-not (Get-ChildItem -LiteralPath (Join-Path $assets 'locales') -Filter "$language-json-*.js" -File | Select-Object -First 1)) {
        throw "The canvas bundle is missing $language."
    }
}

# The pinned core has all three chunks, but its locale list filters Hindi and
# Vietnamese by completion percentage and omits Thai. Keep its threshold for
# every language other than the three that the Windows shell offers.
$identifier = '[A-Za-z_$][\w$]*'
$pattern = '({code:"vi-VN",label:"[^"]+"}(?:,{code:"[^"]+",label:"[^"]+"})*)\]\.filter\((?<item>' +
    $identifier + ')=>(?<score>' + $identifier + '\[\k<item>\.code\]>=' + $identifier + ')\)(?=\.sort\()'
$marker = '/*ExcalidrawZ.Windows.locale*/'
$updatedCount = 0
foreach ($bundle in (Get-ChildItem -LiteralPath $assets -Filter 'index-*.js' -File)) {
    $source = [IO.File]::ReadAllText($bundle.FullName)
    if ($source.Contains($marker)) { $updatedCount++; continue }
    $matches = [regex]::Matches($source, $pattern)
    if ($matches.Count -eq 0) { continue }
    if ($matches.Count -ne 1) { throw 'The canvas locale registration is ambiguous.' }
    $match = $matches[0]
    $item = $match.Groups['item'].Value
    $score = $match.Groups['score'].Value
    $locales = ($enabled | ForEach-Object { '"' + $_ + '"' }) -join ','
    $thaiLabel = [string][char]0x0E44 + [char]0x0E17 + [char]0x0E22
    $thai = if ($source.Contains('{code:"th-TH",label:')) { '' } else { ',{code:"th-TH",label:"' + $thaiLabel + '"}' }
    $replacement = $match.Groups[1].Value + $thai + '].filter(' +
        $item + '=>' + $score + '||[' + $locales + '].includes(' + $item + '.code)' + $marker + ')'
    $result = $source.Substring(0, $match.Index) + $replacement + $source.Substring($match.Index + $match.Length)
    [IO.File]::WriteAllText($bundle.FullName, $result, [Text.UTF8Encoding]::new($false))
    $updatedCount++
}
if ($updatedCount -ne 1) {
    throw 'The pinned canvas locale registration changed. Check Hindi, Thai and Vietnamese before publishing.'
}
