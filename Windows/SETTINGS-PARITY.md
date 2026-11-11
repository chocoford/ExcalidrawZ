# Settings parity with macOS

Reference: the current source in `ExcalidrawZ/Settings/`.
Windows uses native WinUI controls and retains the Settings breadcrumb.

The drawing defaults use the macOS panel's 260-DIP layout, section order,
28-DIP option buttons, color swatches, paired arrowhead pickers and opacity slider.
Toolbar ordering retains the list's scroll offset and updates shortcut labels
without replacing the selected item.

Toolbar density uses the title bar's available content width after the app
identity and caption-button reservation. It selects the largest fitting tier
(all tools, 9, 6, or the active-tool picker) using control widths and chrome,
with an 8-DIP safety allowance. There are no window-width or sidebar thresholds.

| Category | Windows content | Operational status |
| --- | --- | --- |
| General | Separate app and Excalidraw appearance, folder structure, screen annotation shortcut, feature tips, updates | Both appearance preferences persist and apply independently. The screen annotation shortcut can be recorded or disabled. Other controls state their current Windows limitations. |
| Excalidraw | Toolbar order, reset, capture current drawing settings, default stroke/background, width, variability, style, fill, sloppiness, opacity, fonts, alignment, edges, arrows and arrowheads | Persisted. Toolbar order drives primary tools, overflow menus and numeric shortcuts. Drawing defaults are written only into new files. |
| Media | Media library and unused-media cleanup | Unavailable until Windows has a media index. Existing embedded media are not counted as an empty library. |
| Backups | Dated backup records, export, reveal location and delete | Unavailable until the Windows backup store and recovery workflow exist. |
| Security | Locked content, unlock/lock, recovery key entry/reset and lost-key recovery | Disabled until compatible encrypted-file handling exists. No encryption or protection is claimed. |
| Connected accounts | Account list and disconnect explanation | No Windows cloud account connection backend yet. Local linked folders are separate from cloud accounts. |
| AI | Enable AI; Usage, Settings and Information tabs; model, MCP service mode/ReadMe/status, account provider/ID, policy links | AI, billing and MCP controls are disabled pending Windows services. Legal links work. |
| Fonts | Added fonts, add/remove, open Windows font settings | Opening system font settings works. Canvas font registration is not implemented, so add/remove are disabled. |
| About | App identity, version, build, developer, website, privacy policy and terms | Uses Windows assembly metadata and the same product policy URLs. |

## Platform differences

- iCloud/CloudKit and Spotlight indexing are Apple-specific and are not offered on Windows.
- Apple Pencil and the iOS-only What's New settings route are not macOS settings categories.
- macOS debug-only sidebar/inspector layout experiments are not Windows options.
- Screen annotation uses a live transparent desktop overlay and an opaque native toolbar with contextual selected-element properties. Freeze/Resume preserves marks and undo history. Existing-drawing insertion and save-area selection remain differences. Sparkle is not used on Windows.
- Image inversion is not an option in the current macOS Excalidraw settings view.

## Validation

- Build the Windows app with x64 Debug.
- Storage tests cover preferences round trips, write ordering, corrupt-file handling, toolbar normalization, capture filtering, and new-document defaults.
- Canvas tests cover reordered numeric shortcuts, the lasso exception, fixed letter shortcuts and existing bridge behavior.
- Manual UI verification is left to the developer; do not use computer-use during the user's remote-control session.
