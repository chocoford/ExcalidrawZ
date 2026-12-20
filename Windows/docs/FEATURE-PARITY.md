# Windows feature parity

Scope: the missing-feature inventory agreed on 2026-11-08. Keep native Windows
chrome, top-right sheet close buttons and existing Free entitlement checks.
Purchase integration remains deferred. A visible entry is not completion.

## Delivery order and acceptance

1. File interoperability: clipboard image to a persisted drawing; import editable
   PNG/SVG scenes without modifying the source image; malformed-image tests.
2. Desktop tools: direct printer selection, a live read-only second-display
   viewer, desktop annotation and capture, with independent window lifetimes.
3. Library administration: media inventory/cleanup, dated consistent backups and
   restore, imported canvas fonts, folder presentation and contextual tips.
4. Security: compatible EDZENC envelopes, recovery key creation/recovery/rotation,
   OS-protected local keys, locked-file access checks across all consumers.
5. Cloud storage: provider-neutral identities, credentials, browser, conditional
   writes/conflicts, offline/retry handling, OneDrive/Dropbox/WebDAV adapters.
   Windows OAuth registrations are required for external authorization.
6. Cross-device My Files: synchronization and migration remain deferred. The
   2026-11-09 scope is a Coming soon setup sheet for OneDrive, Dropbox and iCloud
   Drive, with a disabled sync switch. Do not claim CloudKit parity because a
   sync directory can be linked.
7. AI: reuse the macOS backend contract for identity, credits, streaming chat,
   attachments, proposals/tools and checkpoints; expose insertion generation.
   The native MCP service must support the same Basic/Optimized contracts.
8. Validate every delivered flow, update SETTINGS-PARITY.md, then describe the
   native resource and shared-catalog localization approach separately.

## External dependencies

- The ignored Windows Secrets.json now contains collaboration configuration,
  cloud app identifiers/native callbacks and the known AI service address.
  Windows AI identity remains unconfigured. Never put private endpoints or
  credentials in tracked files. Provider console setup and live service
  verification remain required; see `PRIVATE-SERVICES.md`.
- Store packaging, signing, purchases and translation rollout are separate from
  this feature batch; existing safeguards remain in effect.

## Current implementation, not parity sign-off

The [source review](PARITY-REVIEW.md) records the 2026-11-14 gaps and their
2026-11-15 implementation/verification. Items 1–8 are implemented and checked
with controlled fixtures. For item 9, the owner's original resources are now
imported and the newer `origin/dev`
source is available; execution/routing alignment remains ongoing. The inventory
is not manual visual or live-service acceptance.

| Inventory area | Implementation and acceptance boundary |
| --- | --- |
| Clipboard / image scenes | Persist a clipboard bitmap as a drawing; decode PNG/SVG embedded scenes into editable imports while preserving source images. Picker routes are wired. |
| Print / viewer | PDF export can open WebView2's system print UI. An independent read-only vector viewer streams scene changes on animation frames, with versioned element/resource increments and bounded acknowledgements; it does not poll 250ms snapshots. It uses the same core collaborator cursor, pressed state and laser renderer as macOS. Startup waits for core readiness and the first painted scene; Home/document switching shows explicit waiting/connecting state. An independent app-wide process uses same-user named pipes and the native WebView bridge, follows the most recently active editor, and survives editor closure. Compact/expanded controls offer the five Mac quick colors and custom color, and persist camera following, pointer visibility and color; holding the camera enables independent Viewer pan/zoom. The viewer can be moved to another display. |
| Screen tools | Full-monitor/region capture and isolated borderless annotation. Its independent opaque two-row toolbar follows the macOS tool order/shortcuts, with selected/locked states, drawing properties, clear, live/freeze toggle and unified Save/Options. Position is draggable and persisted per display. Region annotation keeps the screen-sized toolbar host, masks the outside, permits live border/eight-handle resizing with marks visible, and embeds/exports only cropped screen pixels. New drawing/Clipboard/custom-location saves support editable Raw, PNG and JPEG, with per-destination quality/format preferences. Clipboard data survives annotation closure; app exit awaits publication/persistence and retries an exhausted background Flush before releasing sources, while prolonged contention keeps the app open. Defaults to a transparent live desktop overlay with the laser tool. Freeze captures an independent native background; Resume removes it without modifying marks, camera or undo history. Capture excludes the overlay through DWM without hiding/reopening it. Saving captures the live desktop or reuses the frozen image and composes a separate editable/bitmap export. Startup waits for canvas and XAML paint; preparation errors identify the failed stage. Annotation initialization bypasses the optional media-cache startup race. Existing-drawing saves use the same core preparation/insertion helpers as macOS: marked frames, four-column tiling, regenerated IDs and resources, original target preferences, protected writes, history and cover refresh. A native in-app picker (with Browse), five recent targets and stable managed-file identities retain destinations across renames. Full-screen/area scope can be changed during annotation without clearing marks or undo. |
| Media | Embedded image inventory, references/save/open source, cleanup with a backup and undo-reference preservation. Locked files are excluded. |
| Backups | Manual and daily My Files backups, presentation metadata, hashes, preview, restore copy, ZIP export, location and delete. Originals are preserved. Linked local folders, non-drawing local files and the macOS daily/monthly/yearly retention tiers are included. Offline/reparse files are skipped; disconnected sources restore into a separate My Files folder. |
| Security | Mac EDZENC/HKDF/AES-GCM envelopes, Windows Credential Manager, Hello/recovery unlock, manual re-lock, file/conversation protection, related history/notes/backups, key rotation and replacement. Pending file locks and staged key rotations resume at startup. Session-lock/disconnect and ten-minute app idle revoke access, immediately cover private surfaces, flush encrypted writes, and clear cached keys/plaintext. Fresh authentication is required to unlock. Replacing a lost key does not recover undecryptable content. |
| Fonts / folder style / tips | Installed-font additions registered with core; tree/disclosure presentation; persisted contextual-tip dismissals, one tip per session. |
| Cloud providers | OneDrive, Dropbox and WebDAV, public-client PKCE with native protocol callbacks, original-window activation, cancellation/retry sheet, native folder picker, credentials, persistent offline workspace index, conditional uploads, durable pending conflicts with local/cloud comparison and revalidated version/deletion choice, reconnect/disconnect and retry backoff. Folder home displays child folders for managed and linked storage, with stable cards and folder navigation/context menus. Actual transfer/pending/error/offline status appears on sidebar rows, cards, folder headers, account settings and the canvas; ordinary revision checks stay quiet. Folder-only changes refresh loaded subfolder indices. Full connected drawing subtree is cached; transfers use indeterminate indicators, not byte percentages. Native UI/live account acceptance remains required. |
| AI | Native streamed conversations, history/locks, model access filtering, credits/activity, images/canvas, permission-separated tools, edits/checkpoints/revert, pop-out and formula generation. No-config welcome stays Coming soon. The pinned web-search wire contract is implemented; the owner-provided original schemas are included in builds, with read_file and navigation repairs verified. Remaining native-tool and Scheme/BYOK routing work keeps activation gated; Windows backend identity is also outstanding. |
| MCP | Loopback HTTP JSON-RPC, four Basic tools with independent proposal windows/checkpoints and editable guide. Optimized routes reuse native permissions, snapshots and checkpoints and remain paid-entitlement-gated. The original Apple schema/instruction resources are now supplied and hash-checked; complete native executor parity remains ongoing. |
| My Files cross-device sync | Coming soon setup sheet from Settings > General > My Files and the My Files context menu. Native provider selection (OneDrive, Dropbox, iCloud Drive), top-right close and disabled sync/activation controls. Selection is temporary and performs no discovery, authorization, folder creation, migration or synchronization. The engine and initial/existing-library merge remain deferred. |

## Checks and remaining verification

- The nine-item repair status and per-item evidence are in `PARITY-REVIEW.md`.
  Archive includes explicitly unlocked drawings and logical names; the live
  annotation region is editable; backups include linked folders and retention;
  Viewer follows editors independently; My Files Trash restores metadata; cloud
  conflicts have comparison/choice/revalidation. Automatic relock covers private
  surfaces before flushing encrypted saves. Interactive hardware/account checks
  and complete AI/MCP executor/routing behavior remain acceptance boundaries.

- External opening supports drawing files (existing location or Temporary),
  `.excalidrawlib` import confirmation, plain/embedded-scene images converted to
  session drawings without changing the source, and native collaboration links.
  Native invitation callbacks are registered for unpackaged and MSIX builds;
  copied invitations use the macOS-compatible native format. Image associations
  advertise Open with support without replacing the user's default image app.
- Isolated native checks cover core annotation preparation, repeated insertion,
  camera/resource preservation, encrypted target writes, PNG/SVG source
  preservation, multi-window canvases and existing sidebar/Viewer behavior.
  Interactive picker, save-range and installed package acceptance remain manual.

- 2026-11-15: Storage: 193 tests; Domain: 206; Canvas: 204;
  Viewer and insert/bridge JavaScript: 90.
  All passed. Regression coverage includes malformed scene payloads, source
  preservation, backup corruption, encrypted saves/restore, interrupted locks,
  interrupted key rotation, nested metadata, LLM wire/tool handling, private IP
  rejection, free MCP gating, HTTP request framing/origin restrictions, cloud
  conflicts and corrupt indices, atomic scene batches and stale canvas contexts.
  OAuth coverage includes real named-pipe routing, per-request isolation,
  cancellation/replay, malformed callbacks, PKCE code exchange, native URI
  spelling, token refresh, HTTP timeout recovery and explicit loopback fallback.
  Callback and token failures retain bounded provider diagnostics with sensitive
  values redacted. Tests distinguish stages and preserve encoded Microsoft codes
  across pipe relay; live account authorization still requires Windows acceptance.
  Sync coverage includes in-flight download/upload indicators, quiet revision
  checks, offline/failure recovery, descendant status aggregation, saves during
  upload retaining their pending state, and folder-only add/remove detection.
- x64 Debug native build: passed, zero warnings/errors. Canvas bundles validate.
- Only synthetic offscreen native diagnostics were launched; foreground state
  stayed unchanged, and no user documents or desktop pixels were accessed. Native UI,
  multi-monitor/DPI, global shortcut collisions, Windows Hello, actual printers
  and clipboard interaction still require developer acceptance on Windows.
- Cloud and AI tests use controlled transports, not live customer accounts.
  Required owner input and follow-up cases are in `PRIVATE-SERVICES.md`.
- Localization status/proposed shared-catalog pipeline is in `LOCALIZATION.md`.
- Changes are uncommitted for review; purchases and entitlement verification
  remain deferred and production access remains Free.
