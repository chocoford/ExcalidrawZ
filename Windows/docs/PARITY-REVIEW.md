# macOS parity review

## Windows alignment follow-up

Implemented against macOS `dev` at `8858404d`:

- Linked local folders now refresh loaded folder indices after external changes. Event bursts are combined, unchanged listings retain their existing rows, and cloud caches keep their separate sync path.
- My Files sibling groups and Linked Storage roots can be reordered by dragging their rows. Group ordering follows the catalog ID across renames, and the built-in Default group keeps its position.
- Cloud drawings can be renamed or moved within a linked root using the existing folder picker. The queued operation calls the provider's move API and preserves the remote item identity where the provider supports it. Revision/name conflicts keep the local edit and remote files in place while unrelated drawings sync. OneDrive, Dropbox and supported WebDAV services expose their browser recycle-bin links.
- Backups can show encrypted drawing previews in place using the current unlock session, Windows Hello or a Recovery Key. Relocking clears the visible preview and rejects late renders. The original backup stays encrypted.
- Canvas drops of drawings, PDFs and library files show a cancellable read stage. Drawings then offer preview, import or replacement with a history recovery point. PDFs and libraries continue to their own confirmation sheets. Plain image drops continue through the existing canvas behavior.
- Linked Storage and Connected Accounts offer Google Drive. Windows uses Google Picker for scoped folder linking and additional file grants, with desktop loopback OAuth and the existing linked-folder cache. A configured Desktop OAuth client is required for live sign-in.

The cloud comparison was refined against the same macOS source. macOS exposes renaming a cloud subfolder in place, and its cloud index follows provider item IDs across remote path changes. A cross-parent folder move and a dedicated queued-metadata conflict resolver were not found in the macOS UI.

Windows now queues subfolder renames for replay and follows remote renames and moves for providers with stable IDs. A move keeps the existing cached drawing and its edits, and does not replace an occupied destination. WebDAV uses URL identities, so external changes cannot generally be correlated by ID. Cloud deletes now require a persisted in-app delete request for the recorded remote revision. Missing cache files and folders are restored from the provider.

Remaining gaps include complete AI Scheme/BYOK and Optimized MCP execution, native/canvas localization, and signed distribution and updates. My Files cross-device sync and paid entitlement/purchases remain intentionally deferred. Native pointer drag on an interactive desktop, Windows Hello and live cloud accounts still need acceptance.

## Current source audit — 2026-11-30

Reference: fetched `origin/dev` at `8858404d` (2026-11-25), 26 commits
after the previous `1f3169ad` reference. Fetching updated the remote reference
only; the Windows branch and working tree were not merged or replaced.
After the owner's follow-up, direct Git fetch retries encountered connection
resets/timeouts. A GitHub API comparison of that exact commit against `dev`
returned `identical`, with zero additional commits; the audited source is current
for this check.
The tables below record the audit before the Windows alignment follow-up.

The main editing, insertion/export, external-open/Temporary, collaboration,
Viewer, annotation, managed catalog/Recently Deleted, backup and encryption
paths have substantive implementations. This does not mean every interaction
or latest macOS feature is complete. In particular, the previous item 9 remains
partial. The following gaps are confirmed in the current sources:

| Area | Remaining Windows gap | Source evidence |
| --- | --- | --- |
| Linked local folders | The saved index and on-demand folder reads exist, but there is no filesystem change listener. External changes depend on startup, navigation, explicit refresh or an app-originated operation rather than the Mac event/index refresh pipeline. | Windows `MainWindow.LinkedFolderPersistence.cs`, `MainWindow.LinkedFolders.cs`; Mac `Utils/LinkedFolderIndex/` and `Sidebar/Local/`. |
| Cloud metadata operations | Provider `MoveAsync` exists but has no production caller. The synchronizer compares cached relative paths and handles missing/new paths as deletion/upload; native remote rename/move identity and queued metadata replay are not aligned. Cloud-root menus also lack the Mac browser-trash action. | Windows `CloudWorkspaceSynchronizer.cs`, `MainWindow.CloudStorage.cs`; Mac `CloudStorageMetadataOperation.swift`, `CloudStorageDocumentStore.swift`, `CloudStorageItemContextMenu.swift`. This is a source inference, not a live-provider test. |
| Encrypted backup preview | Windows explicitly asks the user to restore a copy before unlocking it. Mac offers system authentication/recovery-key unlocking directly inside the backup preview. | Windows `Views/LibraryManagementView.cs:147`; Mac `Settings/BackupsSettings/BackupsSettingsView.swift`, `BackupLockedPreviewView.swift`. |
| Native canvas file drops | Windows intercepts PDF drops and has separate image/library insertion routes. The new Mac unified cancellable reading session and drawing preview with Replace/Import choices are not implemented. External Open/Temporary support does not satisfy this flow. | Windows `Hosting/canvas-bridge.js`, `MainWindow.InsertContent.cs`; Mac `Editor/NativeFileDropSheet.swift`, `DroppedDrawingImportSheet.swift`, `Helpers/ExcalidrawCore+NativeFileDrop.swift`. |
| Folder drag/reordering | Windows supports managed-file drag/reordering and dropping files into groups. Group siblings are still sorted by name, and group rows are not drag sources; Mac sibling-group and linked-root reordering are not aligned. | Windows `MainWindow.Documents.cs`, `MainWindow.SidebarDrag.cs`; Mac `Sidebar/GroupRowView+DragMove.swift`, `LinkedStorageRootReordering.swift`. |
| Google Drive | Mac now registers a configured Google Drive provider, including authorization/access handling. Windows has only OneDrive, Dropbox and WebDAV routes/providers. Box source alone is not counted as a shipped Mac feature because the Mac bootstrap does not register it. | Windows `PrivateServiceConfiguration.cs`, `MainWindow.LinkedStorageMenus.cs`; Mac `Persistence/CloudStorage/CloudStorageBootstrap.swift`. |
| AI / Scheme / BYOK | Streamed chat, history and checkpoint scaffolding exist, but Scheme and Basic/Optimized BYOK routing are incomplete, BYOK is disabled, and the native message/tool/proposal presentation is still simplified. The executor handles only a subset of the canonical math/drawing options and approval/proposal behavior. Canonical resource import is not executor completion; Windows platform identity also remains a dependency. | Windows `Views/AISettingsView.cs`, `Views/AIChatView.cs`, `MainWindow.AiTools.cs`; Mac `Settings/AISettings/`, `SidebarTrailing/AIChat/Tools/` and proposal views. |
| Optimized MCP | Original assets and some native aliases are present, but full canonical executor semantics and end-to-end behavior remain incomplete. Basic MCP exists and its ReadMe reset is already implemented; do not list those as missing. | Windows `MainWindow.Mcp.Optimized.cs`, `MainWindow.Mcp.cs`, `Storage/AI/AiToolContracts.cs`; Mac `Utils/MCP/`. |
| Localization | No native `.resw` catalog/localization service or coordinated canvas locale route exists. The shared-catalog mapping/generation workflow is documented only. | Windows `LOCALIZATION.md` and hardcoded native strings; Mac `Localizable.xcstrings`. |
| Updates / distribution | Settings update controls remain unavailable. MSIX/file associations/icons have implementation, but unsigned packaging is not signed installation, Store acceptance or an update channel. | Windows `Views/SettingsView.Controls.cs`, `Windows/scripts/Build-Msix.ps1`; Mac non-App-Store `Sparkle/`. |

The owner-supplied originals under ignored `Config/ToolContracts/Apple/` are
present. The executable bundles expected by `AiToolContracts` are currently
absent: `macos-ai-tools.json`, `macos-optimized-mcp-tools.json`, and
`macos-optimized-mcp-instructions.md`. Supplying identity configuration alone
will therefore not enable the complete AI/MCP flow. Their generation/wiring,
executor parity and native presentation must be completed together.

Two intentional deferrals remain separate from the repair list:

- My Files cross-device synchronization/migration: provider setup sheet only,
  as requested. Linked cloud storage is a different implemented feature.
- Purchases, restoration and verified paid identity: first release remains
  Free, with Coming soon purchase controls. Presentation and Optimized MCP
  retain their entitlement gates even where implementation exists.

Suggested sequence: repair local-folder refresh and cloud metadata identity;
add encrypted-backup preview unlocking and native file-drop confirmation;
finish folder/root ordering and Google Drive; complete AI/BYOK/MCP execution;
then localization and distribution. Do not open the paid gates as part of this.

Rechecked on 2026-11-30: Domain 222, Storage 219 and Canvas 205 tests passed
(646 total, one additional Storage test skipped); 92 JavaScript tests passed.
An isolated x64 Debug build completed with zero warnings/errors. Native
diagnostics passed all nine Settings categories and related synthetic flows
at 800/360 DIP in light/dark themes; the diagnostic never took focus.
No production code was changed for this audit, and the running Debug app was
not replaced. These checks do not establish real OAuth/service acceptance,
Windows Hello authentication, Mac runtime encrypted-file interoperability,
multi-monitor/DPI interaction, physical printing or installed-package behavior.

## Implementation update — 2026-11-15

Items 1–8 below have now been implemented against the cited macOS sources.
This records behavior and automated verification, not manual acceptance on two
operating systems. Item 9 remains partial; original resources and newer `dev`
reference source are now available, with executor/routing alignment ongoing.

| # | Current result | Verification |
| --- | --- | --- |
| 1 | Windows session-lock/disconnect notifications and 10 minutes of app inactivity revoke unlocked access. Sensitive drawing/AI surfaces and Viewer are covered immediately; encrypted pending saves complete before keys/core plaintext are cleared. Unlock requires fresh authentication. | Monotonic idle policy, revoked reads with encrypted pending writes, and the production native WTS callback exercised with synthetic notifications. Real lock/Hello acceptance remains manual. |
| 2 | Archive defaults to skipping locked drawings; explicit inclusion obtains a recovery key or Hello authentication and exports decrypted drawing data. Originals remain encrypted. Destination picker still opens directly, as requested. | Skip, include, invalid key, usable output, original preservation and progress tests. Interactive picker/Hello remains manual. |
| 3 | Archive maps each managed file/group component to its catalog display name, preserves empty groups and rejects unsafe/colliding output paths. | Logical-name and nested archive tests. |
| 4 | Live annotation has a movable capture border and eight resize handles. Existing marks stay visible; full/area switching retains the selection and undo history. Outside content is masked rather than clipped from the drawing. | Geometry tests for every handle, clamps/minimum dimensions, and actual native hit targets/layout in light/dark wide/narrow fixtures. Real multi-monitor/DPI gestures remain manual. |
| 5 | Manual/automatic backups include linked local folders and non-drawing files in distinct source namespaces. Restore preserves originals; unlinked sources restore into My Files. Retention keeps all recent backups, then monthly/yearly representatives. | Source collision, linked bytes, fallback restore, corruption and dated retention tests. Reparse/offline files are deliberately skipped; live hydrated cloud-folder behavior is not accepted. |
| 6 | A separate app-wide Viewer process follows the most recently active editor and survives that editor closing. Compact/expanded native controls offer the five macOS quick colors plus custom color. Core draws the pointer/laser. | Real named-pipe peers, source/fallback/readiness tests, native controls and actual source/audience WebViews changing between two scenes through the production relay. Interactive monitor placement remains manual. |
| 7 | My Files uses app Trash. Restore retains catalog UUIDs, parent relationships, order, history and speaker notes. Permanent deletion removes only the discarded item's unreferenced snapshots. Linked external deletion retains Windows Recycle Bin behavior. | Restart, occupied destination, real history/notes, interrupted restore and selective purge tests. Native Trash commands checked at narrow widths. |
| 8 | Durable cloud conflicts pause writes to that drawing. The native sheet compares local/cloud versions, explicitly selects one and revalidates both before conditional replacement. Cancellation leaves the conflict pending. Choosing a deletion retires the active editor/autosave identity. | Restart, stale local/remote rejection, both choices, invalid selected content, deletion/no-resurrection tests, native comparison layout. Live provider/UI acceptance remains manual. |
| 9 | Added the macOS-pinned `web_search` contract. The owner's 30-file supplement is verified; four AI schemas, drawing description and four MCP assets are imported verbatim, hash-checked and copied into native builds. `read_file` now uses Apple's default/capped pagination, filters and simplified resource/element output. Seven navigation actions invoke the same core helpers as Apple, through a validated native bridge. | Source-resource loading does not activate incomplete native handlers. Real WebView camera mutation/restore and Viewer regression passed. The newer `origin/dev` reference was fetched to `1f3169a` (build 120). Remaining work includes math/function options, drawing approval/dry-run and proposal semantics, the rest of the native tool contracts, and Scheme/BYOK routing. Exact tool execution/routing parity is **not complete**. See [private dependencies](PRIVATE-SERVICES.md#canonical-ai-and-optimized-mcp-contracts). |

Current automated evidence: **603 .NET tests** (Domain 206, Storage 193,
Canvas 204) and **90 JavaScript tests** passed. Native diagnostics and current
build results are recorded in [Windows validation](WINDOWS-VALIDATION.md).
No real user documents, desktop capture, clipboard or account are used by these
synthetic checks. These are not pixel-comparison or live-service sign-offs.

## Original audit — 2026-11-14 (historical baseline)

This review corrects earlier delivery statements. Working UI, a compiled build,
or a passing test does not establish macOS parity. The current tree has concrete
behavioral differences; it is **not fully aligned**.

Reference: the macOS source in this checkout (HEAD `3678717`, plus the current
working tree). The Viewer core contract was also checked directly against
[`localViewer.ts`](https://github.com/chocoford/excalidraw/blob/ExcalidrawZ-core/excalidraw-app/excalidrawZ/localViewer.ts)
and `packages/excalidraw/laserTrails.ts` in `ExcalidrawZ-core`. This is a source and
automated behavior review, not visual acceptance on two operating systems.

## Viewer corrections completed in this round

- Removed the 250 ms full-snapshot polling timer. Changes now originate from
  core `onIncrement`, `onChange`, and `onScrollChange` events, coalesced on
  animation frames. Versioned element/resource increments and acknowledgements
  bound outstanding work; there is no fixed 4 fps refresh cap.
- Removed the custom SVG cursor and laser overlay. The Viewer now supplies a
  collaborator to Excalidraw, including pointer coordinates, button state,
  pointer/laser tool and `laserColor`. Excalidraw draws the feedback itself,
  using the same contract as macOS `applyPointerAppearance()`.
- Wait for core readiness and the first painted snapshot. Show waiting or
  connecting state instead of leaving the last drawing visible on Home or while
  another file loads. Retry restarts the session and requests a fresh snapshot.
- Keep pointer/camera messages current, reject stale sessions/contexts, preserve
  an independently held audience camera, and isolate image-resource identities
  across files. Incremental scene updates do not each wait for a two-frame
  first-paint barrier.

Implementation: [native source binding](../src/ExcalidrawZ.App/MainWindow.Viewer.cs),
[audience window](../src/ExcalidrawZ.App/CanvasViewerWindow.cs),
[core bridge](../src/ExcalidrawZ.Canvas/Hosting/canvas-viewer.js).
The remaining Viewer differences below still prevent a blanket parity claim.

## Differences confirmed in the original audit

Priorities describe the recommended repair order. They are not additional
permission or release gates.

| # | Priority | macOS behavior | Current Windows behavior and consequence | Source evidence |
| --- | --- | --- | --- | --- |
| 1 | P1 | Relock unlocked content on screen/session lock and after 10 minutes without app activity. | Only explicit/manual relock paths are connected. Unlock caches have no inactivity timeout or Windows session-lock hook. An unlocked drawing/conversation stays unlocked in the running app. | Mac: [system hooks](../../ExcalidrawZ/Store/LockedContentAutoRelockModifier.swift), [idle session policy](../../ExcalidrawZ/Store/LockedContentStateStore.swift), `idleRelockDelay` / `scheduleIdleRelock`. Windows: [manual relock](../src/ExcalidrawZ.App/MainWindow.Security.cs), [drawing cache](../src/ExcalidrawZ.Storage/Documents/ProtectedDocumentStore.cs), [conversation cache](../src/ExcalidrawZ.Storage/AI/AiConversationStore.cs). |
| 2 | P1 | Archive can explicitly include locked drawings, acquire the recovery/unlock key, decrypt and export usable drawing data. | Archive parses every source as plain drawing JSON. EDZENC sources fall into the failed-file list; there is no include/unlock path. Partial archive output must not be described as support for locked files. | Mac: [Archive options](../../ExcalidrawZ/Share/ArchiveFilesView.swift), [`archivedFileData`](../../ExcalidrawZ/Utils/ArchiveFilesModifier.swift). Windows: [`LibraryArchiveExporter.ExportAsync`](../src/ExcalidrawZ.Storage/Documents/LibraryArchiveExporter.cs), [export entry](../src/ExcalidrawZ.App/MainWindow.Export.cs). |
| 3 | P2 | Archive folder/file names come from the managed library's logical names. | Archive uses physical paths. Renaming Default is metadata-only, so its archive folder still uses the physical name rather than the name shown in the sidebar. | Mac: [`archiveAllCloudFilesWithErrorCollection`](../../ExcalidrawZ/Utils/ArchiveFilesModifier.swift). Windows: [`RenameDefaultGroupAsync`](../src/ExcalidrawZ.App/MainWindow.GroupNames.cs), [`Path.GetRelativePath` export](../src/ExcalidrawZ.Storage/Documents/LibraryArchiveExporter.cs). |
| 4 | P2 | The annotation area remains editable on the live annotation surface: drag its border or any of eight resize handles, with existing marks visible. | Area selection opens a separate screenshot picker and completes on pointer release. The returned outline is not hit-testable; changing the area requires reopening that picker. Area capture/save exists, but this interaction is not equivalent. | Mac: [capture region gestures/handles](../../ExcalidrawZ/ExcalidrawView/ScreenAnnotation/ScreenAnnotationCaptureRegionView.swift). Windows: [one-shot picker](../src/ExcalidrawZ.App/ScreenRegionPickerWindow.cs), [`UpdateAnnotationRegion` / `ChooseAnnotationAreaAsync`](../src/ExcalidrawZ.App/AuxiliaryCanvasWindow.Annotation.cs). |
| 5 | P2 | Backups include managed files and linked local folders, and apply a dated retention policy. | Both manual and automatic backup stores receive only `libraryRootPath` and enumerate its `.excalidraw` files. Linked local folders are not backed up; Mac retention tiers are not implemented. Snapshot hashes/restore/presentation support do not close this scope gap. | Mac: [`backupFiles` / `backupLocalFolders` / retention](../../ExcalidrawZ/Utils/Utils.swift). Windows: [backup store](../src/ExcalidrawZ.Storage/Documents/LibraryBackupStore.cs), [automatic backups](../src/ExcalidrawZ.App/MainWindow.Backups.cs), [manual store construction](../src/ExcalidrawZ.App/Views/LibraryManagementView.cs). |
| 6 | P2 | One app-wide Viewer follows the most recently active editor. Its controls can collapse and offer five quick pointer colors. | Viewer is owned by one `MainWindow`; activating another document window does not rebind it, and closing the owner closes it. Controls remain a fixed row and a general ColorPicker. The native bridge also remains different from the Mac local-WebSocket transport. The cursor and refresh fixes above do not resolve these lifecycle/control differences. | Mac: [`ViewerMirrorController`](../../ExcalidrawZ/ExcalidrawView/Viewer/ViewerMirrorController.swift), [editor controls](../../ExcalidrawZ/ExcalidrawView/Viewer/ViewerEditorControls.swift). Windows: [per-window fields/binding](../src/ExcalidrawZ.App/MainWindow.Viewer.cs), [owner close](../src/ExcalidrawZ.App/MainWindow.xaml.cs), [controls](../src/ExcalidrawZ.App/MainWindow.xaml). |
| 7 | P2 | Managed files move into app Trash and can be recovered with their managed relationships. | Windows uses the OS Recycle Bin and immediately removes the separate history, presentation settings and catalog identity. Restoring the physical drawing from Recycle Bin does not restore that metadata. OS-native deletion UI alone is not equivalent recovery behavior. | Mac: [`inTrash` / `recoverFile`](../../ExcalidrawZ/Sidebar/components/FileContextMenu.swift). Windows: [`DeleteDocumentAsync` / `DeleteGroupAsync`](../src/ExcalidrawZ.App/MainWindow.Library.cs), [history deletion](../src/ExcalidrawZ.Storage/Documents/FileHistoryStore.cs), [presentation deletion](../src/ExcalidrawZ.Storage/Presentation/PresentationConfigurationStore.cs). |
| 8 | P2 | A cloud conflict presents local/remote previews and lets the user choose a version to keep. | Sync preserves separate conflict copies and reports a status, but has no equivalent compare-and-resolve sheet. Preserving both copies is implemented; completing the resolution flow is not. | Mac: [conflict selection and `resolveConflict`](../../ExcalidrawZ/ExcalidrawView/CloudStorageConflictResolutionSheetView.swift). Windows: [`ConflictPath` branches](../src/ExcalidrawZ.Storage/Cloud/CloudWorkspaceSynchronizer.cs), [status](../src/ExcalidrawZ.Storage/Cloud/CloudSyncProgress.cs). |
| 9 | P3 / before AI activation | AI registers its native tool set, including web search, with detailed tool contracts. | The native catalog has no `web_search` and constructs simplified schemas locally. Windows identity is still unconfigured, and exact private Optimized MCP schemas are unavailable. Native implementation/testing must not be reported as end-to-end AI/MCP contract parity. | Mac: [`WebSearchTool(client: .shared)` in the tool registry](../../ExcalidrawZ/ExcalidrawZApp.swift). Windows: [catalog](../src/ExcalidrawZ.Storage/AI/AiToolCatalog.cs), [private integration boundary](PRIVATE-SERVICES.md). |

## Other paths checked, without blanket sign-off

| Area | What source comparison supports | Remaining acceptance boundary |
| --- | --- | --- |
| Annotation toolbar/HUD/freeze/save | Native two-row toolbar, numeric tool order, selection property contexts/order, selection-relative panel positioning, hide-while-interacting, freeze/resume, destination formats and insertion preparation are present. Core insertion and encrypted-target diagnostics pass. | Editable capture area remains different (item 4). Multi-monitor/DPI, small selections, clipboard contention and the actual Windows appearance still need manual acceptance. |
| External opening / sidebar | Drawing/library/image/invitation routes exist. Linked drawings reuse their original folder; other drawings use Temporary. Native isolated checks confirm active row, ancestor expansion, reveal without navigation and independent windows. | Explorer association choice, installed-package activation and interactive picker acceptance remain manual. |
| Mermaid / PDF / math insertion | Both PDF modes and layout controls exist; Mermaid has source/preview/paste and native insertion; math has formula/function workspaces and delayed preview. Windows uses top-right close controls as requested. | Native rendering/keyboard/resize behavior still needs visual acceptance. Windows imposes explicit PDF byte/page/tile limits; those are Windows constraints, not inherited macOS behavior. AI generation is not live-accepted. |
| History / presentation | History preview/delete/restore exists, with pre/post-restore safety. Presentation has ordered frame IDs, hidden pages, notes, and the same none/fade/slide/zoom metadata. | This verifies these paths, not every Mac playback/transition/UI case. Paid access remains gated in the Free release. |
| Entitlements / paywall | Free room registration/connection limits and paid Presentation/Optimized MCP checks exist. Purchase CTA remains Coming soon. | Live subscription verification is intentionally deferred, not implemented parity. Cross-window/global admission should be included in final multi-window acceptance. |
| Linked storage | Native OAuth callbacks, offline cache, conditional writes and visible transfer/error states exist. | Conflict resolution is incomplete (item 8); live provider/account acceptance is separate from controlled transport tests. |

At the earlier audit, the Mac add-location menu filtered Google Drive out in
[`availableProviderDescriptors`](../../ExcalidrawZ/Sidebar/LinkedStorageAddMenu.swift).
Windows now exposes Google Drive directly in Linked Storage as requested.

## Intentional scope and platform adaptations

- My Files cross-device synchronization/migration remains deferred by the user;
  only the Coming soon provider sheet is in scope.
- First Windows release remains Free. Purchases and verified paid identity are
  deferred; the paywall can open with a Coming soon purchase action.
- Native Windows title/menu bars, top-right close buttons, Windows Hello and
  Windows system pickers are intentional. They do not excuse missing behaviors
  such as metadata recovery or auto relocking.
- Archive must continue opening the save destination picker directly, as the
  user requested. Adding the omitted locked-file behavior must preserve that
  interaction; absence of the Mac intermediate sheet is not itself a defect.

## Evidence from this round

- Original x64 Debug build: passed with zero warnings/errors; validated bundles.
- Domain 204 + Storage 177 + Canvas 204 = **585 .NET tests passed**.
- Viewer + insert/bridge suites: **90 JavaScript tests passed**. Viewer tests
  exercise the core collaborator contract, RAF increments, acknowledgement
  coalescing, reset/undo, images, camera holding and stale-session rejection.
- Offscreen native checks passed with `viewerMirrorVerified: true`,
  `annotationInsertionAndImageImportsVerified: true`, and
  `foregroundUnchanged: true`. These checks use synthetic fixtures and do not
  activate the developer's app, capture their screen or change their documents.
- Pointer contract verification does not substitute for a pixel comparison on
  both operating systems. Interactive and live-service items remain unaccepted.

Recommended follow-up order: session/idle relock; Archive locked-file/logical-name
handling; backup scope/retention and recoverable managed metadata; annotation
area editing; app-wide Viewer and its controls; cloud conflict resolution;
AI/MCP contracts before enabling those services. This document records review
findings; those follow-up fixes have not been silently marked complete.
