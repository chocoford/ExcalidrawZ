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
- [ ] Focus Home search and type a file name or location: show matching suggestions with names/locations, open by mouse or arrow keys plus Enter, and close with Escape/outside click or navigation. Clearing the query restores suggestions; no matches must not hide recent files. The Recently visited cards, covers and horizontal scroll position must remain unchanged while typing, including repeated edits with the same matches. Reopening the first recent file must not remove/reinsert its card, and library imports/deletions during a search must retain the typed query.
- [ ] Check Home search in light/dark themes with suggestions open and closed: use the native AutoSuggestBox input and popup appearance, with no capsule border overrides, mismatched adjoining corners or extra horizontal padding inside suggestion rows.
- [ ] Drag a sidebar file onto another row's center: preview an animated position swap before releasing, including non-adjacent rows. The top/bottom quarter and the gaps between rows must insert before/after instead. Keep the pointer still after a swap: rows must not oscillate, and dropping must preserve the preview rather than swapping back.
- [ ] Drag sidebar files over rows, gaps, group headers and empty sidebar space: retain the row drag preview without a system operation caption or glyph. Library item drag covers and canvas drop feedback must remain unchanged.
- [ ] Reorder up/down rapidly, reverse direction mid-animation, scroll a long group, and check the first/last file and nested groups. Escape or dropping outside the sidebar must restore the original order with no saved rank changes. A completed drop switches to Custom order and persists after restarting, without opening a file, changing selection, rebuilding the tree, collapsing groups or jumping scroll. Repeat with Windows animations disabled. Cross-group drops must still move only the dragged file, and async completion must not roll back a completed move.
- [ ] Hold Space before dragging the canvas: pan without drawing/selecting, release Space and confirm the previous tool resumes. Check key repeat, release during a drag, and losing window focus; Space in text editing must still enter a space.
- [ ] Check slow diagonal two-finger panning on a local precision touchpad at 50%/100%/200% zoom, including very small movements. Compare with a remote Mac trackpad session separately: the host preserves fractional wheel deltas, but cannot recover precision already lost by remote input conversion.
- [ ] Check Escape cancels an active canvas operation once, without repeated bridge messages.
- [ ] Edit a file and return to File home/Home, both immediately and after autosave. Its cover must update to the final saved content, retaining the previous image until the replacement is decoded. Repeat while a cover is already rendering, quickly switch files, and change theme during rendering/decoding; an old result must not mark an edited file's cover as current or overwrite a newer cover. Pan/zoom, open Settings and then navigate home: the saved viewport cover must refresh too.
- [ ] Fail a cover request or suppress its reply: the remaining covers must continue after failure or the 30-second timeout. A late timed-out reply must be ignored. Closing the window must cancel the pending cover timeout without starting another request.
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

## Presentation

Automated coverage: `PresentationTests`, `PresentationPlaybackInputTests`, `PresentationConfigurationStoreTests`,
`CanvasPresentationBridgeTests`, and `canvas-insert-bridge.test.cjs`.
Version 1 page configurations are saved separately from drawing content with atomic writes in
`%LOCALAPPDATA%\ExcalidrawZ\presentation\configurations.json`.
The independent full-screen player uses images exported by the shared canvas core;
it does not change the drawing's camera, tools, selection, or dirty state.

- [ ] Open Presentation with no drawing, no frames, one frame, and several named/unnamed frames; check light/dark themes and inspector widths 280/350/400 DIP. Deleted frames and magic frames must not become slides.
- [ ] Check 16:10 preview containers, clipped frame children, bound text, images, frame background and title truncation. Hover a slide to reveal its transition control; configured transitions and durations remain visible.
- [ ] Check selected/unselected slides at 280/350/400 DIP in light/dark themes: only the slide card gets an accent outline, with no list selection stripe, filled hover slab or extra outer frame around the transition row. Page numbers, titles and subtle options buttons align; preview and footer dimensions do not change on hover/selection. Keyboard focus stays visible on the card or focused button. Hidden transition buttons must not intercept pointer input; hovering/focusing them reveals the controls without scrolling or relayout.
- [ ] Hover the preview and blank inspector space: no global Ctrl+N/Ctrl+F tooltip should float over the content. Both global shortcuts must still work, and slide/transition/options tooltips remain available on their actual controls.
- [ ] Drag to reorder and use Move up/down. Hide a page, add speaker notes, and choose None/Fade/Slide/Zoom with durations 0.1-3 seconds. Restart and verify each drawing retains its own order and settings.
- [ ] Rename/move a drawing or containing folder and verify settings follow it. Duplicate a drawing and check the two presentations can then be edited independently; delete a drawing without removing another drawing's settings.
- [ ] Start from a selected page. Hidden pages are skipped; a hidden selection falls back to the first visible page. No visible pages, failed exports, and incomplete previews must disable Start.
- [ ] Check full-screen playback on the main window's display, image fit, slide titles and counts. Left-click/tap advances; N/Enter/Page Down/Right/Down/Space advance and P/Page Up/Left/Up/Backspace go back. Home/End jump to the first/last visible slide. Escape exits without closing or modifying the drawing.
- [ ] Advance beyond the last slide to the end screen, go back to the last slide, then advance twice to exit. The first-slide previous boundary must not wrap. Check single-slide presentations too.
- [ ] Type a slide number then Enter, including multi-digit numbers, Backspace corrections, zero/out-of-range values and a pause of more than three seconds. Invalid numbers must not advance. Hidden slides are excluded from playback numbering.
- [ ] Use Ctrl+S/G or the All slides button to open the image overview. Select a page by mouse or arrow keys plus Enter/Space; jump without an entry transition. Escape/Ctrl+S return to the current slide. Holding Escape must not also exit the player, and focusing the overview's return button must not select a page.
- [ ] Right-click/long-press or use Shift+F10/the Menu key. Check Next/Previous, First/Last, All slides, black/white screen, Resume and End presentation. Touch release after opening the menu must not advance a slide; closing the menu must restore the appropriate stage/overview focus.
- [ ] Use B/period and W/comma to toggle black/white screens, switch between them, resume by advancing and exit with Escape. Blank screens must hide slide content and controls without changing the current page; held toggle keys must not flicker.
- [ ] Move the mouse to show controls, wait two seconds to hide them, and hover or keyboard-focus actual buttons to keep them visible. Controls must not steal ordinary stage clicks. Enter/Space on a focused toolbar button must invoke only that button, without an extra global advance.
- [ ] Swipe horizontally to navigate; small taps advance once, vertical/canceled gestures do not advance. Scroll with a wheel and trackpad: accumulate small deltas, navigate once per inertial burst and allow reversing direction. Ignore horizontal scrolling and scrolling over the overview. Switch window focus during gestures and pending number input.
- [ ] Test all four transitions forward and backward, rapid repeated navigation, display resizing and reduced system animations; reversing uses the current page's entry transition, without leaving a stale image layer. Disable system animations to verify immediate page changes.
- [ ] Edit frame contents, add/delete/rename frames, change the canvas background or theme, and verify previews refresh while retaining existing images. Panning, zooming and tool changes must not continually re-export slides.
- [ ] Switch drawings or collaboration rooms while preview export is pending, close/reopen the inspector, and change frames during export. Stale replies must not replace another file's previews or settings. Check retry after an export/storage failure.
- [ ] Change transition/notes and immediately close the main window, including when the drawing itself is clean. Wait for metadata writes; a write failure must leave the window open with an error, without overwriting previous complete settings.
- [ ] Corrupt the saved presentation index or use an unsupported version. Report the error without replacing that file; drawing content and file history must remain intact.
