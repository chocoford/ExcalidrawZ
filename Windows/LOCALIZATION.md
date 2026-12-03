# Windows localization approach

## Current state

The WinUI app currently uses English strings in XAML and C#. There is no `.resw`
catalog or centralized native localization service yet. The embedded drawing
core is a separate localization surface.

The checked-in Apple `ExcalidrawZ/Localizable.xcstrings` catalog has 1,355 keys,
with localization entries for 18 languages: English, Simplified/Traditional
Chinese, Arabic, German, Spanish, French, Hindi, Italian, Japanese, Korean,
Dutch, Polish, Portuguese, Russian, Thai, Turkish and Vietnamese. Entry counts
do not establish translation quality or whether each translation is current.

## Proposed implementation

1. Use the Windows App SDK's native `Strings/<BCP-47>/Resources.resw` files.
   Assign stable `x:Uid` identifiers to XAML controls and use one `Localization`
   service based on `Microsoft.Windows.ApplicationModel.Resources.ResourceLoader`
   for dynamic controls, menus, errors and accessibility names.
2. Maintain a small explicit mapping from Windows semantic keys to the existing
   Apple catalog keys. Generate `.resw` at build time from `.xcstrings`, with
   Windows-only overrides for File Explorer, Ctrl shortcuts, platform-specific
   account descriptions and native window actions. Do not parse an Apple catalog
   at runtime or maintain a second independent set of shared translations.
3. Convert placeholders deliberately (`%@`, `%lld`, positional arguments and
   escaping), validate argument counts and handle plural variations explicitly.
   Fail CI on broken placeholders or duplicate IDs. Report unmapped keys and
   translation fallback coverage rather than silently discarding them.
4. Follow Windows language preferences by default. An optional app-language
   preference should be applied before resource loading through
   `Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride`.
   Recreate the window or restart the app after changing it so native XAML and
   programmatic controls agree. Keep date/number formatting culture-aware.
5. Add a locale message to the canvas bridge and connect it to the core's actual
   supported language API after verifying that API. Native `.resw` changes alone
   do not localize the WebView, math validation, embedded PDF controls or the
   remote collaboration app. The remote collaboration locale contract needs to
   be confirmed separately.
6. Roll out en-US and zh-Hans first, then zh-Hant and the remaining Apple
   languages after checking UI coverage. Test longer German text, large text
   scaling, screen-reader labels and Arabic RTL. Native shell direction can
   change; drawing coordinates and formulas retain their own direction.

This batch documents the approach; it does not claim the Windows UI has already
been translated.

References: [WinUI 3 localization](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/localize-winui3-app),
[PrimaryLanguageOverride](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.windows.globalization.applicationlanguages.primarylanguageoverride).
