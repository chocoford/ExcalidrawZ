(() => {
  const protocolVersion = 1;
  const sceneKeys = new Set(["elements", "appState", "files"]);
  let coreReady = false;
  let hasDocument = false;
  let isApplyingDocument = false;
  let shouldHandleKeyboard = true;
  let documentMetadata = {};
  let loadedFileId = null;
  const snapshotRequests = new Map();
  const systemThemeQuery = window.matchMedia("(prefers-color-scheme: dark)");
  let followsSystemTheme = false;
  const toolbarActions = {
    selection: "V",
    rectangle: "R",
    diamond: "D",
    ellipse: "O",
    arrow: "A",
    line: "L",
    freedraw: "P",
    text: "T",
    image: "9",
    eraser: "E",
    laser: "K",
    hand: "H",
    frame: "F",
    embeddable: "webEmbed",
    magicframe: "wireframe",
    lasso: "lasso",
  };

  const post = (event, payload = {}, correlationId) => {
    const message = {
      protocolVersion,
      messageId: crypto.randomUUID(),
      event,
      payload,
    };
    if (correlationId) {
      message.correlationId = correlationId;
    }
    window.chrome?.webview?.postMessage(message);
  };

  const applySystemTheme = () => {
    if (!followsSystemTheme) {
      return;
    }
    const helper = window.excalidrawZHelper;
    if (helper) {
      helper.toggleColorTheme(systemThemeQuery.matches ? "dark" : "light");
    }
  };

  systemThemeQuery.addEventListener("change", applySystemTheme);

  const handleCoreMessage = (message) => {
    if (!message || typeof message !== "object") {
      return;
    }

    if (message.event === "onload") {
      coreReady = true;
      post("canvas.ready", {
        runtime: "ExcalidrawZ-core",
        capabilities: [
          "document.open",
          "document.requestSnapshot",
          "document.snapshotStream",
          "document.requestPreview",
          "canvas.setTheme",
          "canvas.setTool",
          "canvas.toggleToolLock",
          "canvas.keyboardAction",
          "images",
        ],
      });
      return;
    }

    if (message.event === "onFocus") {
      shouldHandleKeyboard = false;
      return;
    }

    if (message.event === "onBlur") {
      shouldHandleKeyboard = true;
      return;
    }

    if (message.event === "onStateChanged" && hasDocument && !isApplyingDocument) {
      const state = message.data?.data;
      if (state?.dirty || state?.contentDirty || state?.appStateDirty) {
        post("document.changed", {
          fileId: loadedFileId,
          isDirty: true,
          revision: Number.isInteger(state.revision) ? state.revision : null,
          contentDirty: typeof state.contentDirty === "boolean"
            ? state.contentDirty
            : null,
          appStateDirty: typeof state.appStateDirty === "boolean"
            ? state.appStateDirty
            : null,
          appState: state.appState && typeof state.appState === "object"
            ? state.appState
            : null,
        });
      }
      return;
    }

    if (
      typeof message.event === "string" &&
      message.event.startsWith("currentFileSaveStream")
    ) {
      const data = message.data;
      const streamId = data?.streamId;
      const request = typeof streamId === "string"
        ? snapshotRequests.get(streamId)
        : null;
      if (!request) {
        return;
      }

      switch (message.event) {
        case "currentFileSaveStreamStarted":
          post("document.snapshotStreamStarted", {
            ...data,
            fileId: request.fileId,
          });
          break;
        case "currentFileSaveStreamChunk":
          post("document.snapshotStreamChunk", data);
          break;
        case "currentFileSaveStreamFinished":
          post("document.snapshotStreamFinished", {
            ...data,
            fileId: request.fileId,
          });
          snapshotRequests.delete(streamId);
          break;
        case "currentFileSaveStreamFailed":
          post("document.snapshotStreamFailed", {
            streamId,
            message: data?.message ?? data?.error ?? "Snapshot stream failed.",
          });
          snapshotRequests.delete(streamId);
          break;
      }
      return;
    }

    if (message.event === "didSetActiveTool") {
      const tool = message.data?.type;
      if (typeof tool === "string" && toolbarActions[tool]) {
        post("canvas.toolChanged", { tool });
      }
      return;
    }

    if (message.event === "didToggleToolLock" && typeof message.data === "boolean") {
      post("canvas.toolLockChanged", { isLocked: message.data });
    }
  };

  const existingWebkit = window.webkit ?? {};
  const existingHandlers = existingWebkit.messageHandlers ?? {};
  window.webkit = {
    ...existingWebkit,
    messageHandlers: {
      ...existingHandlers,
      excalidrawZ: { postMessage: handleCoreMessage },
    },
  };

  const fixedToolKeys = new Set([
    "e", "v", "r", "d", "o", "a", "l", "p", "t", "k", "f", "h", "q",
  ]);

  const isTextEntryTarget = (target) => {
    if (!(target instanceof Element)) {
      return false;
    }
    return Boolean(target.closest(
      'input, textarea, select, [contenteditable=""], [contenteditable="true"], [role="textbox"]',
    ));
  };

  const keyboardActionKey = (event) => {
    if (/^[0-9]$/.test(event.key)) {
      return event.key;
    }
    if (fixedToolKeys.has(event.key)) {
      return event.key;
    }
    if (event.key === " ") {
      return "space";
    }
    if (event.key === "Escape") {
      return "escape";
    }
    return null;
  };

  window.addEventListener("keydown", (event) => {
    if (
      !coreReady ||
      !hasDocument ||
      !shouldHandleKeyboard ||
      event.defaultPrevented ||
      event.repeat ||
      event.isComposing ||
      event.ctrlKey ||
      event.altKey ||
      event.metaKey ||
      isTextEntryTarget(event.target)
    ) {
      return;
    }

    const key = keyboardActionKey(event);
    if (!key) {
      return;
    }

    event.preventDefault();
    event.stopImmediatePropagation();
    post("canvas.keyboardAction", { key });
  }, true);

  const isBridgeMessage = (message) =>
    message &&
    typeof message === "object" &&
    message.protocolVersion === protocolVersion &&
    typeof message.messageId === "string" &&
    typeof message.event === "string" &&
    message.payload &&
    typeof message.payload === "object";

  const retainMetadata = (document) =>
    Object.fromEntries(
      Object.entries(document).filter(([key]) => !sceneKeys.has(key)),
    );

  const receive = async (message) => {
    if (!coreReady || !isBridgeMessage(message)) {
      return;
    }

    const helper = window.excalidrawZHelper;
    if (!helper) {
      post("bridge.error", { message: "ExcalidrawZ-core helper is not ready." }, message.messageId);
      return;
    }

    try {
      switch (message.event) {
        case "document.open": {
          const document = message.payload.document;
          const fileId = message.payload.fileId;
          if (!document || typeof document !== "object" || Array.isArray(document)) {
            throw new Error("The document.open payload is invalid.");
          }
          if (typeof fileId !== "string" || !fileId) {
            throw new Error("The document.open fileId is invalid.");
          }

          isApplyingDocument = true;
          const bytes = new TextEncoder().encode(JSON.stringify(document));
          const result = await helper.loadFileBuffer(
            bytes,
            fileId,
            message.messageId,
          );
          if (
            !result ||
            result.fileId !== fileId ||
            result.requestId !== message.messageId
          ) {
            throw new Error("Excalidraw returned an invalid file load acknowledgement.");
          }
          documentMetadata = retainMetadata(document);
          loadedFileId = fileId;
          hasDocument = true;
          post("document.loaded", {
            fileId,
            requestId: result.requestId,
            elementCount: result.elementCount ?? 0,
            durationMs: result.durationMs ?? 0,
          }, message.messageId);
          queueMicrotask(() => {
            isApplyingDocument = false;
          });
          break;
        }

        case "document.requestSnapshot": {
          const { fileId, streamId, chunkSize, includeFiles } = message.payload;
          if (isApplyingDocument || !hasDocument || fileId !== loadedFileId) {
            throw new Error("The requested snapshot does not match the loaded document.");
          }

          if (typeof helper.requestCurrentFileSaveStream === "function") {
            snapshotRequests.set(streamId, { fileId, requestId: message.messageId });
            const acknowledgement = await helper.requestCurrentFileSaveStream({
              streamId,
              chunkSize,
              includeFiles,
            });
            if (acknowledgement?.supported !== false) {
              break;
            }
            snapshotRequests.delete(streamId);
          }

          const snapshot = await helper.getCurrentFileSnapshot();
          const document = {
            ...documentMetadata,
            type: documentMetadata.type ?? "excalidraw",
            version: documentMetadata.version ?? 2,
            source: documentMetadata.source ?? "https://excalidrawz.com",
            elements: snapshot.elements ?? [],
            appState: snapshot.appState ?? {},
            files: includeFiles ? snapshot.files ?? {} : {},
          };
          post("document.snapshot", {
            document,
            fileId,
            revision: Number.isInteger(snapshot.revision) ? snapshot.revision : null,
          }, message.messageId);
          break;
        }

        case "document.requestPreview": {
          const document = message.payload.document;
          if (!document || typeof document !== "object" || Array.isArray(document)) {
            throw new Error("The document.requestPreview payload is invalid.");
          }

          const appState = {
            ...(document.appState ?? {}),
            theme: message.payload.theme,
          };
          const preview = await helper.exportViewportToBlob({
            elements: document.elements ?? [],
            appState,
            files: document.files ?? {},
          });
          post("document.preview", preview, message.messageId);
          break;
        }

        case "canvas.setTheme": {
          const requested = message.payload.theme;
          followsSystemTheme = requested === "system";
          const theme = followsSystemTheme
            ? systemThemeQuery.matches ? "dark" : "light"
            : requested;
          if (theme !== "light" && theme !== "dark") {
            throw new Error("The requested canvas theme is invalid.");
          }
          helper.toggleColorTheme(theme);
          break;
        }

        case "canvas.setTool": {
          const tool = message.payload.tool;
          const action = toolbarActions[tool];
          if (!action) {
            throw new Error(`The canvas tool '${tool}' is not supported.`);
          }
          helper.toggleToolbarAction(action);
          break;
        }

        case "canvas.toggleToolLock": {
          helper.toggleToolbarAction("Q");
          break;
        }

        case "canvas.performKeyboardAction": {
          const key = message.payload.key;
          if (key !== "space" && key !== "escape") {
            throw new Error(`The canvas keyboard action '${key}' is not supported.`);
          }
          helper.toggleToolbarAction(key === "space" ? "Space" : "Escape");
          break;
        }
      }
    } catch (error) {
      isApplyingDocument = false;
      post(
        "bridge.error",
        { message: error instanceof Error ? error.message : String(error) },
        message.messageId,
      );
    }
  };

  window.chrome?.webview?.addEventListener("message", (event) => {
    void receive(event.data);
  });
})();
