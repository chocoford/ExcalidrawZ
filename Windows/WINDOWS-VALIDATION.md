# Windows validation checklist

This file tracks checks that cannot be completed from the macOS development host.
Do not mark an item complete based only on static review.

## Toolchain and build

- [ ] Install the current .NET 10 SDK and Visual Studio Windows application development workload.
- [ ] Run `dotnet restore ExcalidrawZ.Windows.sln`.
- [ ] Run all tests with `dotnet test ExcalidrawZ.Windows.sln`.
- [ ] Build and launch `ExcalidrawZ.App` for x64.
- [ ] Build and launch `ExcalidrawZ.App` for ARM64.
- [ ] Replace the temporary unpackaged launch configuration with the official packaged WinUI template and MSIX assets.

## Canvas host and security

- [ ] Confirm the Evergreen WebView2 Runtime availability check and missing-runtime UX.
- [ ] Confirm `https://appassets.excalidrawz.local/` loads from packaged content.
- [ ] Confirm HTTP, external HTTPS, `file:`, popup, and redirect navigation cannot escape the trusted origin.
- [ ] Confirm malformed, wrong-version, wrong-direction, and wrong-origin bridge messages are rejected.
- [ ] Connect the bundled Excalidraw runtime in place of the bridge harness.

## File correctness

- [ ] Open a real `.excalidraw` file with the Windows picker.
- [ ] Edit and save over the existing file.
- [ ] Interrupt saving and verify the previous complete file remains recoverable.
- [ ] Verify behavior on local NTFS, OneDrive-backed folders, removable media, and network shares.
- [ ] Define external-change and save-conflict UX before enabling autosave.

## Native interaction and performance

- [ ] Validate English and Chinese IME composition.
- [ ] Validate mouse, precision touchpad, touch, and pen input.
- [ ] Validate keyboard shortcuts, clipboard, and drag-and-drop.
- [ ] Hold Space before dragging the canvas: pan without drawing/selecting, release Space and confirm the previous tool resumes. Check key repeat, release during a drag, and losing window focus; Space in text editing must still enter a space.
- [ ] Check slow diagonal two-finger panning on a local precision touchpad at 50%/100%/200% zoom, including very small movements. Compare with a remote Mac trackpad session separately: the host preserves fractional wheel deltas, but cannot recover precision already lost by remote input conversion.
- [ ] Check Escape cancels an active canvas operation once, without repeated bridge messages.
- [ ] Open/close each trailing inspector: the canvas's left edge stays fixed and its actual viewport width follows the panel edge continuously, without a target-width flash, translation, scaling or rebound. Trailing controls and the top toolbar use the same inset as the canvas.
- [ ] Rapidly reverse an inspector animation, switch inspector tabs mid-animation, resize the inspector, navigate away, and resize the window with the inspector open. Check clipping, focus return, drag/drop coordinates and the final viewport width. With Windows animations disabled, apply the final layout immediately.
- [ ] Measure cold/warm startup, idle memory, and large-document load time.
- [ ] Kill the WebView2 process and verify recovery without document loss.

## More tools

Automated coverage: `dotnet test tests/ExcalidrawZ.Canvas.Tests/ExcalidrawZ.Canvas.Tests.csproj`
and `node --test tests/canvas-insert-bridge.test.cjs` (run from `Windows`).
The latter runs without a browser or desktop automation.

- [ ] Confirm More tools remains visible beside the regular tools, overflow picker, and dense picker at each window size.
- [ ] Insert Mermaid and LaTeX, then save and reopen the document; verify the diagram and formula remain intact.
- [ ] Enter invalid syntax and verify the dialog retains the input and displays the error without closing.
- [ ] Insert a multi-page PDF as a viewer; verify paging and persistence after reopening.
- [ ] Insert PDF pages as images, checking vertical/horizontal layout and pages per column/row.
- [ ] Check cancellation, a damaged/password-protected PDF, and rendering failures without modifying the canvas.
- [ ] Verify undo/redo for all insertion modes against the bundled core.

PDF input is limited to 20 MB. Tiled mode supports up to 100 pages and 32 MB
of rendered PNG data; larger documents can use viewer mode within the input limit.
MathJax and its license are copied from the shared Apple resources into the
Windows canvas output at build/publish time; no online formula service is used.

## Canvas libraries

Automated coverage lives in `ExcalidrawLibraryTests`, `CanvasLibraryStoreTests`, `CanvasLibraryDownloaderTests`,
`CanvasLibraryContractTests`, and `canvas-insert-bridge.test.cjs`.
Libraries are saved separately from drawing files in
`%LOCALAPPDATA%\ExcalidrawZ\libraries\collections.json` using atomic writes.
Imports support `.excalidrawlib` versions 1 and 2, with a 32 MB per-file limit.
The catalog browser has no native bridge or host-object access.
Official catalog asset URLs under `/libraries/` download from the same paths
in the public `excalidraw/excalidraw-libraries` GitHub repository. The catalog's
browser-verification page must not be treated as a library JSON response.

- [ ] Check the empty state and header controls at inspector widths 280, 350 and 400 DIP.
- [ ] Import local files through the menu, the catalog's file picker, and file drops onto the inspector.
- [ ] Browse the official catalog and import using its Add to Excalidraw links.
- [ ] Verify Add opens the import sheet before downloading: known lengths show percentage and bytes; unknown lengths show an indeterminate bar and received bytes. Completion switches to item selection inside the same sheet.
- [ ] Cancel/Escape during downloading, retry after a network/parse failure, and check timeout/oversized/truncated responses. No canceled download should import anything or open another dialog.
- [ ] Check the wide import dialog: three columns, 40 DIP previews, names/dates, green selection marks, a global Select all and per-library Select all. Check partial-selection states and the footer count.
- [ ] Scroll a multi-library import and verify sticky headers, preview loading and cancellation; check two/one-column layout at narrow widths without clipping controls.
- [ ] Check three-column thumbnails, search, collapse/expand, item/library renaming, selection and moving between libraries.
- [ ] Enter/leave selection mode and repeatedly select/deselect items while scrolled down: keep the existing previews, scroll position and collapsed groups without rebuilding cards or restarting preview requests. Drag/insert should be disabled while selecting and work again after leaving selection mode.
- [ ] Hover/press library thumbnails in light/dark canvas themes: retain the preview background and use only an accent border, without gray fills obscuring the artwork.
- [ ] Double-click or press Enter to insert; drag an item to a zoomed/panned canvas and check its drop position.
- [ ] Start an item drag from both its artwork and empty tile padding. Check the preview/copy cursor and canvas outline, then drop twice at different positions without moving the camera; the library item must remain reusable.
- [ ] Check that the item's actual cover follows the pointer, stays visible when crossing onto the canvas, and excludes hover/focus borders. Try light/dark themes and 100%/150%/200% display scaling; cancellation/repeated drags must release the preview and restore source opacity.
- [ ] Cancel with Escape or release over the inspector/outside the window: no insertion, no dimmed source tile, and no transparent layer left blocking the canvas. Selection mode must only select items and never start a drag.
- [ ] Reject a drag if its target document is loading or has changed; verify that returning to the canvas still permits the next drag.
- [ ] Insert a bound-text/arrow/frame item twice, then verify bindings, undo/redo, autosave and reopening.
- [ ] Export one/all libraries and reimport without duplicate items or lost metadata/images.
- [ ] Restart the app and check persistence; change canvas theme and check thumbnail refresh.
- [ ] Confirm item/selection/library/all deletion prompts, cancellation, and the surviving saved items.
- [ ] Verify malformed files, failed downloads and a damaged saved store produce errors without overwriting saved libraries.

## File history

Automated coverage: `FileHistoryCheckpointTests`, `FileHistoryStoreTests`, and `FileHistoryRestorerTests`.
Checkpoints use immutable document snapshots plus an atomic index in
`%LOCALAPPDATA%\ExcalidrawZ\history`. Each drawing retains up to 50 checkpoints.

- [ ] Open the History inspector with no drawing, an unedited drawing, and a drawing with checkpoints; check light/dark themes and widths 280/350/400 DIP.
- [ ] Edit a drawing: subsequent saves in one 10-minute window update the same regular checkpoint. At the boundary or after reopening, editing creates a new checkpoint.
- [ ] Pan/zoom, change selection or tools, and verify those view-only changes do not add checkpoints.
- [ ] Check newest-first ordering, 82x52 previews, source titles/badges, element count, size and local time. Scroll without blank/incorrect previews from another file.
- [ ] Click a row: inspect the large preview, delete icon and Restore button. Previewing must not change the current scene or its dirty state.
- [ ] Restore an earlier drawing containing images, arrows, frames and unknown metadata. Verify disk content, canvas reload, a Restore checkpoint, and that the pre-restore drawing remains recoverable from history.
- [ ] Delete one/all checkpoints and restart; no deleted entries should return.
- [ ] Switch files while a preview loads; a stale preview must not restore/delete another file's history. Rename/move files or groups and verify history follows them; duplicates have independent history.
- [ ] Modify the active file externally before restoring. Verify the conflict leaves the external file intact.
- [ ] Simulate storage errors or a WebView reload failure during restoration. Verify the error is visible, the previous complete drawing remains recoverable, and an unloaded canvas cannot autosave over it.
