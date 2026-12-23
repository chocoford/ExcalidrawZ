# Windows private service configuration

Windows follows the macOS source boundary. Keep live credentials, private
service endpoints, owner-supplied AI/MCP prompts and tool contracts, and
production billing or entitlement configuration outside this repository. The
app's `Config/` directory is ignored apart from the empty
`Secrets.example.json` template. Service-side AI, billing and entitlement
implementations belong in private repositories. The shared repository tracks
client UI, feature gates, and integration code, as it does for macOS.

MSIX builds read the published ignored config and generate native OAuth protocol
declarations in the staged manifest. Long native schemes use the Windows uap10
protocol schema. No client identifiers or callback overrides belong in the
tracked manifest template, and the existing redirect URIs do not need to change.

The real file is `Windows/src/ExcalidrawZ.App/Config/Secrets.json`. It is ignored by Git.
The example contains empty values only. Preserve the existing collaboration
configuration when adding other entries. No private endpoint or credential is
needed for builds or unit tests.

| Entry | Required information |
| --- | --- |
| `COLLAB_URL` | Existing collaboration entry; no change needed. |
| `ONEDRIVE_CLIENT_ID` | A Windows/public-client Microsoft identity application registration, supporting the intended personal/work account types. No client secret. |
| `ONEDRIVE_REDIRECT_URI` | Optional override. Default: `msal<ONEDRIVE_CLIENT_ID>://auth`, matching Entra's native callback preset. |
| `DROPBOX_APP_KEY` | A Dropbox app registration with PKCE and access to the intended drawing folders. No app secret. |
| `DROPBOX_REDIRECT_URI` | Optional override. Default: `db-<DROPBOX_APP_KEY>://2/token`, reusing the macOS callback. |
| `GOOGLE_DRIVE_CLIENT_ID`, `GOOGLE_DRIVE_CLIENT_SECRET` | The pair from a Google OAuth client of type **Desktop app**. |
| `AI_BASE_URL` | Already available from the macOS-pinned LLMKit release configuration and reused in the ignored local Windows config. No need for the owner to supply it again. |
| `AI_CLIENT_ID` | Windows/public-client identity registration accepted by that AI service. |
| `AI_AUTH_URL`, `AI_TOKEN_URL` | HTTPS authorization and token endpoints supporting authorization code + PKCE S256 and refresh tokens. |
| `AI_AUTH_SCOPES` | Scopes accepted by the AI identity service. |
| `AI_REDIRECT_URI` | Registered AI callback. Default: `excalidrawz-auth://oauth/ai`. Identity-provider setup is still required. |
| `AI_AGENT_ID` | Domain agent identifier. Default: `excalidraw-canvas`. |
| `AI_GENERATION_MODEL` | Optional allowed model for formula generation. Defaults to the domain agent's default model. |
| `AI_ACCESS_TOKEN` | Optional Debug bearer token for protocol verification before desktop sign-in is available. Release ignores this setting and the MSIX build removes it from the staged copy of the config. It has no effect on Windows entitlements. |

OneDrive requests `offline_access Files.ReadWrite User.Read`. Dropbox requests
`account_info.read files.metadata.read files.content.read files.content.write`
and offline access. Confirm those scopes in the provider registrations.
WebDAV server, user and password are entered in its native connection sheet;
the password and OAuth tokens are stored in Windows Credential Manager.

### Google Drive

1. In the Google Cloud project for ExcalidrawZ, enable the Google Drive API and Google Picker API.
2. Under Google Auth platform > Clients, create a **Desktop app** OAuth client for Windows. Copy `installed.client_id` and `installed.client_secret` from the downloaded client configuration into the two Google entries in the ignored `Secrets.json`.
3. For an external app in Testing, add the Google accounts used for testing under Audience > Test users.

Windows uses the [desktop loopback redirect](https://developers.google.com/identity/protocols/oauth2/native-app#redirect-uri_loopback) with an available local port, so there is no fixed redirect URI to register. The [desktop Picker](https://developers.google.com/workspace/drive/picker/guides/desktop-mobile-picker) uses `drive.file`. If existing files or subfolders are missing after linking a folder, open **Grant access…** in the linked folder and select those items in Google Picker.

## Canonical AI and Optimized MCP contracts

The macOS source references original schema/description resources excluded from
Git. The owner supplied the 2026-11-15 supplement (base
`a8ebbe9a71a90ceee0548feaf0d916ef23b75435`); all 30 originals passed their manifest
hashes. Nine runtime resources are now imported verbatim into the ignored
`Config/ToolContracts/Apple/` tree and included in the build output. Do not
substitute the simplified native catalog or synthetic fixtures and claim parity.

The original `ReadFileToolSchema.json`,
`AdjustElementsToolSchema.json` / `AdjustElementsToolDescription.md`,
`InsertMathToolSchema.json`, `NavigateCanvasToolSchema.json`, and the Optimized
MCP schemas/instructions referenced by the Apple registry are present in that
supplement. At the owner's direction `origin/dev` was fetched to `1f3169a`
(3.0.0 build 120); its Scheme/Basic BYOK/Optimized BYOK Swift source is now
available for comparison. The supplement's exact `a8ebbe9a` object is not in
that branch, so keep resource provenance separate from source provenance.
The current working branch/Windows changes were preserved. `read_file` and
the seven navigation actions are now aligned to the shared Apple tool sources;
the rest of the executable registry and newer routing remain under alignment.
Original resources alone are not evidence that the complete AI feature works.

Reimport with the following command:

```powershell
pwsh -NoProfile -File Windows/scripts/Import-AiChatSupplement.ps1 -PackagePath <unpacked-supplement>
```

The script verifies all
manifest entries before copying, preserves customized output instead of
overwriting it, and imports only four AI schemas, the drawing description and
four Optimized MCP assets. `AppleAiToolResources` validates provenance and hashes
and loads original names/nested references; it does not turn an unimplemented
handler into an advertised tool. AIChat's platform server prompts are not
reassembled from the prompt-source snapshot, and author-only sync scripts are
not executed or packaged. MCP Optimized resources remain separate from AIChat
Optimized BYOK.

The loader/copy boundary is the ignored `Windows/src/ExcalidrawZ.App/Config/ToolContracts/`
directory. Optimized MCP loads the original schemas, descriptions, server
instructions and guide directly from the verified `Apple/` tree. Only tools
registered in the Windows runtime are advertised. AI Chat separately accepts
`macos-ai-tools.json` (full tool array using `parameters`). Build/publish copies
supplied assets to the same relative output directory. The folder stays untracked.

Basic BYOK uses the verified `Apple/` resources and connects directly to the
model provider. It works without Windows AI identity configuration. Platform
Scheme conversations and Optimized BYOK require the full `macos-ai-tools.json`
registry and Windows AI identity configuration. Optimized BYOK and Optimized
MCP require Starter or higher. `web_search` independently follows
the pinned LLMKit implementation: POST `/tools/web-search`, `{arguments: query}`,
direct `{result, creditsUsed?, costUSD?}` response. Protocol tests do not establish
live identity, billing or complete agent/tool parity.

## Register or reuse cloud applications

Existing macOS registrations can be reused if they support the required account
types, public clients and scopes. Preserve the macOS redirect URIs; add the
Windows OneDrive callback and reuse the Dropbox callback. There is no need to
rotate the existing app identifiers.
The Apple Dropbox configuration reads its app key from the `db-<APP_KEY>` URL
scheme in Info.plist. OneDrive reads `ONEDRIVE_CLIENT_ID` from the untracked
Secrets.plist. Copy only the identifiers needed by Windows, not the whole Apple
private configuration file.

### OneDrive

1. Open the [Microsoft Entra admin center](https://entra.microsoft.com/), then
   Entra ID > App registrations. Select the existing app, or create one.
2. For this public app's current `/common` authority and intended personal/work
   accounts, select **Any Entra ID tenant + Personal Microsoft accounts**.
3. In Authentication, add **Mobile and desktop applications**, with the redirect
   `msal<application-client-id>://auth`. Keep the existing Apple
   platform/callback entries. The same application/client ID can be used by both
   platforms; the actual Apple value is in its untracked Secrets.plist and is
   not available in this checkout for a direct comparison.
   If the platform sheet shows three suggested URI checkboxes, select the third,
   **`msal<client-id>://auth` (MSAL only)**, and save. Windows now uses this native
   callback instead of the earlier localhost callback. Authorization is code +
   PKCE; a client secret is not used. Preserve the URI without a trailing slash
   when supplying an explicit override.
   **Allow public client flows** can remain **No** for this authorization-code
   + PKCE implementation. Its Mobile and desktop redirect registration already
   identifies it as a public client. The advanced toggle is used for flows such
   as device code, ROPC and integrated Windows authentication that do not supply a
   redirect URI. It is on the main Authentication page under Advanced settings,
   outside the Add platform/Redirect URI sheet.
4. Under API permissions, add Microsoft Graph **Delegated permissions**:
   `Files.ReadWrite` and `User.Read`. The client also requests `offline_access`
   during sign-in for refresh tokens.
5. Copy **Application (client) ID** from Overview into `ONEDRIVE_CLIENT_ID` in
   the local Windows Secrets.json. No client secret is required.

References: [application registration](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app),
[desktop configuration](https://learn.microsoft.com/en-us/entra/identity-platform/scenario-desktop-app-registration),
[public-client classification](https://learn.microsoft.com/en-us/troubleshoot/entra/entra-id/app-integration/confidential-client-application-authentication-error-aadsts7000218#how-microsoft-entra-id-determines-the-client-type),
[loopback redirect matching](https://learn.microsoft.com/en-us/entra/identity-platform/reply-url#localhost-exceptions).

### Dropbox

1. Open the [Dropbox App Console](https://www.dropbox.com/developers/apps), then
   select the existing macOS application. If creating a new application, use
   scoped access; **Full Dropbox** is needed to browse arbitrary user folders.
   **App folder** limits browsing to the app's dedicated folder.
2. Under Settings > OAuth 2, keep **Allow public clients (Implicit Grant & PKCE)**
   set to Allow. Windows uses `db-<APP_KEY>://2/token`, following the same native
   callback convention as macOS. The previous Windows localhost callback is no
   longer used unless explicitly selected as a development override.
   The implemented flow uses authorization code + PKCE S256, not implicit grant.
3. Under Permissions, select `account_info.read`, `files.metadata.read`,
   `files.content.read`, `files.content.write` and submit the changes.
4. Copy **App key** from Settings into `DROPBOX_APP_KEY` in the local Windows
   Secrets.json. An App secret or generated account access token is not needed.
5. A development app can first be tested with its owner account. Public rollout
   is subject to Dropbox's development-user and production-approval rules.

References: [OAuth and public-client settings](https://docs.dropboxapi.com/dropbox-api/docs/oauth),
[content access and production rules](https://www.dropbox.com/developers/reference/developer-guide).

### Apply locally

Merge these entries into the existing Secrets.json; do not replace or erase its
existing collaboration entry. Empty redirect overrides use the native defaults
derived from the app identifiers. Replace any previous explicit localhost values
with empty strings to enable those defaults.

```json
{
  "ONEDRIVE_CLIENT_ID": "your-application-client-id",
  "ONEDRIVE_REDIRECT_URI": "",
  "DROPBOX_APP_KEY": "your-dropbox-app-key",
  "DROPBOX_REDIRECT_URI": ""
}
```

Build again so the project copies the updated Config/Secrets.json to the output,
then restart the app and connect through Settings > Connected accounts.
Console callback/permission changes are required even when the local identifier
is already present. Do not publish or commit the real private configuration.

### Native callback lifecycle

The unpackaged desktop app registers its configured URI schemes per user at
startup and checks registration again before sign-in. No administrator or manual
registry step is required. MSIX distribution will need equivalent protocol
entries in its package manifest; the current project is unpackaged.

Authorization opens in the default browser. Windows/browser policy may show an
**Open ExcalidrawZ** confirmation. The callback is forwarded over a same-user
named pipe to the process that owns the pending request, then its original
window is activated. The callback launch exits before creating a second editor.
No PKCE verifier is sent between processes or persisted. Each request verifies
the callback URI and state and accepts its code once. A cancelled, replayed or
expired link cannot finish a replacement request. If the original process has
exited, the app opens with guidance to connect again. The native connection sheet
supports cancellation and retry after browser, network or timeout failures.

The browser tab is not forcibly closed. The app keeps localhost callbacks as
explicit development overrides, such as `http://localhost:43917/oauth/callback`
(`43918` for AI). Register the exact override with the provider first; Dropbox
also matches port and path. This fallback uses the same PKCE and callback checks.

If sign-in returns to the app but the connection fails, open **Details** in the
connection sheet and use **Copy details**. The diagnostics distinguish an error
returned in the authorization callback from an error exchanging its code for a
token. Provider error codes and bounded error descriptions are retained; raw
callback URLs, pending state, authorization codes, PKCE verifiers and refresh
tokens are omitted/redacted. Details reset on retry and are not logged to disk.
Successful browser sign-in alone does not establish whether application consent
or token issuance succeeded. Do not guess the registration change from a generic
failure message; use the actual provider diagnostics first.

Reference: [Windows App SDK protocol activation](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-rich-activation).

## AI backend work to confirm

The production service address is known. It comes from `LLMNetworking` in the
LLMKit revision pinned by the Apple project's Package.resolved. Keep the literal
address in the ignored local config, not in this document or tracked sources.
The outstanding integration is Windows identity, not service-address discovery.
Setting only the known service address keeps the native welcome in Coming soon
until Windows sign-in configuration or a development verification token is
available.

The macOS LLMKit code uses Apple DeviceCheck/App Store identity. Windows cannot
reuse those credentials. The desktop identity service must issue a bearer token
accepted by LLMServer, or provide a documented Windows exchange to adapt instead
of the generic public-client OAuth flow above. A base URL alone cannot complete
sign-in.

The implemented routes are `GET auth`, `GET credits`,
`GET credits/transactions`, `GET domain-agents/config/{id}`, `POST chat` and
`POST chat/stream`. Messages, cumulative/delta SSE chunks, tool calls and credits
follow the LLMKit/LLMCore contracts. The server supplies the chat agent's prompt.
The owner-provided supplement already contains the private Optimized MCP
schemas and instructions. The Windows AI Chat prompt bundle and tool registry
are assembled separately from those MCP resources.

## Verification after configuration

Test sign-in, cancellation, token refresh and revocation; select a folder; edit
offline, reconnect and cause a two-client edit conflict; rename, move and delete
both locally and remotely. Cloud synchronization currently materializes the
connected drawing subtree, capped at 10,000 entries. It does not provide My Files
cross-device synchronization. Servers without usable version tags preserve
conflicts conservatively rather than force an unconditional overwrite.

For AI, verify account/credits/activity, allowed models, streamed text, image and
canvas attachments, read-only mode, explicitly enabled edits and file access,
formula generation, stop/retry, encrypted history and checkpoint restore. Verify
Optimized MCP against real clients using a Windows build with a paid entitlement. Runtime
tool calls and model selection must retain the Free plan restrictions until a
real entitlement provider is implemented. Purchases remain Coming soon.
