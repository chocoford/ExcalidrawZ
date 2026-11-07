# ExcalidrawZ for Windows

This directory contains the native Windows implementation of ExcalidrawZ.

The Windows app is a new client, not a port of the existing Swift code. It may
use the Apple app as a behavioral reference, but Windows UI, persistence,
platform integration, and application lifecycle code are implemented
independently in C#.

## Status

The first native shell is running. It now contains a Fluent WinUI shell using
NavigationView, Mica, a Windows title bar, and native Home and FileHome
surfaces modeled on the Apple app. It also contains the
App/Domain/Storage/Canvas boundaries, a versioned bridge, an atomic file
writer, and contract tests. A document opens the canvas only after the user
selects or creates it. The canvas uses the project's `ExcalidrawZ-core` bundle
and ordinary drawings are served by the app from loopback. Collaboration uses
the separately configured cloud page, matching the Apple client.

The App project is temporarily configured for unpackaged launch so its source
can be prepared without generating binary MSIX assets on macOS. Moving it onto
the official packaged WinUI template remains a required first-milestone task and
is tracked in `WINDOWS-VALIDATION.md`.

## Prototype Build

On Windows, install the .NET 10 SDK and the Visual Studio Windows application
development workload. Build the shared canvas first, then run the app:

```powershell
cd Windows
.\scripts\Build-Canvas.ps1
dotnet restore ExcalidrawZ.Windows.sln
dotnet test ExcalidrawZ.Windows.sln
dotnet run --project src/ExcalidrawZ.App/ExcalidrawZ.App.csproj -p:Platform=x64
```

`Build-Canvas.ps1` synchronizes the same prebuilt bundle used by macOS from
`ExcalidrawZ/Resources/excalidraw-latest`. The copied bundle is packaged with
the Windows app and hosted at `127.0.0.1:8486` in Debug (`8487` in Release),
matching the Apple client's local-host architecture. Windows does not keep a
second checkout of `excalidraw-core`. Each build mirrors the complete bundle
into `CanvasContent` and validates the JavaScript and CSS entry assets, so
incremental builds cannot mix files from different Excalidraw versions.

Use `-p:Platform=ARM64` for the ARM64 target.

### Window menu and toolbar

The window has one top row: Back and the application menus on the left, drawing
tools in the remaining middle area, and native caption buttons on the right.
The top row omits filenames; the taskbar window title retains the current file.
A dedicated blank area remains
available for dragging the window. Menu commands reuse the existing document,
editing and view flows. The menu contains only File, Edit, View and Help. File
retains basic new/open/recent/save/close/exit commands; Edit retains undo/redo and
selection actions; View retains actual size and fit drawing. Insertion, export,
inspector tabs, folder management, settings and collaboration navigation use their
existing toolbar, sidebar or contextual entry points instead of menu duplicates.
Canvas editing and view actions use the shared core helpers;
Ctrl+N/O/S/W inside the WebView request native file actions rather than browser
file commands. Commands that require a drawing remain disabled while it loads.

Manually verify Alt access keys, both menu and canvas keyboard actions, window
dragging and caption buttons, and resizing at 100%, 150% and 200% display scaling.
The menu scrolls horizontally at narrow widths while reserving caption-button
space and the compact active-tool picker. Verify that Back, every visible drawing
tool, overflow and insert menus remain clickable without dragging the window.
Opening either sidebar must leave the top toolbar in place. Confirm that opening
a file cannot send an edit to the preceding drawing, and that navigation between
Home, files, settings and rooms updates the header's interactive regions.

### Private collaboration configuration

Copy `src/ExcalidrawZ.App/Config/Secrets.example.json` to `Secrets.json` in the
same folder and set `COLLAB_URL` to the deployment's HTTPS collaboration page.
The private file is ignored by Git and copied to `Config/Secrets.json` in the
application output/publish directory. Release builds must provide it separately;
keep the actual address out of source files, tests, and committed configuration.
Missing configuration leaves ordinary local drawings available and reports an
error when entering collaboration, without falling back to a local room page.

### Subscription access

The first Windows release is Free-only. Settings and gated features can
open the plan sheet, but its purchase button remains disabled and reads
"Coming soon" for every plan and billing period. Buying, restoring and validating
subscriptions are not integrated. The entitlement source remains Free in Release
and Debug; local preferences and configuration cannot grant paid access.

Free permits one saved collaboration room and one connected room. Reaching a
limit opens the plan sheet. Remove a saved room to add another, or disconnect the
current room to connect a different existing room without exceeding the limit.
Reopening a retained room consumes no additional slot. Existing room records
above the limit remain available and are never removed automatically.

Presentation remains gated in this release. Its inspector introduces the feature
with the centered macOS welcome layout, stacked-slide icon and subtle gradient.
"Unlock Presentation" opens the plan sheet; presentation requests and playback entry also enforce
access. AI/MCP are unavailable. PDF export,
libraries, local drawings and file history retain their existing access.
The AI Chat inspector uses the macOS welcome layout and four capability cards,
with a disabled "Coming soon" button and no normal inspector header or redundant
availability caption. Welcome states omit inspector headers; content inspectors
retain them. It does not enable AI, submit prompts or
create conversations. Check that its full content can scroll in a narrow or short
inspector, and that light, dark and high-contrast colors remain readable.

My Files file, group and library-root menus omit File Explorer reveal actions.
Files and folders in linked local storage retain their existing reveal commands.

The self-rendered plan sheet follows the macOS feature showcase, Starter/Pro/Max
cards, monthly/yearly comparison and Max 3x/10x selector, with its close button at
the upper right. Reference USD prices come from the macOS source catalog, not a
Windows storefront quote. Selecting a plan does not change a user's entitlement;
paid access requires a purchase channel and verified entitlement provider.

Manual validation: open plans from Settings, a second-room attempt and the
Presentation inspector. Change plans, billing periods and Max variants: purchase
must always remain disabled with "Coming soon", and Free restrictions must remain
after closing the sheet. Verify prices, annual totals and feature comparisons;
check Escape, the upper-right close button, both themes and narrow windows.
Reenter retained rooms, disconnect before opening a different saved room, and
remove a saved room before adding another. Restore several room records and
confirm none are deleted. Presentation must never request slides or start playback.

## Product Direction

The Windows app should preserve the main ExcalidrawZ product model:

- a native desktop shell around the Excalidraw canvas;
- My Files, groups, recent files, and file history;
- direct access to local files and linked folders;
- linked cloud storage providers;
- collaboration, presentations, AI, and MCP integration;
- Windows-native keyboard, mouse, drag-and-drop, windowing, and file handling.

The goal is not strict source-level parity with the Apple client. Features
should follow Windows conventions while preserving compatible document formats
and user-visible behavior.

## Technical Baseline

- **Language:** C# on the current .NET LTS release
- **UI:** WinUI 3 with the Windows App SDK
- **Canvas host:** Microsoft Edge WebView2 using the Evergreen Runtime
- **Application pattern:** MVVM with `CommunityToolkit.Mvvm`
- **Metadata database:** SQLite through Entity Framework Core
- **Document storage:** regular files, separate from the metadata database
- **Packaging:** MSIX, suitable for Microsoft Store and signed direct installs
- **Initial target:** Windows 11 on x64 and ARM64

WinUI 3 is the native UI layer. WebView2 is used only for the Excalidraw canvas
and other web content that is already part of the Excalidraw runtime. The app
shell, sidebar, settings, dialogs, menus, file management, and system
integrations should remain native WinUI.

## Repository Layout

The intended solution structure is:

```text
Windows/
  ExcalidrawZ.Windows.sln
  src/
    ExcalidrawZ.App/          WinUI views, app lifecycle, and composition
    ExcalidrawZ.Domain/       Documents, groups, history, and domain services
    ExcalidrawZ.Storage/      SQLite, filesystem, credentials, and providers
    ExcalidrawZ.Canvas/       WebView2 host and native/JavaScript bridge
  tests/
    ExcalidrawZ.Domain.Tests/
    ExcalidrawZ.Storage.Tests/
    ExcalidrawZ.Canvas.Tests/
```

Keep the project split small while the first prototype is being validated.
Additional projects should only be introduced when a real ownership or testing
boundary requires them.

## Shared Assets and Contracts

The Windows and Apple clients do not share native application code. They may
share or consume the following platform-neutral artifacts:

- the Excalidraw web bundle;
- `.excalidraw` document compatibility rules;
- native/JavaScript bridge schemas;
- cloud service API contracts;
- MCP tool schemas and prompts;
- localization source strings, visual assets, and test fixtures;
- server-side collaboration, AI, and OAuth services.

Shared artifacts should eventually live under a repository-level `Shared/`
directory. Do not move existing Apple resources until the Windows prototype
establishes an actual shared build requirement.

## Canvas Bridge

The WebView2 bridge replaces the Apple client's `WKWebView` host. Communication
must use versioned, structured JSON messages:

- JavaScript to native: `WebMessageReceived`
- native to JavaScript: `PostWebMessageAsJson`

The host must validate the message version, event name, payload, and source
origin. External navigation and unintended `file:` navigation should be blocked
at `NavigationStarting` unless explicitly handled by the application.

Avoid building a second ad hoc bridge around `ExecuteScriptAsync`. Script
execution may be used for bootstrap compatibility, but application commands and
events should use the structured message channel.

## My Files and Persistence

My Files remains a core Windows feature. Only its Apple-specific implementation
is replaced.

SQLite stores structured metadata such as:

- groups and document records;
- recent-item state and sorting;
- checkpoint indexes;
- linked-storage accounts and locations;
- presentation metadata;
- AI conversation metadata.

Large or user-recoverable content stays in the filesystem:

```text
ExcalidrawZ/
  workspace.db
  documents/<document-id>.excalidraw
  media/<media-id>
  checkpoints/<document-id>/<checkpoint-id>.excalidraw
  covers/<document-id>.webp
```

Document writes must be atomic. Storage code should use temporary-file writes,
flush the completed content, and then replace the destination. File history and
external-change handling must be designed before autosave is enabled broadly.

Database migrations must be explicit, versioned, and covered by migration
tests. Document contents and media should not be stored as large SQLite blobs by
default.

## Linked Storage

The provider layer should not depend on WinUI views. Define provider-neutral
operations for browsing, downloading, uploading, moving, deleting, refreshing,
and conflict reporting.

Expected providers include:

- local linked folders;
- OneDrive;
- Dropbox;
- WebDAV.

iCloud is not a first-class Windows backend. If iCloud for Windows exposes an
iCloud Drive directory, users may link that directory as a normal local folder.
The Apple client's private CloudKit-backed My Files database is not part of the
initial Windows scope.

OAuth refresh tokens and other secrets must be stored with Windows credential
protection rather than in SQLite or plain configuration files.

## First Milestone

The first milestone is a technical prototype, not a feature-complete app. It
should prove that the selected stack works before the persistence model and full
UI are built.

1. Create a packaged WinUI 3 application.
2. Load the bundled Excalidraw runtime in WebView2.
3. Establish a versioned JSON bridge in both directions.
4. Open one `.excalidraw` file from the Windows file picker.
5. Edit and atomically save that file.
6. Validate Chinese and English IME input.
7. Validate mouse, pen, keyboard shortcuts, clipboard, and drag-and-drop.
8. Measure startup time, idle memory, large-file loading, and WebView recovery.
9. Add bridge contract tests using fixed request and response fixtures.

Do not begin the full My Files implementation until this milestone is stable.

## Initial Non-Goals

The technical prototype does not need:

- CloudKit or transparent Apple My Files synchronization;
- complete feature parity with macOS and iPadOS;
- screen annotation;
- Store entitlement sharing with Apple purchases;
- every cloud provider;
- Android abstractions or a cross-platform UI framework.

These exclusions keep the first iteration focused on the risks unique to the
Windows client: WebView2 integration, native input, file correctness, and the
application architecture.

## Engineering Principles

- Prefer Windows-native controls and system behavior outside the canvas.
- Keep domain and persistence logic independent from WinUI views.
- Treat the bridge as a public, versioned contract.
- Keep user drawings recoverable without requiring the database to be healthy.
- Use structured parsers and serializers rather than manipulating JSON strings.
- Add abstractions only when they represent a real platform or ownership
  boundary.
- Preserve `.excalidraw` compatibility and avoid private format extensions unless
  they are optional and documented.

## References

- [WinUI 3](https://learn.microsoft.com/windows/apps/winui/winui3/)
- [Windows App SDK](https://learn.microsoft.com/windows/apps/windows-app-sdk/)
- [WebView2 in WinUI 3](https://learn.microsoft.com/windows/apps/develop/ui/controls/webview2)
- [MVVM Toolkit](https://learn.microsoft.com/dotnet/communitytoolkit/mvvm/)
- [SQLite in Windows apps](https://learn.microsoft.com/windows/apps/develop/data-access/sqlite-data-access)
- [MSIX packaging and publishing](https://learn.microsoft.com/windows/apps/package-and-deploy/publish-first-app)
