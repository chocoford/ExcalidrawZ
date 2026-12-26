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

Development uses unpackaged launch. Follow [Windows releases](#windows-releases)
to generate GitHub installers or Microsoft Store packages.

## Debug in Visual Studio

On Windows, install the .NET 10 SDK and the Visual Studio Windows application
development workload. With a .NET 10 or later host, the solution can also use
a compatible SDK installed in `Windows/.build/dotnet`. Prepare the shared
canvas from the repository root:

```powershell
.\Windows\scripts\Build-Canvas.ps1
```

Open `Windows/ExcalidrawZ.Windows.sln`, set `ExcalidrawZ.App` as the startup
project, select `Debug` and `x64` or `ARM64`, then press F5.

`Build-Canvas.ps1` synchronizes the same prebuilt bundle used by macOS from
`ExcalidrawZ/Resources/excalidraw-latest`. The copied bundle is packaged with
the Windows app and hosted at `127.0.0.1:8486` in Debug (`8487` in Release),
matching the Apple client's local-host architecture. Windows does not keep a
second checkout of `excalidraw-core`. Each build mirrors the complete bundle
into `CanvasContent` and validates the JavaScript and CSS entry assets, so
incremental builds cannot mix files from different Excalidraw versions.

Large PNG export uses the native tiled PNG support in the shared canvas bundle.
If the shared resources are missing, extract
`ExcalidrawZ.app/Contents/Resources/excalidraw-latest` from a [macOS release](https://github.com/chocoford/ExcalidrawZ/releases)
that includes large PNG export (3.1.2 or later)
and place it in the shared resource directory. The same directory can be
passed directly to `Build-Canvas.ps1 -SourcePath`.

### Window menu and toolbar

The window has one top row: Back and the application menus on the left, drawing
tools in the remaining middle area, and native caption buttons on the right.
The top row omits filenames; the taskbar window title retains the current file.
A dedicated blank area remains
available for dragging the window. Menu commands reuse the existing document,
editing and view flows. File contains new, open, recent files, save, print, close
and exit. Edit contains undo, redo and selection actions. View opens Canvas
Viewer and changes the zoom. Tools starts screen or region annotation. Insertion, export,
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
access. PDF export, libraries, local drawings and file history retain their
existing access.
The AI Chat inspector uses the macOS welcome layout and four capability cards,
with a disabled "Coming soon" button when its service or tool contracts are
unavailable. Welcome states omit inspector headers. Basic MCP has separate
setup in AI settings, and Optimized MCP remains entitlement-gated. See
[private service configuration](docs/PRIVATE-SERVICES.md) for the service requirements.
Check that the inspector scrolls at narrow widths or short heights and remains
readable in light, dark and high-contrast themes.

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
- **Metadata database:** SQLite through `Microsoft.Data.Sqlite`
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
  ExcalidrawZRelease.cmd
  docs/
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

The [localization guide](docs/LOCALIZATION.md) and [private service setup](docs/PRIVATE-SERVICES.md)
cover configuration. The [feature parity plan](docs/FEATURE-PARITY.md),
[parity review](docs/PARITY-REVIEW.md), [Settings parity review](docs/SETTINGS-PARITY.md)
and [validation checklist](docs/WINDOWS-VALIDATION.md) track implementation and verification.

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

My Files uses `LibraryCatalog`, a versioned SQLite catalog, for document/group
UUIDs, parent relationships, names, the default-group role, custom ranks,
checkpoint indexes and presentation metadata. Home and the sidebar query its
cached identity/parent index. Renamed records retain their view-model objects
and covers. Drawing bytes and immutable history snapshots stay outside SQLite.

On first launch the catalog imports existing paths, the default-group alias and
custom ranks. The history and presentation stores then import their validated
legacy My Files entries once, by UUID. Linked-storage entries and room settings
retain their existing JSON adapters; preferences, credentials, accounts and AI
conversations are not part of this local-library migration. Cross-device My Files
sync remains deferred.

Large or user-recoverable content stays in the filesystem:

```text
ExcalidrawZ/
  library/catalog.sqlite3
  library/catalog.sqlite3.initialized
  documents/<existing-group-path>/<drawing-name>.excalidraw
  history/snapshots/<content-id>.excalidraw
```

Release uses `%LOCALAPPDATA%\ExcalidrawZ`. Debug starts with a separate profile in
`%LOCALAPPDATA%\ExcalidrawZ.Dev`, including its own settings, cloud connections
and saved credentials. Migration does not move, rewrite or decrypt drawings.
Managed moves are journaled before filesystem changes and recovered on startup;
directory moves preserve descendant IDs. Copies/imports
receive fresh IDs, and deleted IDs cannot be inherited by path reuse. The default
group's physical `documents/default` destination remains fixed when renamed.
A corrupt, unsupported or unexpectedly missing catalog is reported rather than
silently rebuilt. Keep the catalog with the drawing files when manually backing
up the whole app; the existing library backup UI still restores individual
drawings as independent copies, including their presentation settings.

Document writes must be atomic. Storage code should use temporary-file writes,
flush the completed content, and then replace the destination. File history and
external-change handling must be designed before autosave is enabled broadly.

Database migrations must be explicit, versioned, and covered by migration
tests. Document contents and media should not be stored as large SQLite blobs by
default.

## External drawings

Direct `.excalidraw` launches retain the existing independent-window lifecycle;
file activations delivered to a running window use that window's opening queue.
Files outside My Files and linked roots appear in the
session-only Temporary group and remain at their original locations. Save edits
the source in place; Close removes the session entry; Save to My Files imports a
copy. Drawings already inside a managed/linked folder keep that folder identity.
An explicit open queue waits for the canvas bridge. Canvas startup waits for a
ready acknowledgement, shows a loading indicator for uncached files and reports
errors visibly. If an older process owns the preferred loopback port, the new
host serves its own installed assets from an available port.

Unpackaged Release builds register `.excalidraw` per user on launch, with the stable
`ExcalidrawZ.Drawing` ProgID, a quoted open command and the macOS document mark as
a 10-resolution Windows ICO. Explorer's existing manual-executable alias gets
the same document icon. Registration is idempotent, updates Explorer's cache
when changed, and preserves an existing default/UserChoice. A previously
unassigned extension gets the new document type. Packaged builds use manifest
registration. Debug opens files passed from the IDE, the app, or the command line.
Launching Release refreshes ExcalidrawZ associations left by older Debug builds.

In File Explorer, enable the Preview pane with **Alt+P** and select an
`.excalidraw` file. The preview fits the drawing to the pane and follows the
canvas theme, then the app theme, then the Windows theme. Locked drawings show
a lock without requesting credentials. The preview runs in a separate process
and reads the stream supplied by Explorer.

To register the standard Release build without opening a window, or verify the
registration logic with a Debug build:

```powershell
.\Windows\scripts\Register-FileAssociations.ps1
.\Windows\scripts\Register-FileAssociations.ps1 -Verify
```

`-Verify` checks native icon loading, quoting, idempotence and uninstall ownership
inside a disposable private registry subtree. `-Unregister` removes only entries
still owned by the selected executable, preserving user choices. Rebuild the
shared document/package assets with `scripts/Build-FileTypeAssets.ps1`.

## Windows releases

Double-click [ExcalidrawZRelease.cmd](ExcalidrawZRelease.cmd) in the `Windows`
folder. Choose GitHub, Microsoft Store or both, then set the version and **Build 号**
before clicking **开始打包**. The window uses build number 1 by default and remembers
the last successful selection. Both x64 and ARM64 are selected by default.
**打开产物目录** opens the selected version and build's `github` or `store` folder,
or their shared parent when building both. **浏览所有版本** opens the releases folder.

The version comes from `<Version>` in
`src/ExcalidrawZ.App/ExcalidrawZ.App.csproj`. In Visual Studio, edit the
`ExcalidrawZ.App` project file to change the project default. Editing the
version in the release window applies to the current build only.

Use `major.minor.patch` for releases. Increment the patch for a fix, the minor
for a backwards-compatible feature release, and the major for a breaking release.
GitHub preview builds can use a suffix such as `1.0.1-beta.1` and
`1.0.1-beta.2`. Store builds use three numeric sections and append `.0` to the
MSIX package version. The build number goes in the fourth section of the
executable's file version. Publish a higher release version to deliver an update
to existing installs.

The launcher runs `Release.ps1` in the background using PowerShell 7 from the
system or `Windows/.build/pwsh`. It uses the SDK pinned in `Windows/global.json`,
with `Windows/.build/dotnet` as a fallback. The same build is available for
automation from the repository root:

```powershell
pwsh -NoProfile -File Windows/scripts/Release.ps1
```

The script reads the project version by default. Use `-Version` to override it
and `-BuildNumber` to select the build (default 1). Version `1.0.1` with build 7
goes to `Windows/.build/releases/1.0.1.build-7` and gives the executable file version
`1.0.1.7`. Repeating the same version and build replaces the selected target's
files after packaging succeeds. Use `-OutputRoot`
to choose a different parent and `-Architecture x64` or `-Architecture ARM64`
for a single architecture.
Open **配置云盘…** in the release window to view or edit OneDrive, Dropbox, and
Google Drive. The home screen opens the default `src/ExcalidrawZ.App/Config/Release.json`.
The button on a packaging screen opens the selected configuration and saves
only its cloud fields. Google Drive's desktop client secret is masked by default.
The release window fills in the default path automatically, and the command line
loads the same file by default. Use the file picker or `-ReleaseConfig` to choose
another configuration. Clearing the field builds without hosted service settings.
Published settings come from the selected file. Development configuration stays
separate, and the default release config is ignored by Git.

### GitHub Releases

Attach the installers (`ExcalidrawZ-win-x64-Setup.exe` and
`ExcalidrawZ-win-arm64-Setup.exe`) and the `.nupkg` update packages from the
`github` output folder to the GitHub Release tagged `v<version>`, such as
`v1.0.0`. Keep the generated `releases.*.json` files in the local output folder
for the index publishing step.

GitHub setup requests administrator approval at launch and installs for all
users through the bundled Velopack MSI. The default is the system Program Files
folder. Use **Browse** to select a different location. The final page offers to
launch ExcalidrawZ and create a desktop shortcut for your Windows account.
To uninstall, go to **Settings → Apps → Installed apps → ExcalidrawZ → Uninstall**.
For unattended installation from an administrator session, run
`Setup.exe --silent --installto "D:\Program Files\ExcalidrawZ"`.

For a preview build, use a version such as `1.0.0-beta.1` and mark the GitHub
release as a prerelease. To generate incremental updates, pass the previous
published release's `github` folder (or a folder with its downloaded full
packages) to `-PreviousReleaseDirectory`:

```powershell
pwsh -NoProfile -File Windows/scripts/Release.ps1 -Version 1.0.1 -BuildNumber 7 -PreviousReleaseDirectory Windows/.build/releases/1.0.0.build-1/github
```

Velopack can sign the installer through its [signing settings](https://docs.velopack.io/packaging/signing).

After the GitHub Release is public, choose **发布 Windows 更新索引** in the
Windows release launcher. Enter the version, for example `1.0.1`. The launcher
uses tag `v1.0.1`, displays the most recently generated GitHub output for that
version under `Windows/.build/releases`, and displays the fixed
`WebPage/public` directory. The script downloads and verifies every package's
size and SHA-256 and checks that the stable installers are downloadable before
writing the indexes under `public/downloads/windows`. The website build uses
those stable indexes to redirect `/downloads/windows/x64` and
`/downloads/windows/arm64` to the current GitHub installers.
It commits only those indexes in the local `WebPage` repository. Push the
website's `main` branch to start the configured deployment.
If an asset is replaced under the same tag and filename, the live index still
expects the previous package's size and hash until the website is deployed.
The equivalent command is:

```powershell
pwsh -NoProfile -File Windows/scripts/Publish-UpdateIndex.ps1 -Version 1.0.1
```

The app reads `releases.<channel>.json` from the website's `/downloads/windows/`
directory. The website index points to the versioned `.nupkg` assets in
[GitHub Releases](https://github.com/chocoford/ExcalidrawZ/releases). The initial
empty indexes are valid feeds until the first matching release is published.
**Settings > General > Updates** offers background checks and **Restart to update**.
The sidebar shows a circled down arrow when a release is found. Clicking while
the background download is still active reveals its progress ring. Hover to see
the percentage. If the package is ready, clicking starts the update immediately.
A protected MSI installation asks for
administrator approval to stage the verified download on the installation drive.
The editor saves and closes after verification succeeds. Previews use their own
indexes, so testing an update requires two increasing prerelease versions.

### Microsoft Store

Use `-Target Store` for unsigned MSIX packages in the `store` folder. Use
`-Target Both` to produce MSIX and GitHub installers from the same build for
each architecture. Set the package identity from Partner Center for submission.

```powershell
pwsh -NoProfile -File Windows/scripts/Release.ps1 -Version 1.0.0 -Target Store `
    -StoreIdentityName '<Package/Identity/Name>' -StorePublisher '<Package/Identity/Publisher>' `
    -StorePublisherDisplayName '<Publisher display name>'
```

The MSIX uses the release version with a fourth section of `0` (for example,
`1.0.0.0`), as required for Store submission. The script generates native OAuth
protocol declarations from the supplied release config. Store installations use
Store updates. The [package identity and signing requirements](https://learn.microsoft.com/windows/apps/publish/store-readiness-checklist)
apply when submitting or sideloading.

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
