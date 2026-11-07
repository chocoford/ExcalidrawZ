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
- [ ] Switch A -> B from the sidebar, Home cards, search and the picker, including uncached/image-heavy drawings and slow disk/save work. Show only B's cached cover (or an opaque plain background) immediately; never reuse A's live screenshot as B's preview. Keep WebView composition running behind the cover and reveal only after the matching file/request has loaded and painted. Home's connected animation must retain an opaque backdrop outside the moving cover. Check light/dark themes, resize/DPI and reduced motion. Clicking the already-visible file must not flash or reload it.
- [ ] Rapidly request A -> B -> C and A -> B -> A, including during the handoff fade. Queued obsolete opens must not reveal an intermediate scene or dismiss the latest target's cover. Correlated stale/failed replies cannot reveal another file. Missing/invalid input or save failure restores the prior page; a failed/unconfirmed renderer load returns to File Home with no active save identity, since its scene may already have changed. Check correct title, selection and interactivity; late replies cannot reactivate that failed load. Check returning to an already-loaded file from Home and restoring a history checkpoint. Native visual validation remains manual.
- [ ] Edit and save over the existing file.
- [ ] Interrupt saving and verify the previous complete file remains recoverable.
- [ ] Verify behavior on local NTFS, OneDrive-backed folders, removable media, and network shares.
- [ ] Define external-change and save-conflict UX before enabling autosave.

## Native interaction and performance

- [ ] Match macOS features and flows while retaining Windows UI conventions: custom sheets/dialogs place their close control at the upper right and primary actions at the lower right. Check title/action alignment at narrow widths; do not copy the macOS upper-left close-button placement.
- [ ] Validate English and Chinese IME composition.
- [ ] Validate mouse, precision touchpad, touch, and pen input.
- [ ] Validate keyboard shortcuts, clipboard, and drag-and-drop.
- [ ] Open a drawing and use the top action in the trailing control rail, or Ctrl+Shift+S from native controls and from the canvas. Open the export sheet without opening/closing an inspector, changing its selected tab, shrinking the canvas or adding a title-bar button. Repeated clicks must not open duplicate sheets; no-document/loading states must not export.
- [ ] Export PNG/SVG with light/dark appearance, background on/off, editable scene on/off, and PNG 1x/2x/3x. Check preview refresh, actual saved format, clipboard image/SVG/file formats, native Share and reimporting editable images. Export immediately after editing and with embedded images, frames, math and non-Latin text; changing files or closing while preparing must not apply stale results. Empty drawings still export as drawing files but not images/PDF.
- [ ] Export a drawing file and reopen it: retain the newest elements, resources and unknown metadata, and do not overwrite the open original. Export a PDF and check vector paths, embedded images/fonts, no automatic browser headers/footers and sharp text at high zoom. Cancel save/share pickers and retry without losing options. Test narrow windows, 100%/150%/200% display scaling and both themes; settings must scroll without clipping the action buttons.
- [ ] Open PDF export repeatedly, retry after a failure and switch routes while it is preparing. Include an SVG larger than 2 MB with embedded images/fonts. The preview must show the generated PDF; generation failures must disable Save and identify the failed stage. A preview-only failure must keep the validated PDF available for Save/Copy/Share and clearly say it is ready to save.
- [ ] PDF export opens a larger document preview with a centered white page and restrained toolbar, not the image export form or a filename field. Check Fit page/Fit width, 25%-400% presets, plus/minus, Ctrl+wheel, Ctrl+0, scroll/pan, page navigation when needed, resizing, monitor DPI changes, rapid zoom and switching routes while rendering. The bitmap should refresh sharply without showing an old page. Open in default PDF app must open the same generated bytes; Save stays rightmost and no settings-content success banner is added.
- [ ] PDF Page setup defaults to A4 portrait, normal 12.7 mm margins and Fit on one page. Change A4/A3/Letter/Legal, portrait/landscape and normal/narrow/no margins: the generated PDF's physical page size and preview must agree. Fit centers the entire drawing without distortion. Drawing size restores a single proportional page without margins and disables irrelevant controls, retaining standard-paper choices when switching back.
- [ ] Select Tile across pages at 50%/100%/200% and inspect every PDF page. Tiles run left to right, then top to bottom, preserve their specified physical scale, respect margins, and cover all content without repeating boundary rows or adding empty end pages. Check negative drawing origins, frames/clip paths, images/fonts and non-Latin text. Excessive page counts must show a recoverable error; changing settings must disable saving old PDF bytes until the new layout is ready. Preview zoom changes must not change export scale.
- [ ] Resize the PDF sheet around 680 DIP content width: settings move above the preview and scroll independently, without covering the footer. Rapidly change paper/orientation/scale, then cancel or switch export routes; canceled generations must not replace a newer preview or leave native render streams in use.
- [ ] Run `node Windows/scripts/Test-PdfExport.cjs` with Playwright, pdfjs-dist, pngjs and @napi-rs/canvas available. This headless test loads the real canvas core, exports framed shapes/text/images through `DrawingPdfDocument`, and compares PDF text and colored/dark pixel coverage against the core PNG at 1px and normal viewports. It also checks A4/A3/Letter/Legal paper dimensions, orientations, margins and actual tile page content/order at 50% and 100% scale, including fractional A4 dimensions. Pass an `.excalidraw` path to test a real file without modifying it; generated PDFs and renderings stay in a new temporary directory. Frame contents must remain visible, not just frame borders and titles.
- [ ] Archive a local library: preserve nested groups in a new folder, leave sources and previous exports unchanged, report progress/failures, skip non-drawing files and reparse points, and reject destinations inside the source library. Collaboration exports must offer a working copied invitation link instead of the library archive entry.
- [ ] Click Archive on the root export sheet: show the system folder picker directly, with no intermediate archive page or second Export button. Cancel without creating an archive or changing the selected route. Export progress/errors remain in the root sheet and a failed attempt must not leave a stuck progress indicator or block retrying.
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
- [ ] Open/close each trailing inspector: the canvas's left edge stays fixed and its actual viewport width follows the panel edge continuously, without a target-width flash, translation, scaling or rebound. Trailing controls follow the canvas inset; the single-row window toolbar remains fixed.
- [ ] Check the compact File/Edit/View/Help menu and Back button together with the drawing toolbar. Verify menu access keys, Ctrl+N/O/S/W inside the canvas, export/search shortcuts, tool overflow at narrow widths, window dragging between controls, caption-button clearance, and 100%/150%/200% DPI. During file loading or history restoration, native editing/view commands must not mutate the canvas. Existing insertion, export, inspector and folder actions should use their toolbar/sidebar/context entries without duplicate menu items.
- [ ] Rapidly reverse an inspector animation, switch inspector tabs mid-animation, resize the inspector, navigate away, and resize the window with the inspector open. Check clipping, focus return, drag/drop coordinates and the final viewport width. With Windows animations disabled, apply the final layout immediately.
- [ ] Measure cold/warm startup, idle memory, and large-document load time.
- [ ] Kill the WebView2 process and verify recovery without document loss.

## More tools

Automated coverage: `dotnet test tests/ExcalidrawZ.Canvas.Tests/ExcalidrawZ.Canvas.Tests.csproj`
and `node --test tests/canvas-insert-bridge.test.cjs` (run from `Windows`).
The latter runs without a browser or desktop automation.

- [ ] Confirm More tools remains visible beside the regular tools, overflow picker, and dense picker at each window size.
- [ ] Image toolbar actions (regular, overflow/dense menu and the configured image shortcut) always open the Windows native multi-file picker. Repeat after editing text, switching tools/windows, canceling, inserting images and waiting with the canvas unfocused. Rapid repeats must not open multiple pickers. Cancel preserves the active tool and its toolbar checkmark; selection inserts 1-20 PNG/JPEG/JFIF/SVG/GIF/WebP/BMP/ICO/AVIF files as a single batch, without needing browser user activation. Check images at different zoom levels, selection, undo/redo, saved resources and reopening. Invalid/empty/corrupt input must not partially insert; changing/closing a drawing or room while choosing/reading files must not insert into another canvas.
- [ ] With Playwright and pngjs available, run `node Windows/scripts/Test-ImageInsert.cjs`. This headless real-core regression disables the browser picker, checks repeated single/multiple PNG/SVG imports, selected images, batch undo/redo, actual painted pixels, stale/corrupt rejection and snapshot/reopen. Editable exported SVG is inserted as an image without replacing existing content. The native picker itself remains a manual check.
- [ ] Insert Mermaid and LaTeX, then save and reopen the document; verify the diagram and formula remain intact.
- [ ] Insert LaTeX opens the native Insert math Sheet, with Formula/Function workspaces, Close at the upper right and Add to canvas at the lower right. Check light/dark canvas themes, Ctrl+Enter, Escape, clipboard paste/clear, template/settings visibility, narrow and short windows (Editor/Preview/Tools views) and keyboard focus. Formula/function previews are centered at their SVG logical dimensions, shrinking only when necessary; a single `a` must not enlarge to fill the preview or display the 2x raster dimensions as its logical size. No desktop UI automation has been run for this Sheet.
- [ ] Formula supports all macOS quick-input sections, 16 searchable templates, preset/custom colors and a preview rendered after 350 ms without edits. While typing/changing colors or plot settings, retain the last completed image without showing loading or clearing/flashing the preview; only replace it with a successful result. Empty input and switching Formula/Function clear the image. Function supports multiple colored curves, add/remove, 10 templates, ordered X/Y bounds and labels, grid and transparent/custom background. Edits, workspace changes and color/settings changes immediately invalidate insertion; stale requests (including A -> B -> A) cannot restore an old preview. Invalid expressions retain the input and previous image, show the error and recover on correction; insertion stays disabled until the latest input renders successfully. Windows AI/account/credit services are not yet available; AI generation is omitted as when unavailable on macOS.
- [ ] Previewing math must not change the active drawing, camera, selection, resources, history or dirty state. Insertion uses the successful preview's vector SVG and source/renderer/dimension metadata, centers it without changing zoom, and prevents repeated insertion while pending. Close/reopen after an insertion timeout before retrying; disposal and document/room changes must not insert into a different canvas.
- [ ] With Playwright and pngjs available, run `node Windows/scripts/Test-MathInsert.cjs`. This headless offline regression checks all 26 macOS templates with the actual MathJax/function-plot/core runtimes, colored formulas, multiple curves and axis labels, parse errors/recovery, isolated 1px preview, identical SVG insertion, metadata preservation and snapshot/reopen. Native Sheet layout remains a manual check.
- [ ] Mermaid opens an editor/preview sheet: equal columns at regular widths, Input/Preview tabs below 680 DIP content width, monospace editing, a clipboard button inside the editor, Close at the upper right and Add to canvas at the lower right. Check light/dark themes, keyboard focus, Ctrl+Enter, Escape, resizing and short windows. Plain Enter must add a source line.
- [ ] Type/paste a Mermaid definition: preview after 350 ms without changing the open document, resources, selection, camera, history or dirty state. Check flowcharts and sequence diagrams; syntax errors retain the source and show the error in the preview. Add to canvas stays disabled for empty, pending or failed previews; changing/clearing the source disables it immediately. A late result, including A -> B -> A edits, must not validate a superseded request.
- [ ] Add a validated diagram once, including from a collaboration canvas: retain existing elements, use the native core insertion/undo path, center the camera without changing zoom, autosave and close only after acknowledgement. During insertion, block repeated clicks, editing and sheet dismissal. A failed insertion leaves the source available; an unconfirmed timeout must block retries until closing and checking the canvas. Close the sheet/window while preview initialization/conversion is pending, then reopen; no stale preview or occupied renderer port should remain.
- [ ] With Playwright and pngjs available, run `node Windows/scripts/Test-MermaidInsert.cjs`. This headless regression uses the actual bridge/core on independent local origins, including a 1px preview viewport, checks flowchart and sequence PNGs, recovers from a parse error, verifies preview scene/camera isolation and confirms insertion centers the diagram while retaining zoom and existing content.
- [ ] Enter invalid syntax and verify the dialog retains the input and displays the error without closing.
- [ ] Insert a multi-page PDF as a viewer; verify paging and persistence after reopening.
- [ ] Insert PDF opens its own Sheet before selecting a file. Check Select PDF file, Change, dropping one PDF onto the Sheet, file name/size/page count, viewer and Page images descriptions, Close at the upper right and Insert PDF at the lower right. Canceling a file picker keeps the current document; invalid/password-protected/oversized input leaves a usable file selector and a visible error.
- [ ] Preview every PDF page in viewer mode, then switch to Page images. Vertical fills top-to-bottom within each column; Horizontal fills left-to-right within each row, matching the shared core's insertion order. The count defaults to 1 and accepts whole numbers 1-10. Check mixed portrait/landscape page sizes, wrapping, narrow windows, long scrolls, display scaling and changing files while thumbnails are loading. Thumbnails should be reused on layout changes and released outside the viewport; previewing alone must not alter the canvas or dirty state.
- [ ] Drop a PDF on the canvas: open the Sheet with that file preloaded, without inserting anything until confirmation. Viewer insertion retains the scene drop point and original PDF bytes; Page images retains page aspect ratios and renders all pages before making one canvas insertion. Check progress, failed rendering, repeat-click prevention, cancel/close during loading and native acknowledgement before closing. Files above 100 pages can still use viewer mode; tiled size/count limits must not partially insert a document.
- [ ] With Playwright/pngjs available, run `node Windows/scripts/Test-PdfInsert.cjs`. It renders a mixed-size three-page fixture through Windows.Data.Pdf, then exercises the real bridge/core for preloaded drop confirmation, original PDF resource persistence and actual vertical/horizontal tile order and geometry without desktop interaction.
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
