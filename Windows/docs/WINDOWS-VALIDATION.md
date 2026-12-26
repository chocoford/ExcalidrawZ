# Windows validation checklist

This file tracks checks that cannot be completed from the macOS development host.
Do not mark an item complete based only on static review.

## Windows review on 2026-12-03

- x64 Debug and self-contained Release built successfully. The unsigned MSIX
  was packaged and unpacked with synthetic configuration to verify that it
  retains the collaboration setting and strips the Debug bearer token.
- 667 .NET tests passed with the ignored Apple tool resources supplied, along
  with 94 JavaScript tests.
- Offscreen Windows checks passed for sidebar selection and reordering,
  Settings, external opening, live Viewer, title-bar hit regions, annotation
  startup and freeze/save. The annotation mask and export matched the original
  100×20-pixel selection at 100%, 150% and 200% scale.

## Title bar input

- [ ] Run `Windows/scripts/Test-TitleBarInput.ps1` against an x64 Debug build (or pass `-BuildDirectory`). It checks the production Windows non-client region registration in an offscreen, nonactivating window across Home → Canvas → Home, narrow/wide sizes and 100/125/150/200% geometry. Caption and interactive regions must remain disjoint; formerly visible tools must not leave stale client holes.
- [ ] Enter a drawing or collaboration room, resize across toolbar tiers, maximize/restore and move across monitors. Drag blank title bar space, toolbar padding/gaps, and the space before caption buttons. Back, menu headers, drawing tools, overflow menus and the system caption buttons must retain their normal clicks. Double-click blank caption space to maximize/restore, and check drag-to-restore from maximized.

## Screen annotation startup

- [ ] Select shapes, text, arrows, freehand marks, mixed selections and images. Match macOS's ordered contextual property buttons; bound text exposes font controls. The opaque HUD appears after selection settles, 40 DIP above the selection, falls below near the top edge and remains inside the monitor with 12 DIP margins. Drag/resize/rotate, text editing, deselection and Clear hide it. Each button opens only its own options and highlights while open; Escape dismisses the popover before closing annotation. Closing a stale popover must not edit a newer selection.
- [ ] Change color, opacity, stroke, font size/family/alignment, arrow type/heads and pressure. Verify existing elements actually change, bound text reflows, rotated arrows retain finite geometry, unrelated elements remain unchanged, and undo/redo restores the edit. `Test-ScreenAnnotation.cjs` checks real core edits, text measurement, all arrow types and undo/redo; `Test-ScreenAnnotationLayout.ps1` measures every native selection context and property editor without showing or activating a window.

- [ ] Run `node Windows/scripts/Test-ScreenAnnotation.cjs` and repeat with `--hold-media-db` using Node 22+ and Edge. The isolated headless browser loads the shipped canvas/bridge, verifies transparent canvas pixels before readiness, the default laser tool, hidden editor chrome, PNG pixels for two background captures plus annotations, and that exports leave the interactive scene/camera untouched. The second run keeps the helper’s media-cache connection uninitialized to reproduce the startup race; all checks must still pass. It does not use desktop capture or user accounts.
- [ ] Run `Windows/scripts/Test-ScreenAnnotationPresentation.ps1` in PowerShell 7. It exercises the production region gate on an invisible HWND, checks conceal/reveal without changing viewport size, and verifies no window was shown or keyboard focus changed.
- [ ] Run `Windows/scripts/Test-ScreenAnnotationEncoding.ps1` after building the app. It compiles the production encoder in isolation, checks PNG/JPEG at all three quality levels, actual dimensions/aspect ratio, pixel colors, MIME types, and original PNG byte preservation without starting WinUI. With `Test-ScreenAnnotation.cjs --write-fixture`, it also checks a real bridge snapshot. Injected Clipboard callbacks reproduce Flush HRESULT `0x800401D0`, retry recovery and retained image access after annotation cancellation; no system Clipboard writes occur. Exit tests cover immediate closure, exhausted background retries, persistent contention without source disposal, newer owners and publication still in progress.
- [ ] Check the independent opaque two-row annotation toolbar: selected tool/lock state, properties flyout, clear, freeze/resume, options and right-aligned Save. Close is at the upper right. Drag the status capsule, test screen-edge clamping and restart to verify per-display position persistence. The canvas viewport must not move or shrink.
- [ ] Run `Windows/scripts/Test-ScreenAnnotationLayout.ps1` against an x64 Debug build. The special entry point skips the main window and all user documents. Its native window stays offscreen and takes no focus. It checks toolbar resizing, header and footer alignment, Save bounds, and visible status text in light and dark themes. It also uses the production auxiliary window to verify a 100×20-pixel selection at 100%, 150% and 200% scale. The canvas fills the host, the mask matches the export rectangle, and Save and Close stay inside the host.
- [ ] Default annotation must show the live desktop, with the opaque toolbar and no editor panels. Freeze fixes the background; Resume returns to live pixels. Both transitions retain marks, camera and undo history. Clear removes only marks and keeps the current live/frozen mode. Freeze/live saves must exclude the toolbar and marks from the background capture. Click Save and verify the annotation disappears once and stays concealed through capture/encoding/writing, then closes on success. In a remote-desktop session, restoring capture affinity must not make the annotation flash back into view. Canceling the native picker or failing a save restores the editable annotation. A successful Clipboard publish closes annotation even if Flush is temporarily busy; the main-window publisher retains its data and retries persistence independently of annotation cancellation. Check immediate paste after annotation closes and remote Clipboard sync; newer Clipboard ownership must stop an old persistence retry. Immediately exit via the title-bar X, Alt+F4 and File → Exit after copying; all routes must finish persistence before releasing the image. Repeat after background retries exhaust; a still-busy Clipboard must keep the application and source alive, allowing another close attempt after it becomes available. Save Raw/PNG/JPEG to a new drawing, Clipboard or Custom Location; check each destination remembers its format/quality and errors remain in the toolbar. Test mixed DPI/region capture alignment, capture failures, and closing while capture is pending.
- [ ] Activate screen annotation from the menu and global shortcut. No full-screen black/blank frame should appear before the toolbar. Test first use, repeat use, multiple monitor/DPI configurations and Escape during preparation. Close/reopen and confirm drawing, copying and saving still work.
- [ ] In annotation, verify 1–9/0 match the displayed filtered tool order (default: selection, rectangle, diamond, ellipse, arrow, line, draw, text, eraser, laser). Change the tool order in settings and re-enter annotation; excluded image/frame/embed tools must not leave numeric gaps. Lasso still has no numeric shortcut. Check V/R/P/H/Q, text entry, and shortcuts after clicking tools, colors, width, Copy or Save.
- [ ] Make the bundled canvas unavailable and activate annotation. Preparation should report a useful error in the main window, rather than silently disappearing or leaving a concealed session running.

- [ ] Run `Windows/scripts/Test-ScreenAnnotationFreeze.ps1` against the isolated x64 Debug build. Its production auxiliary window is never shown or activated and no browser is initialized. Synthetic pixels verify live startup, freeze/resume state and button selection, reuse of a frozen background during saving, a fresh capture for live saves, retry after a failed capture, successful-save closure, concealment through capture-affinity restoration and pending writes, and restoration of the annotation when saving fails or the picker is canceled. Synthetic multicolor image cropping verifies that selected output contains no pixels outside the selected area, including monitors with negative desktop coordinates.

## Toolchain and build

- [ ] Install the current .NET 10 SDK and Visual Studio Windows application development workload.
- [ ] Run `dotnet restore ExcalidrawZ.Windows.sln`.
- [ ] Run all tests with `dotnet test ExcalidrawZ.Windows.sln`.
- [ ] Build and launch `ExcalidrawZ.App` for x64.
- [ ] Build and launch `ExcalidrawZ.App` for ARM64.
- [x] Build a self-contained Release MSIX with document icon/file-type declarations and validate it with MakeAppx. Development remains unpackaged.
- [ ] Validate signed installation/upgrade/uninstall with the actual distribution identity and certificate.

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

## External files and Temporary

`Windows/scripts/Register-FileAssociations.ps1 -Verify` runs without opening a window.
Windows loads all 10 ICO frames (16–256 px); isolated HKCU keys exercise repeated
registration, exact quoted activation, the old manual-executable alias, preserved
UserChoice, and refusing to unregister entries now owned by another build.
`Windows/scripts/Build-Msix.ps1` validates the desktop file association, ICO logo, quoted
file argument and configured native sign-in protocols. Its generated payload and
private manifest stay under ignored `Windows/.build`.

- [ ] After an unpackaged launch/explicit registration, Explorer shows the
  dedicated drawing icon and ExcalidrawZ in Open with. Existing default apps
  retain priority; the old manual ExcalidrawZ executable alias uses the document
  icon too. Verify spaces/non-ASCII paths and association cache refresh.
- [ ] After signed MSIX installation, select ExcalidrawZ as the drawing handler,
  open files from Explorer, and confirm icons/activation still work after update.

The isolated native file check also opens a real read-only Viewer WebView. It
waits for core readiness, streams scene increments with acknowledgements, and
forwards synthetic pointer events through the production bridge. It checks
core collaborator coordinates in differently sized/letterboxed viewports and
after resize, color/hiding, button and laser down/up state, absence of a custom
SVG cursor, independent camera hold, and stale-session rejection. Repeated
fixture edits must reach the Viewer; original elements are restored afterward.
No visible window, real library or desktop mouse movement is involved. This
does not verify pixel-identical cursor appearance or laser-trail fading.

`canvas-viewer.test.cjs` checks RAF-driven deltas without interval polling,
bounded acknowledgements/latest-change coalescing, changed image resources,
undo/context resets, held cameras and the native collaborator contract. The
2026-11-14 source audit and known lifecycle/control gaps are in `PARITY-REVIEW.md`.

- [ ] Open the Viewer, move the editor pointer over shapes, pan/zoom and resize
  both windows or move them between displays with different scales. Pointer and
  laser positions must remain attached to the same drawing location.
- [ ] Compare normal pointer, pressed feedback and fading laser trails with
  macOS using the same pointer color. They must be rendered by the core, with no
  substitute cursor overlay. Draw/move continuously and verify that updates do
  not arrive in 250 ms steps. Repeat with an image and a large scene.
- [ ] Viewer controls stay in the editor. Turn Follow canvas off to pan/zoom the
  read-only Viewer independently; turn it on to return to the editor camera.
  Pointer visibility and color persist across closing/reopening the Viewer.
- [ ] Leaving the canvas, switching documents/rooms and closing/reopening the
  Viewer must hide stale pointers. Viewer gestures must never edit/save the source.
- [ ] Home shows a waiting state; changing documents shows connecting until the
  new scene has painted. Retry after a failed core load. Holding the Viewer
  camera must survive incremental updates and same-document undo resets.

`TemporaryDocumentWorkspaceTests` checks session membership, canonical duplicates,
independent close and preservation of source bytes. `LocalCanvasServerTests`
occupies the preferred port with different assets and verifies the next server
serves its own bundle from another loopback port.
`Windows/scripts/Test-ExternalFileOpen.ps1` runs two isolated processes, each with
a nonactivating, offscreen, empty-region WebView window. It uses synthetic
Unicode/space-containing paths, checks argument delivery and duplicate
suppression, keeps the first canvas running while the second requests its busy
port, and reads distinct scene elements back from both windows. No MainWindow,
real library or sign-in registration participates; foreground ownership is
recorded in the report.
The same check hosts the production `TemporaryFilesNavigationItem`, verifies its
clock icon, reveals an initially collapsed group with its actual document row,
and hides the section when the last row closes. The Temporary entry belongs
beside Home/Collaboration above My Files, matching the macOS grouping.
It also exercises the production sidebar reveal helper against collapsed nested
My Files/Linked Storage branches and Temporary, checks actual row selection and
layout, reopens a collapsed current branch, and verifies that revealing never
invokes navigation. The folders-only layout selects the containing folder.
Folder rows use `SidebarNavigationItem`: the same check invokes its actual
automation peer with collapsed and expanded folders, verifies row activation
preserves expansion, and verifies the native expand/collapse pattern does not
activate the folder. Native left/right keyboard expansion remains available.

- [ ] With ExcalidrawZ closed, use Explorer > Open with on an external drawing;
  see an opening indicator, then its actual canvas and Temporary sidebar row.
- [ ] Launch without a document: Home is selected, with no active folder/file.
  Startup indexing and refreshing the library while on Home preserve that selection.
  An external document's initial canvas loading must not briefly select Default;
  select its actual file only after the drawing has opened.
- [ ] Click folder/Temporary row text, icon and blank space: open/select its
  content without expanding or collapsing. Only the chevron toggles the branch
  and does not navigate. Test My Files/Linked Storage section headers, nested
  folders, cold linked folders, compact pane flyouts, Enter/Space, left/right
  arrows and header add buttons. Index/sync refresh must retain collapsed state;
  explicitly opening a drawing still reveals its ancestor folders.
- [ ] Repeat while the app is running. Each external launch can retain its own
  window and scene without a port conflict or replacing another window's drawing.
  Multiple picker/activation requests in one window must not duplicate Temporary rows.
- [ ] Open a file already in My Files or Linked Storage; use its existing folder
  entry rather than creating a Temporary duplicate. Expand every ancestor and
  select the file, including an unindexed nested folder or one created since the
  cached parent scan. Reopen the same drawing after collapsing its branch; reveal
  it without reloading the canvas. With folders-only navigation, select its parent.
- [ ] Back from a Temporary drawing returns to Temporary. Edit and save in place;
  Close/Ctrl+W/Close all remove entries without deleting source files. Close a
  pending file before the renderer starts and verify it does not reopen later.
- [ ] Save to My Files copies the drawing into the default group and preserves
  its original. Closing one entry leaves the other entries intact.
- [ ] Invalid files and canvas startup failure display an error instead of an
  empty disabled canvas. The explicit opening queue waits for renderer readiness.

## Nine-item repair checks — 2026-11-15

Current results: Domain 206, Storage 193 and Canvas 204 tests passed (603 total),
plus 90 Viewer/insert JavaScript tests. The x64 Debug and Release native builds
passed with zero warnings/errors. The standard Debug executable under
`Windows/src/ExcalidrawZ.App/bin/x64/Debug/net10.0-windows10.0.26100.0/` is updated;
Release was verified in `obj/ParityReleaseVerify/`, without installing a package.
See [the per-item status](PARITY-REVIEW.md).

Run controlled native diagnostics against the isolated x64 Debug output:

```powershell
pwsh -NoProfile -File Windows/scripts/Test-NativeParity.ps1
pwsh -NoProfile -File Windows/scripts/Test-ExternalFileOpen.ps1 -BuildDirectory Windows/src/ExcalidrawZ.App/obj/ParityVerify
```

Both passed after these repairs. The first traverses the production WTS callback
with synthetic lock/unlock notifications, checks native Trash/conflict controls
at 360/800 DIP in light/dark, invokes Viewer expand/quick-color buttons and
verifies annotation border/eight-handle hit targets. The second uses real core
WebViews through the production Viewer relay, verifies increments/core pointer,
switches source scenes and falls back after disconnect; it also retains external
open/sidebar and annotation insertion checks. `foregroundUnchanged` was true.
They do not open MainWindow, use real documents/accounts, capture the desktop or
write the clipboard. Run outside the restricted process sandbox if WinUI cannot
reach OnLaunched; the helper must not be mistaken for an interactive app test.

Remaining interactive acceptance (developer-operated, no computer-use):

- [ ] Unlock a drawing/conversation, lock/disconnect Windows and return. No
  private scene/history/AI/Viewer should remain visible; fresh Hello/key is
  required. Exercise ten minutes of app inactivity while using another app,
  pending encrypted saves and save failure/retry without discarding edits.
- [ ] Archive skipped/included locked drawings through the actual destination
  picker/Hello controls; compare logical renamed groups and decrypted output.
- [ ] Drag/move all eight live annotation handles on mixed-DPI monitors; keep
  marks/undo visible and verify full/area toggles and saved crop coordinates.
- [ ] Verify local backup sources, missing/unlinked sources and hydration/error
  behavior on Windows storage. Offline/reparse files are skipped explicitly.
- [ ] Open two real editors and Viewer; activate each, close the originating
  editor, move Viewer between monitors, collapse controls and choose quick colors.
- [ ] Trash/restore files and folders with history/notes/custom order; occupied
  paths must preserve both drawings. Permanent deletion must affect only the
  discarded item's unreferenced snapshots.
- [ ] Produce a real provider conflict; cancel, restart, compare, choose either
  version/deletion, and change a version mid-review to confirm revalidation.
  Existing folder content must remain visible during sync.
- [ ] Item 9: the original resources are supplied and verified; finish the
  remaining native handler and Scheme/BYOK routing alignment, then test with
  live AI/MCP clients. Passing source-resource loader tests does not complete or
  activate the feature.

Supplement checks (same date): Storage 200 and Canvas 205 tests passed, plus
92 JavaScript tests. The optional `OwnerResources` test ran with
`EXCALIDRAWZ_APPLE_CONTRACTS_ROOT` pointing to the native build's
`Config/ToolContracts` directory and verified all four original schemas, the
complete drawing description, 28 original MCP tool definitions, instructions
and readme. Without an owner bundle that one test is explicitly inconclusive;
the portable fixture tests remain independent of private files.
The native WebView check now sends production `canvas.navigate` requests through
the validated bridge, sets the actual core camera and restores it before the
existing Viewer tests. It passed without changing the foreground window.

## My Files catalog

Recently Deleted page follow-up (2026-11-16): the macOS string catalog uses
`Delete` for ordinary file/folder context commands, `Recover` /
`Delete permanently` for deleted files, and `Empty` in the deleted-group menu
(`Empty Trash` on its destructive confirmation). Page naming is independent of
these action labels. Windows now uses those labels and the shared
`FileHomeItemView` card presentation, with the file home's heading/overflow and
adaptive grid. The bespoke list, introductory paragraph and bottom action bar
were removed. Native extended selection, selection-aware context menus,
Ctrl+A/Delete and busy-state protection support single/batch recovery and
permanent deletion. Cover generation reads retained Trash bytes through the
existing preview/cache pipeline; source paths are resolved from live catalog
entries, so restored, purged and unknown entries cannot be previewed as Trash.
The targeted catalog tests passed (18). Native checks exercise loaded shared
cards, extended selection, single/batch menu dispatch and retained selection in
light/dark at 360/800 DIP. The isolated real-core check additionally deletes a
synthetic drawing, renders its retained bytes, checks that decoded preview
pixels contain actual drawing variation, updates the shared cover model and
recovers the file (`deletedCardCoverVerified: true`). No user files or desktop
capture are used. A pre-existing Viewer diagnostic race was corrected by
waiting for the pointer to become ready before comparing a stale-session frame.
The shared card now uses compiled bindings for name, subtitle, cover and sync
state; its input mode uses a dependency-property callback. Native checks verify
that deleted cards leave pointer/tab input to the grid and display both initial
names and later metadata/cover updates, preserving the ordinary cards' default
interactive mode.

- [ ] Compare ordinary file-home and Recently Deleted card dimensions, cover
  and caption alignment in light/dark and narrow/wide windows. Selecting cards
  must not trigger the ordinary file-card open action.
- [ ] Right-click an unselected card, then a selected card among a Ctrl/Shift
  multi-selection. Recover/permanent-delete must target exactly those selected
  identities; a refresh must retain surviving selected cards and their covers.
- [ ] Use the header's More > Empty command; Cancel preserves every item.
  Permanent deletion uses the existing native danger/Cancel confirmation.

Sidebar repair (2026-11-16): the app-managed deleted-items entry is named
**Recently Deleted**, is the final child of My Files, and is hidden when empty,
matching the macOS `DatabaseGroupsListView` / `GroupRepository` behavior. Removing
or restoring its last item returns to Home. Local/linked external deletion still
uses Windows Recycle Bin. My Files and Linked Storage use
`ExpandsOnRowInvoke`; invoking either section toggles expansion without selecting
it or firing navigation. Ordinary folders retain independent row navigation and
chevron expansion; child buttons are independent input targets. Both headers
are keyboard-focusable. The offscreen native sidebar check passed with
`sectionRowTogglesExpansion: true`, retained file selection, and unchanged normal
folder/chevron behavior; light/dark 360/800-DIP native layout checks also passed.

- [ ] With real files, delete a My Files item and confirm Recently Deleted
  appears last inside My Files. Change folder sort/order, rename a group and
  restart; its row must remain last and expandable only via its parent section.
  Restore/delete the final item and confirm the entry hides and Home is selected.
- [ ] Click both section titles and chevrons repeatedly while a drawing or
  folder is open; retain the page and selected item. Use Enter/Space and both
  `+` buttons; the add action must not also toggle the section. Ordinary folders
  should still open on their row and expand/collapse only through the chevron.

`LibraryCatalogTests` uses isolated temporary libraries; it does not migrate the
developer's live data. Coverage includes unchanged drawing bytes, restart-stable
UUIDs and parent relationships, one-time legacy imports, default-group aliases,
custom ranks, nested/case-only moves, interrupted move recovery, deleted-path
reuse, imported/restored copies, linked-storage metadata transfers, unsupported
or corrupt databases, and encrypted catalog metadata during interrupted key
rotation. Startup defers catalog initialization while that rotation is pending.

- [ ] Open an existing library: names, folders, drawings, history and presentation
  settings should remain; no content files should be moved or rewritten.
- [ ] Rename/move a file and a group; verify history, slide notes and custom order
  follow them. Rename the active file without losing its cover or reopening it.
- [ ] Open a drawing in a nested group, go Back to its file list (and separately
  Home), then rename its parent group. Stay on that page with the same sidebar
  selection. Reopen the drawing explicitly and verify its contents and undo state
  are retained and further edits save only under the new group path. Renaming the
  parent while the canvas is visible must also keep its scene without reloading.
- [ ] Restart after renaming the default group; New file still uses that group.
- [ ] Delete a drawing and create another at its former path; the new drawing
  must have independent history and presentation settings.
- [ ] Lock a file, rotate the recovery key and restart; unlock and read its
  checkpoints and speaker notes with the new key.

## Presentation

Automated coverage: `PresentationTests`, `PresentationPlaybackInputTests`, `PresentationConfigurationStoreTests`,
`CanvasPresentationBridgeTests`, and `canvas-insert-bridge.test.cjs`.
Version 1 page configurations are saved separately from drawing content. My Files
entries live in `library/catalog.sqlite3`, keyed by stable drawing UUID; external
files and rooms retain atomic writes in `presentation/configurations.json`.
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
