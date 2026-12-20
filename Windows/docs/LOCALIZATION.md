# Windows localization

Windows native UI strings live in `Windows/src/ExcalidrawZ.App/Localization/Strings.json`.
The generator reads this catalog to produce WinUI `.resw` resources for
18 languages. MRT Core falls back to English for missing translations.

The app follows Windows resource selection at launch. The Store package
declares its supported languages. The unpackaged build uses the Windows
display language and both builds fall back to English. There is no in-app
language setting. The local editor, Viewer and screen annotation start the
bundled core with the language resolved from the same resource index.
The Windows build also enables the existing Hindi, Thai and Vietnamese
locales in the pinned canvas. Each canvas catalog retains its own English
fallback for untranslated terms.
The hosted collaboration page, provider web pages, and provider diagnostics
use their own locale behavior. Protocol fields, file names, keyboard shortcuts
and format identifiers retain their original values.

## Update strings

1. Add or map a stable key in
   `Windows/src/ExcalidrawZ.App/Localization/Strings.json`. Supply `en-US` and add each
   translation under its Windows locale tag, such as `zh-Hans` or `ja`. For
   formatted strings, use .NET composite placeholders such as `{0}`. The
   generator checks that every translation uses the same argument indices as
   the English entry. Keep machine-readable configuration examples in code.
2. Reference the key with `AppText.Get` or `AppText.Format` in C#. For XAML,
   set `x:Uid` and associate its property with a key in the map.
3. Regenerate the checked-in resources with PowerShell 7. They are ordinary
   WinUI build inputs, so Visual Studio and MSBuild can consume them directly.

```powershell
pwsh -NoProfile -File Windows/scripts/Generate-Localization.ps1
pwsh -NoProfile -File Windows/scripts/Generate-Localization.ps1 -Check
pwsh -NoProfile -File Windows/scripts/Generate-Localization.ps1 -Check -Report
```

The same script updates the MSIX language declarations and checks that the
matching canvas language assets exist. `-Report` shows how many native
strings are available in each language and which keys fall back to English.
The generated resources are checked in for Visual Studio and MSBuild.
`dotnet publish` copies the project's PRI into the publish directory, and
`Build-Msix.ps1` requires it in the package payload.

The Debug app accepts `--verify-localization-<language>`, for example
`--verify-localization-zh-Hant`, for a hidden smoke test of native strings, XAML
resources and the real canvas. The test language override applies to the
diagnostic process.
