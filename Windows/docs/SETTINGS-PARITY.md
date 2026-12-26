# Settings parity with macOS

Reference: `origin/dev` at `1f3169a`, under `ExcalidrawZ/Settings/`.
Windows uses native WinUI controls and retains the Settings breadcrumb.

This is an implementation inventory, not full parity acceptance. The
dated [source review and implementation update](PARITY-REVIEW.md) records the
original differences, current repairs and remaining acceptance boundaries.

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
| General | Separate appearance, My Files cloud sync setup, folder structure, annotation shortcut, contextual tips, updates | Appearance and folder styles apply. Cloud sync offers a Coming soon provider sheet (OneDrive, Dropbox, iCloud Drive); activation remains disabled and no selection is persisted. A registered global annotation shortcut can be recorded/disabled; contextual tips persist dismissals. Windows update distribution remains separate. |
| Excalidraw | Toolbar order, reset, capture current drawing settings, default stroke/background, width, variability, style, fill, sloppiness, opacity, fonts, alignment, edges, arrows and arrowheads | Persisted. Toolbar order drives primary tools, overflow menus and numeric shortcuts. Drawing defaults are written only into new files. |
| Media | Embedded image inventory, save, references and cleanup | Scans My Files; cleanup backs up first, retains undoable references, skips locked drawings and reloads the active drawing when reopened. |
| Backups | Automatic snapshots, preview, restore copy, ZIP export and delete | Immutable My Files and linked-local-folder snapshots include presentation settings and other local files; hashes are verified. Restore preserves originals and handles unlinked sources. Mac daily/monthly/yearly retention tiers apply after a complete backup. Offline/reparse files are skipped. |
| Security | File/conversation locks, Hello/recovery-key unlock, automatic/manual re-lock and key management | Compatible authenticated EDZENC encryption covers drawing history, presentation settings and related backups/conversations. Windows session lock/disconnect and 10-minute app inactivity revoke access, cover private surfaces, flush encrypted writes and clear unlock caches. Interrupted locks/key updates resume. Real Windows Hello/session-lock acceptance remains manual. Replacing a lost key cannot decrypt inaccessible originals. |
| Connected accounts | Connect, remote-folder picker, sync status, compare conflicts, reconnect and disconnect | OneDrive/Dropbox/WebDAV adapters, native OAuth return to the original window with cancel/retry, offline cache and conditional saves. Durable conflicts pause that drawing; a local/cloud comparison sheet selects and revalidates the kept version, including deletion. Transfer/pending/error/offline states remain non-obstructive. Cloud identifiers are configured locally; live account/UI acceptance remains. |
| AI | Data & Privacy, AI service picker, enabled Usage / Settings / Info tabs; grouped MCP and account settings | Disabled AI opens the macOS information rows and policy links without constructing account/usage content. Platform AI remains Coming soon without supported configuration; BYOK remains unavailable. Basic MCP stays independent; its Connect guide, mode help, ReadMe editor and runtime status use native Windows controls. Optimized remains entitlement-gated. Purchases/paid identity remain deferred. |
| Fonts | Added-family preview list, footer plus/minus, searchable All/Selected multi-font sheet and Windows font settings | The list previews each family at 14 DIP, uses native Ctrl/Shift selection and Delete/Backspace, and sizes to its rows. Only the empty state reserves 200 DIP. The selection sheet previews 16-DIP family text, keeps a draft and saves only on Done. A native Windows family enumeration replaces registry font-file labels. Selection persists and is registered with ready canvas sessions. |
| About | App identity, version, build, developer, website, privacy policy and terms | Uses Windows assembly metadata and the same product policy URLs. |

## Platform differences

- CloudKit and Spotlight indexing are Apple-specific and are not offered on Windows. The My Files setup sheet includes iCloud Drive via a future iCloud for Windows folder adapter; it does not connect to the existing macOS CloudKit library.
- Apple Pencil and the iOS-only What's New settings route are not macOS settings categories.
- macOS debug-only sidebar/inspector layout experiments are not Windows options.
- Screen annotation defaults to a live transparent desktop overlay. Freeze/Resume uses a separate native background, preserving marks and undo history; saves capture live pixels or reuse the frozen image. Saving can insert into an existing managed/local/cloud drawing, retain recent destinations and choose full-screen/area scope during annotation. Its live capture border and eight resize handles remain editable with marks visible; switching scopes retains the area. Sparkle is not used on Windows.
- Image inversion is not an option in the current macOS Excalidraw settings view.

## AI presentation reference (2026-11-16)

Compared with `origin/dev` at `1f3169a`, under `Settings/AISettings`:

- AI off shows **AI Data & Privacy**, None / ExcalidrawZ AI / BYOK, the eight information/policy rows and the disabled-service footer. Unavailable services cannot be selected. Merely opening Settings does not request an AI account, credits or transactions.
- Each Form section has one shared rounded surface and row separators, not individual Windows setting cards. Information retains its 22-DIP icon column, 12-DIP icon/text gap and 4-DIP title/body spacing. The header tab strip has a shared capsule with 72×26-DIP segments, 2-DIP gaps, 3-DIP inset and a 16% accent selected fill. It uses WinUI's native ToggleButton states and keyboard/automation behavior.
- Enabled AI uses **Usage / Settings / Info**, with the tab picker in the section header. Settings groups service/model, MCP, then Account; Info does not repeat the service picker. Narrow Windows layouts place header controls below the title and row controls below their captions; unused grid rows do not add spacing.
- Independent MCP access while AI is off is a small **MCP settings** footer link. The MCP Form uses a compact header/Connect action, four shared rows, Basic/Optimized segmented picker, help beside its label, and the source's **ReadMe** label. The Windows port control is preserved under collapsed Advanced. Interaction Mode preserves the paid Optimized gate; ReadMe restores a draft and commits only on Done, with both actions in the header. Informational sheets have only the top-right close action. The connection sheet uses a shared Claude / Codex / VS Code capsule with Windows configuration paths and the configured loopback port.
- Usage now has the source's 176×106 half gauge, plan badge/Upgrade action, 120-DIP seven-day chart and Recent/Files activity grouping. Full history is requested in 100-item aggregate pages; Recent displays 20 at a time. The gauge denominator includes purchased credits, the chart uses negative transactions by local day, and Files groups only consumption requests using the original transaction metadata. Missing balances or malformed histories show an error, not fabricated zero data.
- This UI work does not activate BYOK, complete Scheme/tool routing or validate private live AI responses. Source-backed UI reconstruction and Windows-only synthetic rendering are not a side-by-side visual acceptance against a running macOS build.

The hidden native parity diagnostic covers disabled and enabled presentation, independent MCP access, service-off transitions, native tab automation (including the previous segment's cleared visual fill), group/strip/gauge/chart geometry, credit/transaction aggregation, control callbacks, guide configurations, and horizontal bounds at 360/800 DIP in light/dark themes. It also renders Info, MCP and Usage synthetic visual trees to PNGs for inspection. It uses no user data, network, desktop capture or clipboard mutation. Live visual acceptance remains with the developer.

## Page-by-page presentation review (2026-11-16)

The preceding implementation inventory was insufficient visual acceptance: several
pages reproduced operations as generic button stacks while losing the macOS view's
structure. This pass checks all nine categories against their source and renders
the same Windows presentation controls with synthetic data.

Shared Form, row, group and segmented controls are extracted from the AI-only
helpers. A section has one surface with separators; normal row labels are regular
weight, section headings are semibold, and descriptions remain secondary. The
Windows breadcrumb is retained at 24 DIP rather than the previous 32 DIP.

| Page / source | Presentation corrected | Windows-specific behavior retained |
| --- | --- | --- |
| General / `GeneralSettingsView.swift` | Paired appearance radio rows; compact shortcut recorder/clear action; folder-structure examples; source section sequence; grouped help, updates and sync controls | Ctrl/Alt/Shift/Win shortcuts, extra feature-tip enablement, deferred update distribution and provider-selection Coming soon |
| Excalidraw / `ExcalidrawSettingsView.swift` | Tool list in a single section, visible drag handles and header Reset; no nested height-limited tool list; drawing editor/actions within a shared Form surface | Native drag/reorder and secondary up/down controls; existing 260-DIP drawing editor and new-file-only persistence |
| Media / `MediaSettings/MediasSettingsView.swift` | Adaptive 150–220-DIP gallery with source gutters; selection reveals a 320-DIP detail inspector with preview, metadata, save and references; Clean Up stays a separate lower action | Inspector stacks on narrow windows; unreadable drawings are skipped; cleanup confirms and backs up before mutation |
| Backups / `BackupsSettings/BackupsSettingsView.swift`, `BackupsHomeView.swift` | Snapshot browser in a shared surface; 240-DIP date/file navigation with counts and sizes; centered introduction and snapshot summary; file context, metadata, framed preview, inline loading/error and Restore copy | Narrow windows stack full-width panes within the same finite viewport; no added manual-backup or enable controls; deletion stays a scoped destructive menu plus confirmation; locked preview still requires restoring/unlocking a copy |
| Security / `SecuritySettingsView.swift` | State-driven empty/gated/managed content; direct system authentication and separate recovery-key input; per-file state/actions; reset-key and lost-key sheets; relocking covers the list | Windows Hello/Credential Manager and top-right close buttons; backup counts also allow retrying a partial lost-key cleanup |
| Connected accounts / `CloudStorageSettingsView.swift` | Empty account state and direct account rows, provider caption, sync indicator and inline disconnect replace three large provider buttons and per-folder expanders | Connect menu and Reconnect retained; disconnect uses native Danger + Cancel confirmation; existing Windows connection records still represent linked remote roots |
| AI / `AISettings/` | Grouped information/settings, source capsule tabs, MCP rows and Usage summary/chart reviewed with the shared Form styles | Existing activation/entitlement gates and unimplemented BYOK/Scheme boundaries remain |
| Fonts / `FontsSettingsView.swift` | Own-face previews, natural list height, native extended selection, bottom add/remove, searchable draft selector, source 14/16-DIP samples and 200-DIP empty state | Windows font families and system font-settings entry; Ctrl replaces Command |
| About / `AboutView.swift` | 128-DIP centered app identity, shared version/build rows, compact policy footer and developer section | Windows assembly version/build and native links |

The native diagnostic visits all nine real category layouts at 800/360 DIP in
light/dark themes. Gallery/browser/account/security controls use synthetic models,
not a MainWindow or live accounts. It validates native font previews and item
invocation, search plus selection filters, cancel/commit, set removal, backup
tree-selection routing and stale-preview rejection, and protected-list cover.
Dark wide PNGs are emitted as `Settings-<category>-dark.png`, with separate picker
and detail-state renders, under the chosen build output. This is source-based
reconstruction plus Windows rendering inspection, not a side-by-side macOS runtime
acceptance or a claim that the documented functional differences are implemented.

### Backups page design follow-up

This covers Settings → Backups as a whole, including entry, empty state, snapshot
summary, folder browsing and selected-file detail. The source's centered hero,
summary hierarchy and 240-DIP navigation are retained with native Windows fonts,
selection indicators, buttons and menus. Windows shows actual file counts/size
and copy-restoration guidance rather than claiming all snapshots are encrypted.
There is no added Back up now, backup enable switch or global backup-settings
toolbar: these were Windows additions, not controls present in the macOS page.
Delete backup is kept out of the primary action row and retains Danger + Cancel.

Click/Enter on a date enters its file tree directly, with no extra Browse files
step. All snapshots returns to the introduction. The file detail
keeps the snapshot date, path, size, restore action and preview together. Snapshot
refreshes preserve the selected immutable file and its loaded preview; late
preview/error responses are identity-checked. Mutations disable their actions
while leaving navigation and current content available. The Backups page uses
a bounded Grid in the remaining Settings viewport, retaining 40 DIP of bottom
padding as the window grows or shrinks. List/tree and detail panes scroll
internally; entering a snapshot or opening a file does not change the frame.
Other Settings pages keep their existing outer scrolling. Operation progress
stays inline with the navigation caption, without reducing the browser height.

Synthetic native checks cover those states in light/dark at 360/800 DIP, restore
and deletion routing, busy-state navigation, refresh retention, late responses,
and clearing a removed snapshot. Additional checks compare the browser's height
and top position across routes, including 30 snapshots and a 60-file tree.
Resizing from 720 to 560/900 DIP verifies the fixed bottom inset, proportional
height change and retained selection/preview in both widths and themes.
The narrow preview also gets a scrolled render.
The diagnostic host is natively disabled so programmatic keyboard-focus requests
cannot activate it; a foreground-event guard verifies that its HWND never took
focus. Before/after renders are kept under the ignored `Windows/.build/backup-settings-design/`
directory. They render the controls with synthetic data, not the developer's
desktop or library, and do not replace macOS runtime visual acceptance.

Settings navigation uses the same `SidebarPageSelection` coordinator in the
window and native checks. Settings remains a real entry in NavigationView's
selection model; its built-in row is collapsed because the existing footer gear
provides the visible representation. Selecting this native entry replaces the
former null-selection and manual-row-clearing approach. Later unexpected native
selections are redirected to Settings after the current event finishes; queued
corrections are discarded when navigation leaves Settings. The root tap handler only redirects
focus to Home/Collaboration when that page is still current and the tap is inside
it. Native checks wait for the sidebar to load and require a nonempty, visibly
selected Home indicator as their baseline. A legacy-path comparison reproduced
`SelectedItem == null` and `Home.IsSelected == false` with the purple indicator
still visible. The replacement must raise `IsSettingsSelected`, hide those same
main-menu indicators and retain the gear highlight. Checks also inject a late Home
selection, then verify that a real return to Home, a folder or a drawing is preserved.
The before/after PNGs and comparison JSON are saved under the ignored
`Windows/.build/settings-native-selection/` directory.

### Security behavior follow-up (2026-11-17)

`AppFeatureAvailability.ContentEncryption` is enabled: the Security card on the
Settings home page, My Files Lock drawing command and protected-file access are
available together.

The earlier presentation pass did not complete the Security workflow. The extra
recovery-key options expander has now been removed. The page loads asynchronously,
reuses an active session, and otherwise attempts Windows Hello once per entry when
a saved key and system authentication are available. Manual input validates the
key against drawing content before updating the saved credential. Matching files
are unlocked as a batch; different keys and damaged files do not prevent other
drawings from unlocking. Errors stay inline and busy controls are disabled.

My Files and Recently Deleted share catalog identities in this list, including
individual members of a deleted group. Rows show temporary unlock state, timestamp
and a state-dependent menu. Removing a lock also removes protection from that
item's checkpoints and presentation metadata; original path reuse cannot redirect
an operation to a different file. Session revocation immediately covers the list
and cancels in-flight unlocks.

Reset Recovery Key first requires any remaining locked drawings to be unlocked.
The sheet includes Copy and a saved-new-key checkbox; failures stay in the sheet.
Both initial key creation and reset also offer a native Save Recovery Key action,
exporting a UTF-8 text document with the complete key and recovery note, following
the initial macOS lock sheet's file-export option. Picker cancellation leaves the
sheet unchanged, failures stay inline, and export does not automatically confirm
that the user has saved the key.
The existing resumable migration can use multiple previously unlocked keys, and
successful completion keeps the management session unlocked. Windows Hello is not
invoked again for that authorized update.

Lost Recovery Key is a separate destructive flow with affected-file/backup counts,
exact DELETE confirmation, Danger + Cancel and a top-right close button. It deletes
only protected drawings, their history and encrypted backup drawing copies, keeping
plaintext siblings and their backup manifest entries. Changed content requires a
new review; interrupted backup cleanup can be retried. Saved credentials are
cleared after successful cleanup. These operations are serialized with saves and
backup protection.

Storage regressions use temporary libraries and cover multiple keys, deleted-group
members, reused paths, related metadata, session revocation, damaged content,
changed deletion plans, partial cleanup and resumable key migration. Native checks
render empty/protected/mixed-state content, lost-key and reset-key controls at
360/800 DIP in both themes. They exercise UI callbacks with synthetic models and
do not authenticate Windows Hello, touch the user library, or mutate the clipboard.
Live biometric authentication and macOS runtime visual acceptance remain manual.

Dialog button roles are applied centrally: ordinary affirmative actions use the
accent style and Primary default; destructive actions use Danger and no default
Enter action; Cancel explicitly uses the neutral native style. This also fixes
the key sheets, cloud disconnect and backup deletion dialogs that had selected
Close as the default and therefore accented Cancel. Native diagnostics open actual
offscreen dialogs and inspect their rendered buttons before and after key
confirmation, as well as testing save/copy callbacks without opening a file picker
or mutating the clipboard.

The encryption entry points are enabled. A second mechanism review adds fail-closed
handling for missing or externally replaced protected files: autosave and related
metadata writes cannot recreate them as plaintext. Explicit new-document creation
can reuse a deleted name without dropping the previous protection marker on a
failed write. Removing a lock links its final write to the unlock-session lifetime,
so revocation cancels an in-flight plaintext commit. Locking an already protected
file does not generate or replace its recovery key.

Normal file opening, covered-canvas unlock and annotation insertion validate the key
inside the input sheet and save the credential only after successful decryption;
annotation authentication uses its own window as the owner. Encrypted envelope
parsing rejects incomplete or malformed recovery/payload metadata with a recoverable
format error. Tests cover wrong keys, modified ciphertext, session revocation,
interrupted operations, encrypted saves and related metadata, plus an independently
generated Node crypto reference vector matching the Swift format. This vector is
an interoperability-format check, not a macOS runtime test.
Protected saves follow the envelope rather than the filename extension, including
externally opened `.json` drawings. File-content identity is enforced so checkpoint
and other encrypted payload types cannot be substituted for drawing content.
Protected canvas loads validate their captured read session again after the renderer
finishes. Revocation clears a pending protected preview and interrupts its scene
load, so a delayed paint cannot reopen content from an expired session.

### System-first unlocking

Unlock entry order now follows `LockedFileUnlockView.swift`: first reuse the active
recovery-key session, then attempt system authentication once for the request.
Ordinary drawing opens authenticate directly and, on cancellation, remain on an
inline locked canvas with a primary Windows Hello action and a secondary Use
Recovery Key link. They do not open the recovery-key input sheet automatically.
The key input is an explicit secondary action. Devices without a saved key or
usable Windows Hello explain why recovery is necessary.

Settings per-file unlock, annotation insertion and protected conversations use the
same ordering. Their Windows dialog defaults to system unlock without a visible
password field; recovery input appears only after explicit selection or system
unavailability. Canceling native authentication never forces recovery or repeats
the automatic prompt. A valid session also avoids repeat authentication when
opening another drawing with the same key. Relocking, expiry, Windows session lock
and disposal forget the active key; persisted credentials alone do not authorize
decryption. Key rotation activates its new key only within the authorized update,
not when resuming its journal at startup.

Domain checks exercise request ordering, cancellation, one automatic attempt,
explicit recovery and session forgetting. Native checks use the actual inline
canvas gate and system/recovery dialog layouts with synthetic data. They do not
claim to verify a real Windows Hello biometric/PIN interaction.

## Validation

- Build the Windows app with x64 Debug.
- Storage tests cover preferences round trips, write ordering, corrupt-file handling, toolbar normalization, capture filtering, and new-document defaults.
- Canvas tests cover reordered numeric shortcuts, the lasso exception, fixed letter shortcuts and existing bridge behavior.
- Manual UI verification is left to the developer; do not use computer-use during the user's remote-control session.
