(() => {
  const protocolVersion = 1;
  const sceneKeys = new Set(["elements", "appState", "files"]);
  const isScreenAnnotation = /(?:^\?|&)screenAnnotation=1(?:&|$)/.test(location.search ?? "");
  if (isScreenAnnotation) {
    // Match the macOS annotation surface; ordinary drawings and proposals keep their UI.
    const hideEditorChrome = () => {
      const style = document.createElement("style");
      style.textContent = `
        .excalidraw .App-menu_top,
        .excalidraw .App-menu_top__left,
        .excalidraw .App-menu_top__right,
        .excalidraw .App-menu__left,
        .excalidraw .App-bottom-bar,
        .excalidraw .layer-ui__wrapper__top-right,
        .excalidraw .layer-ui__wrapper__footer,
        .excalidraw .welcome-screen-center { display: none !important; }
      `;
      document.head.appendChild(style);
    };
    if (document.head) hideEditorChrome();
    else document.addEventListener("DOMContentLoaded", hideEditorChrome, { once: true });
  }
  let coreReady = false;
  let hasDocument = false;
  let readOnlyDocument = false;
  let isApplyingDocument = false;
  let shouldHandleKeyboard = true;
  let documentMetadata = {};
  let loadedFileId = null;
  let documentOpenQueue = null;
  let isInsertingContent = false;
  let mathRuntimePromise;
  const snapshotRequests = new Map();
  const drawingPointers = new Set();
  let cloudRefreshPauseId = null;
  const sceneChangingCommands = new Set([
    "canvas.insertContent", "canvas.performCommand", "canvas.performKeyboardAction", "canvas.setPreferences", "canvas.applyOperations",
  ]);
  for (const eventName of ["pointerdown", "click", "keydown", "paste", "drop", "beforeinput"]) {
    window.addEventListener(eventName, event => {
      if (!cloudRefreshPauseId) return;
      event.preventDefault();
      event.stopImmediatePropagation();
    }, true);
  }
  let lastPointerEnd = -Infinity;
  let lastDrawingEdit = -Infinity;
  let composingDrawingText = null;
  let watchedDrawingApi;
  let stopWatchingDrawing;
  if (!isScreenAnnotation) {
    const isDrawingText = event => event.target instanceof Element && event.target.matches?.("textarea.excalidraw-wysiwyg");
    const endPointer = event => {
      if (drawingPointers.delete(event.pointerId)) lastPointerEnd = performance.now();
    };
    const endComposition = () => {
      if (composingDrawingText) lastDrawingEdit = performance.now();
      composingDrawingText = null;
    };
    const clearInput = () => {
      if (drawingPointers.size) lastPointerEnd = performance.now();
      drawingPointers.clear();
      endComposition();
    };
    window.addEventListener("pointerdown", event => {
      if (event.button === 0 && event.target instanceof Element && event.target.matches?.("canvas.excalidraw__canvas.interactive"))
        drawingPointers.add(event.pointerId);
    }, true);
    window.addEventListener("pointerup", endPointer, true);
    window.addEventListener("pointercancel", endPointer, true);
    window.addEventListener("lostpointercapture", endPointer, true);
    for (const eventName of ["beforeinput", "input"])
      window.addEventListener(eventName, event => { if (isDrawingText(event)) lastDrawingEdit = performance.now(); }, true);
    window.addEventListener("compositionstart", event => { if (isDrawingText(event)) composingDrawingText = event.target; }, true);
    for (const eventName of ["compositionend", "focusout"])
      window.addEventListener(eventName, event => { if (event.target === composingDrawingText) endComposition(); }, true);
    window.addEventListener("blur", clearInput);
    globalThis.document?.addEventListener?.("visibilitychange", () => { if (document.hidden) clearInput(); });
  }
  const watchAutosaveScene = helper => {
    const api = helper?._api;
    if (isScreenAnnotation || api === watchedDrawingApi) return;
    stopWatchingDrawing?.();
    watchedDrawingApi = api;
    stopWatchingDrawing = api?._excalidrawZ?.onSceneUpdate?.(() => {
      if (hasDocument && !isApplyingDocument) lastDrawingEdit = performance.now();
    });
  };
  const isAutosaveInputBusy = helper => {
    watchAutosaveScene(helper);
    const now = performance.now();
    const api = helper._api;
    return drawingPointers.size > 0 || now - lastPointerEnd < 300 ||
      composingDrawingText?.isConnected === true || now - lastDrawingEdit < 1000 ||
      (api && !api.isDestroyed && api.getAppState?.()?.cursorButton === "down");
  };
  const nativePngExports = new Map();
  const snapshotContextChanged = "The requested snapshot does not match the loaded document.";
  const ensureSnapshotContext = fileId => {
    if (isApplyingDocument || !hasDocument || fileId !== loadedFileId) throw new Error(snapshotContextChanged);
  };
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

  // Annotation properties belong to a stable selection, not the current-item defaults.
  // Subscribe to the core scene so keyboard selection, undo and camera changes also move the HUD.
  let annotationTracking = false, annotationPointerDown = false, annotationSelectionRevision = 0;
  let annotationSelectionIdentity = "", annotationSelectionSignature = "", annotationSelectionFrame = false;
  const annotationPropertyKeys = ["strokeColor", "backgroundColor", "fillStyle", "strokeWidthKey", "strokeVariability",
    "strokeStyle", "roughness", "opacity", "fontFamily", "fontSize", "textAlign", "roundness", "arrowType", "startArrowhead", "endArrowhead"];
  const annotationStateKey = key => `currentItem${key[0].toUpperCase()}${key.slice(1)}`;
  const annotationElements = helper => {
    const ids = helper._api.getAppState().selectedElementIds ?? {};
    return helper._api.getSceneElements().filter(element => !element.isDeleted && ids[element.id]);
  };
  const annotationSelection = helper => {
    const state = helper._api.getAppState(), elements = annotationElements(helper);
    const ids = elements.map(element => element.id).sort();
    const boundIds = [...new Set(elements.flatMap(element => (element.boundElements ?? [])
      .filter(bound => bound.type === "text").map(bound => bound.id)))].sort();
    const identity = JSON.stringify([loadedFileId, ids, boundIds]);
    if (identity !== annotationSelectionIdentity) {
      annotationSelectionIdentity = identity;
      annotationSelectionRevision++;
    }
    const mapKind = element => ["rectangle", "diamond", "ellipse", "line"].includes(element.type) ? "shape"
      : ["text", "freedraw", "arrow"].includes(element.type) ? element.type : "media";
    const kinds = new Set(elements.map(mapKind));
    let kind = kinds.size === 1 ? [...kinds][0] : "mixed";
    if (boundIds.length) kind = kind === "shape" ? "shapeWithText" : kind === "arrow" ? "arrowWithText"
      : kind === "text" ? "text" : "mixedWithText";
    const first = elements[0], settings = {};
    if (first) {
      for (const key of ["strokeColor", "backgroundColor", "fillStyle", "strokeStyle", "roughness", "opacity"])
        if (first[key] !== undefined) settings[annotationStateKey(key)] = first[key];
      const width = first.strokeWidth * (first.type === "freedraw" ? 2 : 1);
      settings.currentItemStrokeWidthKey = width <= 1 ? "thin" : width >= 4 ? "bold" : "medium";
      settings.currentItemStrokeVariability = first.strokeOptions?.variability ?? "constant";
      settings.currentItemRoundness = first.roundness ? "round" : "sharp";
      if (first.type === "arrow") {
        settings.currentItemArrowType = first.elbowed ? "elbow" : first.roundness ? "round" : "sharp";
        settings.currentItemStartArrowhead = first.startArrowhead ?? null;
        settings.currentItemEndArrowhead = first.endArrowhead ?? null;
      }
      const text = helper._api.getSceneElements().find(element => !element.isDeleted && boundIds.includes(element.id))
        ?? elements.find(element => element.type === "text");
      if (text) for (const key of ["fontFamily", "fontSize", "textAlign"])
        if (text[key] !== undefined) settings[annotationStateKey(key)] = text[key];
    }
    let bounds = null;
    if (elements.length) {
      const common = helper._getCommonBounds(elements);
      const zoom = state.zoom?.value ?? 1;
      const [x, y, right, bottom] = common;
      if ([x, y, right, bottom, zoom, state.scrollX, state.scrollY].every(Number.isFinite))
        bounds = { x: (x + state.scrollX) * zoom, y: (y + state.scrollY) * zoom,
          width: Math.max(0, right - x) * zoom, height: Math.max(0, bottom - y) * zoom };
    }
    return { contextId: loadedFileId, selectionKey: `${loadedFileId}:${annotationSelectionRevision}`, elementIds: ids,
      boundTextIds: boundIds, kind, settings, bounds,
      isInteracting: !!(annotationPointerDown || state.newElement || state.multiElement || state.resizingElement ||
        state.selectionElement || state.isResizing || state.isRotating || state.editingTextElement || state.selectedLinearElement?.isEditing) };
  };
  const publishAnnotationSelection = () => {
    if (!isScreenAnnotation || !hasDocument || isApplyingDocument || !annotationTracking) return;
    const selection = annotationSelection(window.excalidrawZHelper);
    const signature = JSON.stringify(selection);
    if (signature !== annotationSelectionSignature) {
      annotationSelectionSignature = signature;
      post("canvas.annotationSelectionChanged", selection);
    }
  };
  const queueAnnotationSelection = () => {
    if (annotationSelectionFrame) return;
    annotationSelectionFrame = true;
    requestAnimationFrame(() => { annotationSelectionFrame = false; publishAnnotationSelection(); });
  };
  const trackAnnotationSelection = helper => {
    if (annotationTracking || typeof helper._api?.onChange !== "function") return;
    annotationTracking = true;
    helper._api.onChange(() => {
      // Invalidate a popover even when A → B → A selection changes share one paint frame.
      annotationSelection(helper);
      queueAnnotationSelection();
    });
    window.addEventListener("pointerdown", event => {
      if (event.button !== 0) return;
      annotationPointerDown = true; publishAnnotationSelection();
    }, true);
    const finish = () => {
      annotationPointerDown = false;
      requestAnimationFrame(() => requestAnimationFrame(publishAnnotationSelection));
    };
    window.addEventListener("pointerup", finish, true);
    window.addEventListener("pointercancel", finish, true);
    window.addEventListener("blur", finish);
    window.addEventListener("keyup", event => { if (event.key === "Escape") finish(); }, true);
    // A screen annotation remains anchored to the captured desktop, as on macOS.
    window.addEventListener("wheel", event => { event.preventDefault(); event.stopImmediatePropagation(); }, { capture: true, passive: false });
    queueAnnotationSelection();
  };

  const applyAnnotationProperties = (helper, payload) => {
    if (!isScreenAnnotation || !hasDocument || isApplyingDocument || isInsertingContent || payload.contextId !== loadedFileId)
      throw new Error("The annotation canvas has changed or is still loading.");
    const selection = annotationSelection(helper);
    if (selection.isInteracting || payload.selectionKey !== selection.selectionKey ||
        JSON.stringify(payload.elementIds?.slice().sort()) !== JSON.stringify(selection.elementIds))
      throw new Error("The annotation selection has changed. Select its properties again.");
    const changes = payload.settings;
    if (!changes || typeof changes !== "object" || Array.isArray(changes)) throw new Error("Invalid annotation properties.");
    const has = key => Object.hasOwn(changes, annotationStateKey(key));
    const get = key => changes[annotationStateKey(key)];
    for (const key of Object.keys(changes))
      if (!annotationPropertyKeys.some(property => annotationStateKey(property) === key)) throw new Error("Unsupported annotation property.");
    // Stage detached elements before committing. The bundled helper.updateElements mutates
    // the live scene before scheduling history capture, which loses the property undo step.
    const bound = new Set(selection.boundTextIds);
    const patches = helper.getElementsByIds([...new Set([...selection.elementIds, ...bound])]).map(element => {
      const updates = {};
      if (!bound.has(element.id)) {
        for (const key of ["strokeColor", "backgroundColor", "fillStyle", "strokeStyle", "roughness", "opacity"])
          if (has(key)) updates[key] = get(key);
        if (has("strokeWidthKey")) {
          const width = { thin: 1, medium: 2, bold: 4 }[get("strokeWidthKey")];
          if (!width) throw new Error("Invalid annotation stroke width.");
          updates.strokeWidth = element.type === "freedraw" ? width / 2 : width;
        }
        if (element.type === "freedraw" && has("strokeVariability"))
          updates.strokeOptions = { ...element.strokeOptions, variability: get("strokeVariability") };
      }
      if (element.type === "text") for (const key of ["fontFamily", "fontSize", "textAlign"])
        if (has(key)) updates[key] = get(key);
      if (has("roundness") && element.type !== "freedraw" && element.type !== "text")
        updates.roundness = get("roundness") === "round" ? { type: element.type === "rectangle" ? 3 : 2 } : null;
      if (element.type === "arrow") for (const key of ["startArrowhead", "endArrowhead"])
        if (has(key)) updates[key] = get(key);
      if (element.type === "arrow" && has("arrowType")) {
        const type = get("arrowType");
        if (!["sharp", "round", "elbow"].includes(type)) throw new Error("Invalid annotation arrow type.");
        updates.elbowed = type === "elbow";
        updates.roundness = type === "round" ? { type: 2 } : null;
        if (type === "elbow" || element.elbowed) {
          const center = [element.x + element.width / 2, element.y + element.height / 2];
          const point = p => {
            const x = element.x + p[0] - center[0], y = element.y + p[1] - center[1];
            return [center[0] + x * Math.cos(element.angle) - y * Math.sin(element.angle),
              center[1] + x * Math.sin(element.angle) + y * Math.cos(element.angle)];
          };
          const start = point(element.points[0]), end = point(element.points.at(-1));
          Object.assign(updates, { x: start[0], y: start[1], angle: 0,
            points: [[0, 0], [end[0] - start[0], end[1] - start[1]]], fixedSegments: null });
        }
      }
      return Object.keys(updates).length ? { id: element.id, updates } : null;
    }).filter(Boolean);
    const byId = new Map(patches.map(patch => [patch.id, patch.updates]));
    const elements = (helper._api.getSceneElementsIncludingDeleted?.() ?? helper._api.getSceneElements()).map(element => {
      const updates = byId.get(element.id);
      if (!updates) return element;
      const copy = JSON.parse(JSON.stringify(element));
      // Use core mutation and scene restoration for elbow routing and binding repair.
      helper._api.mutateElement(copy, updates, false);
      return copy;
    });
    // The bundled property helper changes font metadata without remeasuring glyphs. Reuse
    // the core's element converter to lay out text and its container before the single commit.
    for (const { id, updates } of patches) {
      const textIndex = elements.findIndex(element => element.id === id && element.type === "text");
      if (textIndex < 0 || !["fontSize", "fontFamily", "textAlign"].some(key => Object.hasOwn(updates, key))) continue;
      const text = elements[textIndex], source = text.originalText ?? text.text ?? "";
      const containerIndex = elements.findIndex(element => element.id === text.containerId && !element.isDeleted);
      const container = elements[containerIndex];
      const input = container ? { ...container, boundElements: [], label: { ...text, text: source } }
        : { ...text, text: source, width: text.autoResize === false ? text.width : undefined, height: undefined };
      const converted = helper.createElements([input], { regenerateIds: false });
      const measured = converted.find(element => element.type === "text");
      if (!measured) throw new Error("The selected text could not be laid out.");
      const metrics = Object.fromEntries(["width", "height", "text", "lineHeight"].map(key => [key, measured[key]]));
      if (container) Object.assign(metrics, { x: measured.x, y: measured.y });
      else if (text.autoResize !== false && Object.hasOwn(updates, "fontSize")) {
        const shift = (text.width - measured.width) * (text.textAlign === "center" ? 0.5 : text.textAlign === "right" ? 1 : 0);
        Object.assign(metrics, { x: text.x + shift, y: text.y + (text.height - measured.height) / 2 });
      }
      helper._api.mutateElement(text, metrics, false);
      if (container) {
        const measuredContainer = converted.find(element => element.id === container.id);
        if (measuredContainer && (container.width !== measuredContainer.width || container.height !== measuredContainer.height)) {
          const copy = JSON.parse(JSON.stringify(container));
          helper._api.mutateElement(copy, { width: measuredContainer.width, height: measuredContainer.height }, false);
          elements[containerIndex] = copy;
        }
      }
    }
    helper._api.updateScene({ appState: changes, captureUpdate: "NEVER" });
    if (patches.length) helper.replaceAllElements(elements, { captureUpdate: "IMMEDIATELY" });
    queueAnnotationSelection();
  };

  const handleCoreMessage = (message) => {
    if (!message || typeof message !== "object") {
      return;
    }

    if (typeof message.event === "string" && message.event.startsWith("nativePngExport")) {
      const data = message.data;
      const job = nativePngExports.get(data?.exportID);
      if (!job) return;
      switch (message.event) {
        case "nativePngExportProgress":
          if (typeof data.progress === "number" && data.progress >= 0 && data.progress <= 1) job.progress = data.progress;
          break;
        case "nativePngExportFinished":
          Object.assign(job, { status: "finished", width: data.width, height: data.height,
            totalBytes: data.totalBytes, maxChunkBytes: data.maxChunkBytes, mimeType: data.mimeType });
          break;
        case "nativePngExportFailed":
          Object.assign(job, { status: "failed", code: data.code, message: data.message });
          break;
        case "nativePngExportCancelled": job.status = "cancelled"; break;
      }
      return;
    }

    if (message.event === "onload") {
      watchAutosaveScene(window.excalidrawZHelper);
      coreReady = true;
      post("canvas.ready", {
        runtime: "ExcalidrawZ-core",
        capabilities: [
          "document.open",
          "document.requestSnapshot",
          "document.snapshotStream",
          "document.requestPreview",
          "document.requestExport",
          "canvas.setTheme",
          "canvas.setTool",
          "canvas.toggleToolLock",
          "canvas.keyboardAction",
          "canvas.preferences",
          "canvas.drawingSettings",
          ...(typeof window.excalidrawZHelper?.setFreehandAutoCloseEnabled === "function" ? ["canvas.setFreehandAutoClose"] : []),
          "canvas.search",
          "canvas.insertContent",
          "canvas.requestMermaidPreview",
          "canvas.requestMathPreview",
          "canvas.presentation",
          "canvas.viewer",
          ...(isScreenAnnotation ? ["canvas.annotationProperties"] : []),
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

    if (message.event === "onDropPDF" && coreReady && !isApplyingDocument && !isInsertingContent && canvasContextId()) {
      const data = message.data;
      if (!data || typeof data.fileName !== "string" || !data.fileName.trim() || data.fileName.length > 1024 ||
          typeof data.base64Data !== "string" || !data.base64Data.length || data.base64Data.length > 28000000 ||
          data.fileSize > 20 * 1024 * 1024 || !Number.isFinite(data.sceneX) || !Number.isFinite(data.sceneY)) {
        post("bridge.error", { message: "Choose a PDF no larger than 20 MB with a valid canvas drop position." });
        return;
      }
      post("canvas.pdfDropRequested", { contextId: canvasContextId(), fileName: data.fileName,
        base64: data.base64Data, sceneX: data.sceneX, sceneY: data.sceneY });
      return;
    }

    if (message.event === "onStateChanged" && !readOnlyDocument && (hasDocument || canvasContextId()?.startsWith("room:")) && !isApplyingDocument) {
      const state = message.data?.data;
      if (state?.dirty || state?.contentDirty || state?.appStateDirty) {
        post("document.changed", {
          fileId: loadedFileId,
          contextId: canvasContextId(),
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
            code: data?.code,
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
      return;
    }

    if (message.event === "onCanvasPreferencesChanged" &&
        message.data && typeof message.data === "object") {
      post("canvas.preferencesChanged", { preferences: message.data });
      return;
    }

    if (message.event === "onUserSettingsChanged" &&
        message.data && typeof message.data === "object") {
      post("canvas.drawingSettingsChanged", { settings: message.data });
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
    // Held Space and Escape belong to the core's synchronous event lifecycle.
    // A native round trip loses keyup ordering and can recapture synthetic keys.
    return null;
  };

  window.addEventListener("keydown", (event) => {
    if (coreReady && !event.defaultPrevented && !event.repeat && !event.isComposing &&
        (event.ctrlKey || event.metaKey) && !event.shiftKey && !event.altKey) {
      const command = { n: "new-file", o: "open-file", s: "save-file", w: "close-file", p: "print-file" }[event.key.toLowerCase()];
      if (command) {
        event.preventDefault(); event.stopImmediatePropagation();
        post("canvas.windowCommandRequested", { command });
        return;
      }
    }
    if (coreReady && canvasContextId() && !isApplyingDocument && !event.repeat && !event.isComposing &&
        (event.ctrlKey || event.metaKey) && event.shiftKey && !event.altKey && event.key.toLowerCase() === "s") {
      event.preventDefault();
      event.stopImmediatePropagation();
      post("canvas.exportRequested", {});
      return;
    }
    if (coreReady && hasDocument && !event.repeat && !event.isComposing &&
        (event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === "f") {
      event.preventDefault();
      event.stopImmediatePropagation();
      post("canvas.searchRequested", {});
      return;
    }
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

  const waitForCanvasPaint = () => new Promise((resolve) => {
    if (typeof requestAnimationFrame !== "function") {
      queueMicrotask(resolve);
      return;
    }
    // A timer is not proof of a painted target scene (especially with a throttled/background WebView).
    // Native document-load timeouts handle a renderer that never resumes painting.
    requestAnimationFrame(() => requestAnimationFrame(resolve));
  });

  const loadScreenAnnotation = async (helper, document, fileId, requestId) => {
    if (!Array.isArray(document.elements) || document.elements.length || Object.keys(document.files ?? {}).length)
      throw new Error("A live annotation session must start with an empty transparent canvas.");
    const api = helper._api;
    if (typeof api?._excalidrawZ?.applyFileScene !== "function")
      throw new Error("The screen annotation canvas is not ready.");

    // loadFileBuffer always queries the optional IndexedDB media cache, even for fully embedded images.
    // That connection can still be null at canvas.ready. The live annotation scene needs no cache.
    // Use the same core scene-application API directly, preserving the native viewport.
    const release = helper._beginStateChangeSuppression?.();
    try {
      const setFileId = () => { helper.currentFileId = fileId; };
      const result = await api._excalidrawZ.applyFileScene({
        elements: [], appState: document.appState ?? {}, files: {},
      }, setFileId);
      setFileId();
      return { ...result, fileId, requestId };
    } finally { release?.(); }
  };

  const canvasContextId = () => loadedFileId ??
    (location.hash.startsWith("#room=") ? `room:${decodeURIComponent(location.hash.slice(6))}` : null);

  let nativeDrop = null;
  if (!isScreenAnnotation) {
    window.addEventListener("drop", (event) => {
      const files = Array.from(event.dataTransfer?.files ?? []);
      const file = files.find(item => /\.(excalidraw|excalidrawlib|pdf)$/i.test(item.name));
      if (!file || !coreReady || !canvasContextId()) return;
      // Stop the core's default file load before it can replace the drawing.
      event.preventDefault();
      event.stopImmediatePropagation();
      if (nativeDrop || isApplyingDocument || isInsertingContent) return;
      const format = file.name.split(".").pop().toLowerCase();
      const limit = (format === "pdf" ? 20 : format === "excalidrawlib" ? 32 : 64) * 1024 * 1024;
      if (files.length !== 1 || file.size <= 0 || file.size > limit) {
        post("bridge.error", { message: `Drop one valid file no larger than ${limit / (1024 * 1024)} MB.` });
        return;
      }
      const id = crypto.randomUUID(), contextId = canvasContextId();
      const camera = window.excalidrawZHelper?.getCamera?.();
      const state = window.excalidrawZHelper?._api?.getAppState?.();
      nativeDrop = { id, contextId, file };
      setTimeout(() => { if (nativeDrop?.id === id) nativeDrop = null; }, 120000);
      post("canvas.nativeDropStarted", { id, contextId, fileName: file.name, size: file.size, format,
        sceneX: camera ? (event.clientX - (state?.offsetLeft ?? 0)) / camera.zoom - camera.scrollX : null,
        sceneY: camera ? (event.clientY - (state?.offsetTop ?? 0)) / camera.zoom - camera.scrollY : null });
    }, true);
  }

  const mathRenderer = async () => {
    if (window.excalidrawZMath) return window.excalidrawZMath;
    if (!mathRuntimePromise) {
      mathRuntimePromise = new Promise((resolve, reject) => {
        const script = document.createElement("script");
        script.src = "/native/math-renderer.js";
        script.onload = resolve;
        script.onerror = () => {
          script.remove();
          mathRuntimePromise = null;
          reject(new Error("The bundled math renderer could not be loaded."));
        };
        document.head.append(script);
      });
    }
    await mathRuntimePromise;
    return window.excalidrawZMath;
  };

  const prepareLibraryElements = (source) => {
    if (!Array.isArray(source) || !source.length || source.length > 5000) throw new Error("Invalid library elements.");
    const elements = JSON.parse(JSON.stringify(source)).filter(element => !element.isDeleted);
    const ids = new Map();
    const groups = new Map();
    for (const element of elements) {
      if (!element || typeof element.id !== "string" || !element.id || ids.has(element.id) ||
          typeof element.type !== "string" || !Number.isFinite(element.x) || !Number.isFinite(element.y) ||
          !Number.isFinite(element.width) || !Number.isFinite(element.height)) throw new Error("Invalid library element.");
      ids.set(element.id, crypto.randomUUID());
    }
    if (!elements.length) throw new Error("The library item has no visible elements.");
    // Every internal reference must follow the new IDs when a reusable item is pasted again.
    for (const element of elements) {
      element.id = ids.get(element.id);
      element.groupIds = (element.groupIds ?? []).map(id => {
        if (!groups.has(id)) groups.set(id, crypto.randomUUID());
        return groups.get(id);
      });
      for (const key of ["frameId", "containerId"]) {
        if (element[key] != null) element[key] = ids.get(element[key]) ?? null;
      }
      if (Array.isArray(element.boundElements)) element.boundElements = element.boundElements
        .filter(binding => ids.has(binding.id)).map(binding => ({ ...binding, id: ids.get(binding.id) }));
      for (const key of ["startBinding", "endBinding"]) {
        const binding = element[key];
        if (binding) element[key] = ids.has(binding.elementId) ? { ...binding, elementId: ids.get(binding.elementId) } : null;
      }
    }
    return elements;
  };

  const insertImageFiles = async (payload, helper) => {
    const supported = new Set(["image/png", "image/jpeg", "image/jfif", "image/svg+xml", "image/gif", "image/webp", "image/bmp", "image/x-icon", "image/avif"]);
    if (!Array.isArray(payload.images) || payload.images.length < 1 || payload.images.length > 20) throw new Error("Choose between 1 and 20 images.");
    let totalBytes = 0;
    const files = payload.images.map(image => {
      if (!image || typeof image.fileName !== "string" || !image.fileName.trim() || image.fileName.length > 1024 ||
          !supported.has(image.mimeType) || typeof image.base64 !== "string" || !image.base64.length || image.base64.length > 27962028)
        throw new Error("An image file is invalid or exceeds 20 MB.");
      const bytes = Uint8Array.from(atob(image.base64), character => character.charCodeAt(0));
      totalBytes += bytes.length;
      if (!bytes.length || bytes.length > 20 * 1024 * 1024 || totalBytes > 32 * 1024 * 1024) throw new Error("Choose images no larger than 20 MB each and 32 MB in total.");
      return new File([bytes], image.fileName, { type: image.mimeType });
    });
    const api = helper._api;
    if (!api?.getAppState || !api?.setActiveTool || !api?.updateScene || !helper.createImage || !helper.insertElements)
      throw new Error("The canvas is not ready for images.");
    const state = api.getAppState();
    const zoom = state.zoom?.value ?? 1;
    if (!Number.isFinite(zoom) || zoom <= 0) throw new Error("Invalid canvas zoom.");
    const maxHeight = Math.min(Math.max(state.height - 120, 160), Math.floor(state.height * .5) / zoom);
    const resources = {};
    const elements = [];
    const columns = Math.ceil(Math.sqrt(files.length));
    const gap = 50 / zoom;
    let x = 0, y = 0, rowHeight = 0;
    // Decode every file before changing the scene, so a corrupt file cannot partially insert a batch.
    for (const file of files) {
      const image = new Image();
      const url = URL.createObjectURL(file);
      try {
        image.src = url;
        await image.decode();
        if (!image.naturalWidth || !image.naturalHeight) throw new Error("The image has no visible dimensions.");
        const height = Math.min(image.naturalHeight, maxHeight);
        const width = height * image.naturalWidth / image.naturalHeight;
        const index = elements.length;
        const fileId = crypto.randomUUID();
        resources[fileId] = { id: fileId, mimeType: file.type, dataURL: `data:${file.type};base64,${payload.images[index].base64}`, created: Date.now(), lastRetrieved: Date.now() };
        elements.push(...helper.createImage({ x, y, width, height, fileId, status: "saved", scale: [1, 1] }));
        rowHeight = Math.max(rowHeight, height);
        x += width + gap;
        if (elements.length % columns === 0) { x = 0; y += rowHeight + gap; rowHeight = 0; }
      } catch { throw new Error(`The image '${file.name}' could not be decoded.`); }
      finally { URL.revokeObjectURL(url); }
    }
    if (payload.contextId !== canvasContextId()) throw new Error("The target canvas has changed.");
    // Insert as image elements, including editable PNG/SVG exports; dropping those could replace the whole drawing.
    const result = await helper.insertElements(elements, { position: "viewport-center", focus: false, files: resources, captureUpdate: "IMMEDIATELY" });
    if (result?.elementIds?.length !== files.length) throw new Error("The selected images could not be inserted.");
    api.setActiveTool({ type: state.preferredSelectionTool?.type ?? "selection" });
    api.updateScene({ appState: { selectedElementIds: Object.fromEntries(result.elementIds.map(id => [id, true])), selectedGroupIds: {}, editingGroupId: null }, captureUpdate: "NEVER" });
  };

  const insertContent = async (payload, helper) => {
    if (isApplyingDocument || isInsertingContent || !payload.contextId || payload.contextId !== canvasContextId()) {
      throw new Error("The target canvas has changed or is busy. Open the insertion dialog again.");
    }
    isInsertingContent = true;
    try {
      switch (payload.kind) {
        case "images": {
          await insertImageFiles(payload, helper);
          break;
        }
        case "libraryItem": {
          const elements = prepareLibraryElements(payload.elements);
          let position = "viewport-center";
          if (payload.position != null) {
            if (!Number.isFinite(payload.position.x) || !Number.isFinite(payload.position.y)) throw new Error("Invalid drop position.");
            const camera = helper.getCamera() ?? { scrollX: 0, scrollY: 0, zoom: 1 };
            if (!Number.isFinite(camera.zoom) || camera.zoom <= 0) throw new Error("Invalid canvas zoom.");
            position = { x: payload.position.x / camera.zoom - camera.scrollX,
              y: payload.position.y / camera.zoom - camera.scrollY, anchor: "center" };
          }
          const result = await helper.insertElements(elements, { position, focus: false, files: payload.files ?? {} });
          if (!result?.elementIds?.length) throw new Error("The library item could not be inserted.");
          break;
        }
        case "mermaid":
        case "latex": {
          if (typeof payload.source !== "string" || !payload.source.trim() || payload.source.length > 100000) {
            throw new Error("Enter an expression of at most 100,000 characters.");
          }
          if (payload.kind === "mermaid") {
            await helper.insertFromMermaid(payload.source, { position: "auto", focus: "center" });
          } else {
            const math = await (await mathRenderer()).render({ workspace: "formula", source: payload.source.trim(), color: "#1e1e1e" });
            if (payload.contextId !== canvasContextId()) throw new Error("The target canvas has changed.");
            await helper.insertMathImage(math, { position: "auto", focus: "center", captureUpdate: "IMMEDIATELY" });
          }
          break;
        }
        case "math": {
          (await mathRenderer()).validateMath(payload.math);
          if (payload.contextId !== canvasContextId()) throw new Error("The target canvas has changed.");
          await helper.insertMathImage(payload.math, { position: "auto", focus: "center", captureUpdate: "IMMEDIATELY" });
          break;
        }
        case "pdfViewer": {
          if (typeof payload.base64 !== "string" || payload.base64.length > 28000000 ||
              !Number.isInteger(payload.totalPages) || payload.totalPages < 1) throw new Error("Invalid PDF data.");
          const bytes = Uint8Array.from(atob(payload.base64), c => c.charCodeAt(0));
          const camera = helper.getCamera() ?? { scrollX: 0, scrollY: 0, zoom: 1 };
          if (payload.position != null && (!Number.isFinite(payload.position.x) || !Number.isFinite(payload.position.y)))
            throw new Error("Invalid PDF drop position.");
          await helper.loadPDFViewer(bytes.buffer, {
            x: payload.position?.x ?? -camera.scrollX + window.innerWidth / camera.zoom / 2 - 300,
            y: payload.position?.y ?? -camera.scrollY + window.innerHeight / camera.zoom / 2 - 400,
            width: 600, height: 800, totalPages: payload.totalPages,
          });
          break;
        }
        case "pdfTiles":
          if (!Array.isArray(payload.pages) || !payload.pages.length || payload.pages.length > 100 ||
              !["vertical", "horizontal"].includes(payload.direction) ||
              !Number.isInteger(payload.itemsPerLine) || payload.itemsPerLine < 1 || payload.itemsPerLine > 100) {
            throw new Error("Invalid PDF layout.");
          }
          await helper.loadPDFTiles(payload.pages, { direction: payload.direction,
            itemsPerLine: payload.itemsPerLine, autoScroll: true });
          break;
        default:
          throw new Error("The insertion kind is not supported.");
      }
      // Programmatic edits must also enter native autosave, even if the core batches its state event.
      if (loadedFileId) post("document.changed", { fileId: loadedFileId, isDirty: true, contentDirty: true });
    } finally {
      isInsertingContent = false;
    }
  };

  const assertPresentationContext = (contextId) => {
    if (!contextId || contextId !== canvasContextId() || isApplyingDocument) {
      throw new Error("The presentation canvas has changed or is loading.");
    }
  };

  const presentationScene = (helper) => {
    if (!helper._api?.getSceneElements) throw new Error("The canvas is not ready for presentation.");
    return { elements: helper._api.getSceneElements().filter(element => !element.isDeleted),
      background: helper._api.getAppState?.().viewBackgroundColor ?? "#ffffff" };
  };
  const isPresentationFrame = (element) => element.type === "frame" &&
    typeof element.id === "string" && element.id.length > 0 &&
    Number.isFinite(element.width) && element.width > 0 && Number.isFinite(element.height) && element.height > 0;
  const presentationRenderKey = async (frame, scene) => {
    const signature = JSON.stringify([
      scene.background, frame.id, frame.version, frame.versionNonce, frame.x, frame.y, frame.width, frame.height,
      scene.elements.filter(element => element.frameId === frame.id).map(element =>
        [element.id, element.version, element.versionNonce, element.fileId]),
    ]);
    const hash = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(signature));
    return Array.from(new Uint8Array(hash), byte => byte.toString(16).padStart(2, "0")).join("");
  };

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
      if (cloudRefreshPauseId && sceneChangingCommands.has(message.event))
        throw new Error("The canvas is applying a cloud update.");
      switch (message.event) {
        case "document.pauseForCloudRefresh": {
          const { fileId, pauseId } = message.payload;
          const paused = !cloudRefreshPauseId && typeof pauseId === "string" && !!pauseId &&
            hasDocument && !isApplyingDocument && !isInsertingContent && fileId === loadedFileId && !isAutosaveInputBusy(helper);
          if (paused) cloudRefreshPauseId = pauseId;
          post("document.cloudRefreshPaused", { paused }, message.messageId);
          break;
        }
        case "document.resumeAfterCloudRefresh":
          if (cloudRefreshPauseId === message.payload.pauseId) cloudRefreshPauseId = null;
          break;
        case "canvas.readNativeDrop": {
          const { id, offset, length } = message.payload;
          const drop = nativeDrop;
          if (!drop || drop.id !== id || drop.contextId !== canvasContextId() ||
            !Number.isSafeInteger(offset) || !Number.isSafeInteger(length) || offset < 0 ||
            length <= 0 || length > 131072 || offset + length > drop.file.size)
            throw new Error("The dropped file is no longer available.");
          const bytes = new Uint8Array(await drop.file.slice(offset, offset + length).arrayBuffer());
          if (nativeDrop !== drop || drop.contextId !== canvasContextId()) throw new Error("The drop was cancelled.");
          let binary = "";
          for (let index = 0; index < bytes.length; index += 8192)
            binary += String.fromCharCode(...bytes.subarray(index, index + 8192));
          post("canvas.nativeDropChunk", { id, offset, base64: btoa(binary) }, message.messageId);
          break;
        }
        case "canvas.releaseNativeDrop":
          if (nativeDrop?.id === message.payload.id) nativeDrop = null;
          break;
        case "canvas.setViewerTracking":
          window.excalidrawZViewer.track(helper, post, () => isApplyingDocument ? null : canvasContextId(), message.payload);
          break;
        case "canvas.setViewerOptions":
          window.excalidrawZViewer.configure(helper, message.payload);
          break;
        case "canvas.acknowledgeViewerScene":
          window.excalidrawZViewer.acknowledge(message.payload);
          break;
        case "canvas.hideViewer":
          window.excalidrawZViewer.hide(message.payload);
          break;
        case "canvas.updateViewer":
          if (window.excalidrawZViewer.scene(helper, message.payload)) await waitForCanvasPaint();
          post("canvas.viewerUpdated", { sessionId: message.payload.sessionId, contextId: message.payload.contextId,
            sequence: message.payload.sequence ?? 0 }, message.messageId);
          break;
        case "canvas.updateViewerPointer":
          window.excalidrawZViewer.pointer(helper, message.payload);
          break;
        case "canvas.navigate": {
          const { contextId, arguments: args } = message.payload;
          if (contextId !== canvasContextId() || isApplyingDocument || !helper._api || !args)
            throw new Error("The drawing changed or the canvas is not ready.");
          const finite = (value, name, positive = false) => {
            if (typeof value !== "number" || !Number.isFinite(value) || positive && value <= 0) throw new Error(`Invalid ${name}.`);
            return value;
          };
          const call = async (name, ...values) => {
            if (typeof helper[name] !== "function") throw new Error(`The canvas does not support ${name}.`);
            return await helper[name](...values);
          };
          const options = { ...(args.options ?? {}) };
          if (options.animate !== undefined && typeof options.animate !== "boolean") throw new Error("Invalid animation option.");
          for (const key of ["duration", "viewportZoomFactor", "minZoom", "maxZoom"])
            if (options[key] !== undefined) finite(options[key], key, key !== "duration");
          let messageText;
          switch (args.action) {
            case "get_camera": messageText = "Fetched current camera state."; break;
            case "set_camera": {
              if (!args.camera || typeof args.camera !== "object" || Array.isArray(args.camera)) throw new Error("Missing camera payload for set_camera.");
              const patch = {};
              for (const key of ["scrollX", "scrollY", "zoom"]) if (args.camera[key] !== undefined) patch[key] = finite(args.camera[key], key, key === "zoom");
              await call("setCamera", patch); messageText = "Updated camera state."; break;
            }
            case "scroll_to_center": await call("scrollToCenter"); messageText = "Centered the canvas."; break;
            case "scroll_to_element":
              if (typeof args.elementId !== "string" || !args.elementId) throw new Error("Missing elementId for scroll_to_element.");
              await call("scrollToElement", args.elementId, { mode: "fitContent", animate: true, duration: 300, ...options });
              messageText = `Scrolled to element ${args.elementId}.`; break;
            case "zoom_to_fit":
              await call("zoomToFit", { animate: true, duration: 300, viewportZoomFactor: 0.9, ...options });
              messageText = "Zoomed to fit visible content."; break;
            case "zoom_to_fit_elements":
              if (!Array.isArray(args.elementIds) || !args.elementIds.length || args.elementIds.some(id => typeof id !== "string" || !id)) throw new Error("Missing elementIds for zoom_to_fit_elements.");
              await call("zoomToFitElements", args.elementIds, { animate: true, duration: 300, viewportZoomFactor: 0.9, ...options });
              messageText = `Zoomed to fit ${args.elementIds.length} elements.`; break;
            case "zoom_to": await call("zoomTo", finite(args.zoom, "zoom", true)); messageText = `Zoomed canvas to ${args.zoom}.`; break;
            default: throw new Error("Unsupported navigation action.");
          }
          // The same helpers as macOS own camera animation. Sample after paint;
          // wait for a stable result rather than acknowledging the pre-mutation camera.
          if (args.action !== "get_camera") {
            await waitForCanvasPaint();
            if (options.animate !== false && typeof window.requestAnimationFrame === "function") {
              let previous = JSON.stringify(await call("getCamera")), stable = 0;
              for (let frame = 0; frame < 36 && stable < 2; frame++) {
                await waitForCanvasPaint();
                const next = JSON.stringify(await call("getCamera")); stable = next === previous ? stable + 1 : 0; previous = next;
                if (contextId !== canvasContextId()) throw new Error("The drawing changed during navigation.");
              }
            }
          }
          if (contextId !== canvasContextId()) throw new Error("The drawing changed during navigation.");
          post("canvas.navigated", { ok: true, action: args.action, message: messageText, camera: await call("getCamera") }, message.messageId);
          break;
        }
        case "canvas.applyOperations": {
          const payload = message.payload, api = helper._api;
          const context = canvasContextId();
          if (payload.contextId !== context || !api || isApplyingDocument || isInsertingContent || !Array.isArray(payload.ops) || payload.ops.length > 200)
            throw new Error("The canvas changed or the operation batch is invalid.");
          const original = JSON.stringify(api.getSceneElementsIncludingDeleted?.() ?? api.getSceneElements());
          let elements = payload.replace === true ? [] : JSON.parse(original);
          const files = Object.create(null), createdIds = [];
          const view = api.getAppState?.() ?? {};
          const viewZoom = view.zoom?.value ?? 1;
          const viewportWidth = () => view.width ?? globalThis.innerWidth ?? 960;
          const viewportHeight = () => view.height ?? globalThis.innerHeight ?? 680;
          let nextView;
          const number = (value, fallback = 0) => { const result = value ?? fallback; if (typeof result !== "number" || !Number.isFinite(result) || Math.abs(result) > 10000000) throw new Error("Use finite drawing coordinates within the canvas limits."); return result; };
          const find = id => { const element = elements.find(item => item.id === id && !item.isDeleted); if (!element) throw new Error(`Element not found: ${id}`); return element; };
          const touch = item => { item.version = (item.version ?? 0) + 1; item.versionNonce = Math.floor(Math.random() * 2147483647); item.updated = Date.now(); };
          const styleKeys = new Set(["strokeColor","backgroundColor","strokeWidth","strokeStyle","fillStyle","roughness","opacity","fontSize","fontFamily","textAlign","verticalAlign","roundness"]);
          const style = value => {
            const result = Object.fromEntries(Object.entries(value ?? {}).filter(([key]) => styleKeys.has(key)));
            for (const key of ["strokeWidth","roughness","opacity","fontSize","fontFamily"]) if (result[key] !== undefined) result[key] = number(result[key]);
            if (result.opacity !== undefined && (result.opacity < 0 || result.opacity > 100) || result.fontSize !== undefined && (result.fontSize < 1 || result.fontSize > 1000)) throw new Error("Invalid drawing style.");
            return result;
          };
          const shapeStyle = (preset, value) => {
            const colors = preset === "accent" ? {strokeColor:"#1d4ed8",backgroundColor:"#dbeafe"} :
              preset === "note" ? {strokeColor:"#92400e",backgroundColor:"#fef3c7"} : {};
            return style({strokeWidth:2, roughness:1, opacity:100, fontSize:20, fontFamily:5, ...colors, ...value});
          };
          const addFiles = input => { for (const [id,file] of Object.entries(input ?? {})) {
            if (["__proto__","constructor","prototype"].includes(id) || !file || file.id !== id || typeof file.dataURL !== "string" || !/^data:image\/(png|jpeg|webp|gif|svg\+xml);base64,/i.test(file.dataURL) || file.dataURL.length > 32000000) throw new Error("Image files must contain inline image data and a matching identifier.");
            files[id] = file;
          }};
          const bounds = items => {
            if (!items.length) throw new Error("Select at least one element.");
            const xs = [], ys = [];
            for (const item of items) { const c = Math.cos(item.angle ?? 0), s = Math.sin(item.angle ?? 0), w = number(item.width), h = number(item.height), cx = number(item.x) + w/2, cy = number(item.y) + h/2;
              for (const [x,y] of [[-w/2,-h/2],[w/2,-h/2],[w/2,h/2],[-w/2,h/2]]) { xs.push(cx+x*c-y*s); ys.push(cy+x*s+y*c); } }
            return {x:Math.min(...xs),y:Math.min(...ys),width:Math.max(...xs)-Math.min(...xs),height:Math.max(...ys)-Math.min(...ys)};
          };
          const placement = (position, area, previous, autoRight = false) => {
            if (typeof position === "object") {
              const anchor = position.anchor ?? "top-left";
              if (!["top-left", "center"].includes(anchor) || position.x == null || position.y == null)
                throw new Error("Use a position with x and y and a valid anchor.");
              return {x:number(position.x) - (anchor === "center" ? area.width / 2 : 0),
                y:number(position.y) - (anchor === "center" ? area.height / 2 : 0)};
            }
            if (!["auto", "viewport-center", "scene-center"].includes(position)) throw new Error("Use a valid position.");
            const scene = previous.filter(item => !item.isDeleted);
            if (position === "auto" && autoRight && scene.length) {
              const box = bounds(scene);
              return {x:box.x + box.width + 40, y:box.y};
            }
            const target = position === "scene-center" && scene.length ? bounds(scene) : {
              x:-(view.scrollX ?? 0), y:-(view.scrollY ?? 0), width:viewportWidth() / viewZoom, height:viewportHeight() / viewZoom,
            };
            return {x:target.x + (target.width - area.width) / 2, y:target.y + (target.height - area.height) / 2};
          };
          const placeElements = (added, position, previous, autoRight) => {
            if (!added.length) return;
            const box = bounds(added), target = placement(position, box, previous, autoRight);
            for (const item of added) { item.x += target.x - box.x; item.y += target.y - box.y; }
          };
          const focusElements = (focus, added) => {
            if (!focus || !added.length) return;
            const area = bounds(added);
            const factor = number(focus?.viewportZoomFactor, 1);
            if (factor <= 0) throw new Error("The viewport zoom factor must be positive.");
            const zoom = Math.max(0.1, Math.min(30, viewZoom * factor));
            nextView = {zoom: {value:zoom}, scrollX:viewportWidth() / (2 * zoom) - area.x - area.width / 2,
              scrollY:viewportHeight() / (2 * zoom) - area.y - area.height / 2};
          };
          const add = async (skeleton, options = {}) => {
            if (!Array.isArray(skeleton) || skeleton.length > 5000) throw new Error("Expected an element array.");
            const normalized = skeleton.map(item => {
              if (!item || typeof item !== "object" || !["rectangle","diamond","ellipse","line","arrow","freedraw","text","image","frame","embeddable"].includes(item.type)) throw new Error("Unsupported drawing element.");
              const result = {...item, ...style(item.style)}; delete result.style;
              if (result.type === "image" && result.source != null) {
                const source = result.source;
                const dataURL = source.kind === "dataURL" ? source.dataURL :
                  source.kind === "base64" ? `data:${source.mimeType};base64,${source.data}` : null;
                if (!dataURL) throw new Error("Use inline image data or a matching image file entry.");
                const id = crypto.randomUUID();
                addFiles({[id]: {id, dataURL, mimeType:dataURL.slice(5, dataURL.indexOf(";")), created:Date.now()}});
                result.fileId = id;
                result.status = "saved";
                delete result.source;
              }
              for (const key of ["x","y","width","height"]) if (result[key] !== undefined) result[key] = number(result[key]);
              if (result.width < 0 || result.height < 0) throw new Error("Element dimensions cannot be negative.");
              if (typeof result.label === "string") result.label = {text:result.label,textAlign:"center",verticalAlign:"middle"};
              if (result.link && !/^(https?:|mailto:|#)/i.test(result.link)) throw new Error("Use an HTTP, HTTPS or mail link.");
              return result;
            });
            const converted = await helper.createElements(normalized, {regenerateIds:false,...options});
            if (!Array.isArray(converted)) throw new Error("The canvas returned invalid elements.");
            for (const item of converted) { if (elements.some(old => old.id === item.id)) throw new Error(`Element id already exists: ${item.id}`); createdIds.push(item.id); elements.push(item); }
            return converted;
          };
          for (const op of payload.ops) {
            if (!op || typeof op !== "object") throw new Error("Each operation must be an object.");
            switch (op.op) {
              case "add": {
                const input = typeof op.elements === "string" ? JSON.parse(op.elements) : op.elements;
                const previous = elements.slice();
                const added = await add(input, {layout:op.layout,layoutOptions:op.layoutOptions,regenerateIds:op.regenerateIds === true}); addFiles(op.files);
                if (op.position != null) placeElements(added, op.position, previous, true);
                else if (op.place?.relativeToId) { const base = find(op.place.relativeToId), b = bounds(added), gap = number(op.place.gap,40); let x=base.x+base.width+gap, y=base.y;
                  if (op.place.position === "left") x=base.x-b.width-gap; else if (op.place.position === "above") {x=base.x;y=base.y-b.height-gap;} else if (op.place.position === "below") {x=base.x;y=base.y+base.height+gap;}
                  for (const item of added) { item.x += x-b.x; item.y += y-b.y; } }
                focusElements(op.focus, added);
                break;
              }
              case "addLabeledShape": {
                if (typeof op.text !== "string" || !op.text.trim()) throw new Error("Enter a label for the shape.");
                const preset = shapeStyle(op.stylePreset, op.style);
                const lines = op.text.split("\n");
                const width = Math.max(120, Math.max(...lines.map(line => line.length)) * (preset.fontSize * 0.65) + 40);
                const height = Math.max(64, lines.length * (preset.fontSize * 1.25) + 32);
                const existing = elements.filter(item => !item.isDeleted);
                const area = existing.length ? bounds(existing) : {x:-40,y:0,width:0};
                await add([{type:op.shape??"rectangle",x:number(op.x,area.x+area.width+40),y:number(op.y,area.y),
                  width:number(op.width,width),height:number(op.height,height),
                  label:{text:op.text,textAlign:"center",verticalAlign:"middle",fontSize:preset.fontSize,fontFamily:preset.fontFamily},...preset}]);
                break;
              }
              case "update": {
                const item = find(op.id), patch = op.patch ?? {};
                Object.assign(item, style(patch.style));
                if (patch.bounds) for (const key of ["x","y","width","height"]) if (patch.bounds[key] !== undefined) item[key] = number(patch.bounds[key]);
                if (item.width < 0 || item.height < 0) throw new Error("Element dimensions cannot be negative.");
                for (const key of ["locked","containerId"]) if (Object.hasOwn(patch,key)) item[key] = patch[key];
                if (Object.hasOwn(patch,"link")) { if (patch.link && !/^(https?:|mailto:|#)/i.test(patch.link)) throw new Error("Use an HTTP, HTTPS or mail link."); item.link=patch.link; }
                if (patch.text !== undefined && item.type === "text") { item.text=String(patch.text); item.originalText=item.text; }
                if (patch.label !== undefined) { const text=elements.find(text=>text.type==="text"&&text.containerId===item.id&&!text.isDeleted); if(text){text.text=String(patch.label);text.originalText=text.text;touch(text);} else {const [created] = await add([{type:"text",text:String(patch.label),x:item.x+8,y:item.y+8,fontSize:20,containerId:item.id}]); item.boundElements=[...(item.boundElements??[]),{id:created.id,type:"text"}];} }
                touch(item); break;
              }
              case "move": { const item=find(op.id), dx=number(op.dx),dy=number(op.dy); item.x+=dx;item.y+=dy;touch(item); for(const bound of elements.filter(text=>text.type==="text"&&text.containerId===item.id)){bound.x+=dx;bound.y+=dy;touch(bound);} break; }
              case "resize": { const item=find(op.id), w=number(op.width,item.width+number(op.dw)),h=number(op.height,item.height+number(op.dh)); if(w<0||h<0)throw new Error("Element dimensions cannot be negative.");
                const anchor = op.anchor ?? "topLeft";
                if (!["center","topLeft","topRight","bottomLeft","bottomRight"].includes(anchor)) throw new Error("Invalid resize anchor.");
                if(anchor==="center"){item.x+=(item.width-w)/2;item.y+=(item.height-h)/2;}
                if(anchor.endsWith("Right"))item.x+=item.width-w;
                if(anchor.startsWith("bottom"))item.y+=item.height-h;
                if(item.points){const sx=item.width?w/item.width:1,sy=item.height?h/item.height:1;item.points=item.points.map(([x,y])=>[x*sx,y*sy]);} item.width=w;item.height=h;touch(item);break; }
              case "delete": { const item=find(op.id);item.isDeleted=true;touch(item);for(const child of elements){if(child.containerId===item.id){child.isDeleted=true;touch(child);}if(child.frameId===item.id){child.frameId=null;touch(child);}}break; }
              case "wrap": case "createFrame": { const targets=(op.targetIds??[]).map(find), b=bounds(targets), padding=number(op.padding,24), type=op.op==="createFrame"?"frame":op.shape??"rectangle";
                const preset = shapeStyle(op.stylePreset, op.style);
                const skeleton = [{type,x:b.x-padding,y:b.y-padding,width:b.width+2*padding,height:b.height+2*padding,name:op.name,...preset}];
                if (typeof op.label === "string" && op.label.trim()) {
                  const above = op.labelPosition === "above";
                  skeleton.push({type:"text", text:op.label,x:b.x-padding+(above?0:8),
                    y:b.y-padding+(above?-preset.fontSize-8:8),fontSize:preset.fontSize,fontFamily:preset.fontFamily,
                    strokeColor:preset.strokeColor});
                }
                const added=await add(skeleton); const wrapper=added.find(item=>item.type===type);
                if(type==="frame")for(const target of targets){target.frameId=wrapper.id;touch(target);} else {const group=crypto.randomUUID();for(const target of [...targets,...added]){target.groupIds=[...(target.groupIds??[]),group];touch(target);}}
                elements=elements.filter(item=>!added.includes(item));const index=Math.min(...targets.map(item=>elements.indexOf(item)));elements.splice(Math.max(0,index),0,...added);break; }
              case "setFrame": { if(op.frameId!==null&&find(op.frameId).type!=="frame")throw new Error("Choose a frame element.");for(const id of op.targetIds??[]){const item=find(id);if(item.id===op.frameId||item.type==="frame")throw new Error("Frames cannot contain themselves or other frames.");item.frameId=op.frameId;touch(item);}break; }
              case "connect": { const from=find(op.from),to=find(op.to),fx=from.x+from.width/2,fy=from.y+from.height/2,tx=to.x+to.width/2,ty=to.y+to.height/2,dx=tx-fx,dy=ty-fy;
                const edge=item=>Math.min(Math.abs(dx)>0?item.width/2/Math.abs(dx):Infinity,Math.abs(dy)>0?item.height/2/Math.abs(dy):Infinity);
                const a=Math.min(edge(from),0.45),b=Math.min(edge(to),0.45),x=fx+dx*a,y=fy+dy*a,ex=tx-dx*b,ey=ty-dy*b;
                const settings = op.arrow ?? {};
                const [arrow]=await add([{type:"arrow",x,y,width:Math.abs(ex-x),height:Math.abs(ey-y),points:[[0,0],[ex-x,ey-y]],
                  startArrowhead: Object.hasOwn(settings,"startArrowhead") ? settings.startArrowhead : null,
                  endArrowhead: Object.hasOwn(settings,"endArrowhead") ? settings.endArrowhead : "arrow",
                  label: settings.label, elbowed: settings.elbowed === true, ...style(settings)}]);
                arrow.startBinding={elementId:from.id,focus:0,gap:0};arrow.endBinding={elementId:to.id,focus:0,gap:0};
                for(const item of [from,to]){item.boundElements=[...(item.boundElements??[]),{id:arrow.id,type:"arrow"}];touch(item);}break; }
              case "mermaid": {
                const convert = helper.mermaidToElements ?? helper.convertMermaidToExcalidraw;
                if (typeof convert !== "function") throw new Error("Mermaid conversion is unavailable.");
                if (typeof op.definition !== "string" || !op.definition.trim() || op.definition.length > 100000)
                  throw new Error("Enter a Mermaid definition of at most 100,000 characters.");
                const previous = elements.slice();
                const result = await convert.call(helper, op.definition.trim(), {regenerateIds:op.regenerateIds !== false});
                const added = await add(result.elements);
                addFiles(result.files);
                placeElements(added, op.position ?? "auto", previous, true);
                focusElements(op.focus, added);
                break;
              }
              case "latex":
              case "math": {
                const request = op.op === "latex" ? {workspace:"formula",source:op.latex,color:op.color??"#1e1e1e"} : op.math;
                const math = await (await mathRenderer()).render(request);
                const width = Math.max(1, Math.min(10000, number(op.width, op.height == null ? math.width : math.width * op.height / math.height)));
                const height = Math.max(1, Math.min(10000, number(op.height, math.height * width / math.width)));
                const {x,y} = op.op === "math" ? placement(op.position ?? "auto", {width,height}, elements) : {x:number(op.x),y:number(op.y)};
                const id = crypto.randomUUID();
                files[id] = {id,mimeType:"image/svg+xml",dataURL:"data:image/svg+xml;base64,"+btoa(unescape(encodeURIComponent(math.svg))),created:Date.now()};
                const added = await add([{type:"image",x,y,width,height,fileId:id,status:"saved",scale:[1,1]}]);
                focusElements(op.focus, added);
                break;
              }
              default: throw new Error(`Unsupported operation: ${op.op}`);
            }
          }
          if (payload.camera) {
            const {x,y,width,height} = payload.camera;
            if (!(number(width) > 0) || !(number(height) > 0)) throw new Error("Camera dimensions must be positive.");
            const zoom = Math.max(0.1, Math.min(30, Math.min(viewportWidth() / width, viewportHeight() / height)));
            nextView = {zoom: {value: zoom}, scrollX: viewportWidth() / (2 * zoom) - number(x) - width / 2,
              scrollY: viewportHeight() / (2 * zoom) - number(y) - height / 2};
          }
          if (canvasContextId() !== context || JSON.stringify(api.getSceneElementsIncludingDeleted?.() ?? api.getSceneElements()) !== original)
            throw new Error("The drawing changed while preparing edits. Read it again before retrying.");
          if(elements.length>50000)throw new Error("The drawing would contain too many elements.");
          const live=new Set(elements.filter(item=>!item.isDeleted).map(item=>item.id));
          for(const item of elements){if(item.boundElements)item.boundElements=item.boundElements.filter(bound=>live.has(bound.id));if(item.startBinding&&!live.has(item.startBinding.elementId))item.startBinding=null;if(item.endBinding&&!live.has(item.endBinding.elementId))item.endBinding=null;}
          if (payload.dryRun === true) {
            post("canvas.operationsApplied", {contextId:context,dryRun:true,createdIds,operationCount:payload.ops.length}, message.messageId);
            break;
          }
          api.addFiles(Object.values(files));
          api.updateScene({elements, ...(nextView ? {appState:nextView} : {}),captureUpdate:"IMMEDIATELY"});
          if (loadedFileId) post("document.changed", { fileId: loadedFileId, isDirty: true, contentDirty: true });
          post("canvas.operationsApplied",{contextId:context,createdIds},message.messageId);break;
        }
        case "canvas.createElements": {
          if (message.payload.contextId !== canvasContextId() || !Array.isArray(message.payload.elements)) throw new Error("The proposal canvas changed.");
          if (typeof helper.createElements !== "function") throw new Error("The canvas cannot convert drawing elements.");
          const elements = await helper.createElements(message.payload.elements.map(element => element.label
            ? {...element, label: {textAlign: "center", verticalAlign: "middle", ...element.label}} : element), {});
          if (!Array.isArray(elements)) throw new Error("The canvas returned invalid drawing elements.");
          post("canvas.elementsCreated", {elements: elements.map(element => element.type === "text" ? {...element, fontFamily: 5} : element)}, message.messageId);
          break;
        }
        case "canvas.requestMathPreview": {
          const result = await (await mathRenderer()).preview(message.payload);
          if (!result.blobData || result.blobData.length > 16000000) throw new Error("The math preview is too large.");
          post("canvas.mathPreview", result, message.messageId);
          break;
        }
        case "canvas.requestMermaidPreview": {
          const source = message.payload.source;
          if (typeof source !== "string" || !source.trim() || source.length > 100000) {
            throw new Error("Enter a Mermaid definition of at most 100,000 characters.");
          }
          const convert = helper.mermaidToElements ?? helper.convertMermaidToExcalidraw;
          if (typeof convert !== "function") throw new Error("The canvas core does not support Mermaid previews.");
          // Conversion and export are pure: never insert, clear or load a scene to make a preview.
          const converted = await convert.call(helper, source.trim(), { regenerateIds: true });
          if (!Array.isArray(converted?.elements) || !converted.elements.length) {
            throw new Error("The definition did not produce a diagram.");
          }
          const result = await helper.exportElementsToBlob(converted.elements, converted.files ?? {}, {
            withBackground: true, exportWithDarkMode: false, viewBackgroundColor: "#ffffff", exportScale: 1, mimeType: "image/png",
          });
          if (typeof result?.blobData !== "string" || !result.blobData.length || result.blobData.length > 16000000) {
            throw new Error("The Mermaid preview is incomplete or too large.");
          }
          post("canvas.mermaidPreview", { blobData: result.blobData }, message.messageId);
          break;
        }

        case "document.requestExport": {
          const { contextId, format, theme, withBackground, embedScene, scale, exportID } = message.payload;
          const assertExportContext = () => {
            if (!contextId || contextId !== canvasContextId() || isApplyingDocument) {
              throw new Error("The drawing has changed or is still loading. Open Export again.");
            }
          };
          const reply = payload => post("document.export", { contextId, format, ...payload }, message.messageId);
          if (format === "png-release") {
            if (nativePngExports.delete(exportID)) {
              try { helper.cancelNativePngExport?.(exportID); }
              finally { helper.releaseNativePngExport?.(exportID); }
            }
            reply({ exportID });
            break;
          }
          assertExportContext();
          if (format === "png-status" || format === "png-chunk") {
            const job = nativePngExports.get(exportID);
            if (!job || job.contextId !== contextId) throw new Error("The PNG export is no longer available.");
            if (format === "png-status") reply({ ...job, exportID });
            else {
              if (job.status !== "finished") throw new Error("The PNG export is still encoding.");
              reply(await helper.readNativePngExportChunk(exportID, message.payload.offset, message.payload.length));
            }
            break;
          }
          if (format === "snapshot") {
            const snapshot = await helper.getCurrentFileSnapshot();
            assertExportContext();
            const document = JSON.parse(JSON.stringify({
              ...documentMetadata,
              type: documentMetadata.type ?? "excalidraw", version: documentMetadata.version ?? 2,
              source: documentMetadata.source ?? "https://excalidrawz.com",
              elements: snapshot.elements ?? [], appState: snapshot.appState ?? {}, files: snapshot.files ?? {},
            }));
            post("document.export", { contextId, format, document }, message.messageId);
            break;
          }
          if (!["png", "svg", "png-measure", "png-begin"].includes(format) || !["light", "dark"].includes(theme) ||
              typeof withBackground !== "boolean" || typeof embedScene !== "boolean" ||
              !Number.isInteger(scale) || scale < 1 || scale > 3 || !Array.isArray(message.payload.document?.elements)) {
            throw new Error("Invalid drawing export options.");
          }
          const document = JSON.parse(JSON.stringify(message.payload.document));
          const elements = document.elements.filter(element => !element.isDeleted);
          if (!elements.length) throw new Error("Add something to the drawing before exporting an image.");
          const files = document.files ?? {};
          const background = document.appState?.viewBackgroundColor ?? "#ffffff";
          if (format === "png-measure") {
            const supported = ["measureNativePngExport", "startNativePngExport", "readNativePngExportChunk", "releaseNativePngExport"]
              .every(name => typeof helper[name] === "function");
            reply(supported ? { supported, ...await helper.measureNativePngExport({ elements, options: { exportScale: scale } }) } : { supported });
            break;
          }
          if (format === "png-begin") {
            if (nativePngExports.size || typeof helper.startNativePngExport !== "function") throw new Error("PNG encoding is unavailable.");
            nativePngExports.set(exportID, { contextId, status: "encoding", progress: 0 });
            try {
              const started = await helper.startNativePngExport({ exportID, elements, files, options: {
                exportEmbedScene: embedScene, withBackground, exportWithDarkMode: theme === "dark",
                exportScale: scale, viewBackgroundColor: background, allowLargeScene: message.payload.allowLargeScene === true,
              }});
              if (!started?.accepted || started.exportID !== exportID) throw new Error(started?.code ?? "PNG export was rejected.");
              reply({ exportID });
            } catch (error) {
              nativePngExports.delete(exportID);
              helper.cancelNativePngExport?.(exportID);
              helper.releaseNativePngExport?.(exportID);
              throw error;
            }
            break;
          }
          let renderScale = scale;
          const maxPreview = message.payload.previewMaxDimension;
          if (format === "png" && Number.isSafeInteger(maxPreview) && maxPreview > 0 && maxPreview <= 1024) {
            const bounds = helper._getCommonBounds?.(elements);
            const longest = bounds && Math.max(bounds[2] - bounds[0], bounds[3] - bounds[1]);
            if (!Number.isFinite(longest) || longest < 0) throw new Error("Cannot measure the export preview.");
            renderScale = Math.min(1, maxPreview / (longest + 32));
          }
          const result = format === "svg"
            ? await helper.exportElementsToSvg(elements, files, embedScene, withBackground, theme === "dark", 1, background)
            : await helper.exportElementsToBlob(elements, files, { exportEmbedScene: embedScene,
              withBackground, exportWithDarkMode: theme === "dark", exportScale: renderScale,
              viewBackgroundColor: background, mimeType: "image/png" });
          assertExportContext();
          const content = format === "svg" ? result?.svg : result?.blobData;
          if (typeof content !== "string" || !content.length || content.length > 64000000) {
            throw new Error("The exported image is incomplete or too large. Try a smaller scale.");
          }
          post("document.export", { ...result, contextId, format }, message.messageId);
          break;
        }

        case "canvas.requestPresentationFrames": {
          assertPresentationContext(message.payload.contextId);
          const scene = presentationScene(helper);
          const frames = await Promise.all(scene.elements.filter(isPresentationFrame).map(async (frame, index) => ({
            id: frame.id, title: frame.name?.trim() || `Slide ${index + 1}`,
            renderKey: await presentationRenderKey(frame, scene),
          })));
          assertPresentationContext(message.payload.contextId);
          post("canvas.presentationFrames", { contextId: message.payload.contextId, frames, background: scene.background }, message.messageId);
          break;
        }

        case "canvas.requestPresentationPreview": {
          const { contextId, frameId, renderKey, theme } = message.payload;
          assertPresentationContext(contextId);
          const scene = presentationScene(helper);
          const frame = scene.elements.find(element => element.id === frameId && isPresentationFrame(element));
          if (!frame || await presentationRenderKey(frame, scene) !== renderKey) throw new Error("The presentation frame has changed. Refresh its preview.");
          if (theme !== "dark" && theme !== "light") throw new Error("Invalid presentation theme.");
          // Keep frame clipping and bound text/image rendering in the shared core.
          const preview = await helper.exportElementsToBlob(scene.elements.filter(element => element.frameId === frame.id), undefined, {
            exportingFrame: { ...frame }, withBackground: true, exportWithDarkMode: theme === "dark",
            viewBackgroundColor: scene.background, exportScale: Math.min(1, 2400 / Math.max(frame.width, frame.height)),
          });
          assertPresentationContext(contextId);
          const current = presentationScene(helper);
          const currentFrame = current.elements.find(element => element.id === frameId && isPresentationFrame(element));
          if (!currentFrame || await presentationRenderKey(currentFrame, current) !== renderKey) throw new Error("The presentation frame changed while rendering.");
          if (!preview?.blobData || preview.blobData.length > 16000000) throw new Error("The presentation preview is too large or incomplete.");
          post("document.preview", { ...preview, contextId, frameId, renderKey }, message.messageId);
          break;
        }

        case "canvas.prepareScreenAnnotation": {
          const { contextId, options } = message.payload;
          if (!isScreenAnnotation || !hasDocument || isApplyingDocument || isInsertingContent || contextId !== loadedFileId)
            throw new Error("The annotation canvas has changed or is still loading.");
          const document = helper.createScreenAnnotationDocument(options);
          post("canvas.screenAnnotationPrepared", { contextId, document }, message.messageId);
          break;
        }

        case "canvas.insertScreenAnnotation": {
          const { contextId, document } = message.payload;
          if (!hasDocument || isApplyingDocument || isInsertingContent || contextId !== loadedFileId)
            throw new Error("The target drawing has changed or is still loading.");
          isInsertingContent = true;
          try {
            helper.insertScreenAnnotationDocument(document, { columns: 4, gap: 40,
              focus: { mode: "center", animate: false }, captureUpdate: "IMMEDIATELY" });
            await waitForCanvasPaint();
            post("canvas.screenAnnotationInserted", { contextId }, message.messageId);
          } finally { isInsertingContent = false; }
          break;
        }

        case "canvas.updateScreenAnnotation": {
          const { contextId, action } = message.payload;
          if (!isScreenAnnotation || !hasDocument || isApplyingDocument || isInsertingContent || contextId !== loadedFileId)
            throw new Error("The annotation canvas has changed or is still loading.");
          const api = helper._api;
          isApplyingDocument = true;
          try {
            if (action !== "clear") throw new Error("The annotation action is not supported.");
              api.updateScene({ elements: [], appState: { selectedElementIds: {}, selectedGroupIds: {},
                editingGroupId: null, editingTextElement: null, selectedLinearElement: null, newElement: null, multiElement: null },
                captureUpdate: "IMMEDIATELY" });
            await waitForCanvasPaint();
            post("canvas.screenAnnotationUpdated", { contextId }, message.messageId);
          } finally {
            isApplyingDocument = false;
            queueAnnotationSelection();
          }
          break;
        }

        case "canvas.setAnnotationProperties": {
          applyAnnotationProperties(helper, message.payload);
          post("canvas.annotationPropertiesApplied", { contextId: loadedFileId }, message.messageId);
          break;
        }

        case "document.open": {
          if (isInsertingContent) throw new Error("Wait for the current insertion to finish before opening another document.");
          const document = message.payload.document;
          const fileId = message.payload.fileId;
          if (!document || typeof document !== "object" || Array.isArray(document)) {
            throw new Error("The document.open payload is invalid.");
          }
          if (typeof fileId !== "string" || !fileId) {
            throw new Error("The document.open fileId is invalid.");
          }

          isApplyingDocument = true;
          // A failed load may have already replaced elements. Release the old save identity
          // now and publish the new identity only once the target scene has painted.
          hasDocument = false;
          readOnlyDocument = message.payload.readOnly === true;
          loadedFileId = null;
          documentMetadata = {};
          for (const streamId of snapshotRequests.keys()) {
            post("document.snapshotStreamFailed", { streamId, message: snapshotContextChanged });
          }
          snapshotRequests.clear();
          const result = isScreenAnnotation
            ? await loadScreenAnnotation(helper, document, fileId, message.messageId)
            : await helper.loadFileBuffer(new TextEncoder().encode(JSON.stringify(document)), fileId, message.messageId);
          if (
            !result ||
            result.fileId !== fileId ||
            result.requestId !== message.messageId
          ) {
            throw new Error("Excalidraw returned an invalid file load acknowledgement.");
          }
          if (isScreenAnnotation) {
            // Complete preparation before acknowledging the scene, so native can reveal it atomically.
            await helper.toggleColorTheme("light");
            await helper.applyUserSettings({
              currentItemStrokeColor: "#e03131", currentItemStrokeWidthKey: "medium", currentItemStrokeWidth: 2,
            });
            await helper.prepareCanvas({ clearHistory: true, transparent: true, activeTool: "laser", appState: {
              gridModeEnabled: false, zenModeEnabled: true, viewModeEnabled: false, showWelcomeScreen: false,
            } });
            trackAnnotationSelection(helper);
          }
          await waitForCanvasPaint();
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
            if (isScreenAnnotation && annotationTracking) queueAnnotationSelection();
          });
          break;
        }

        case "document.requestSnapshot": {
          const { fileId, streamId, chunkSize, includeFiles, deferWhileDrawing } = message.payload;
          ensureSnapshotContext(fileId);
          const shouldDefer = () => {
            if (!deferWhileDrawing || !isAutosaveInputBusy(helper)) return false;
            post("document.snapshotStreamFailed", { streamId, code: "autosaveDeferred" });
            return true;
          };
          if (shouldDefer()) break;

          if (typeof helper.requestCurrentFileSaveStream === "function") {
            const request = { fileId };
            snapshotRequests.set(streamId, request);
            try {
              const acknowledgement = await helper.requestCurrentFileSaveStream({ streamId, chunkSize, includeFiles, deferWhileDrawing });
              // A completed or cancelled stream has already notified native.
              if (snapshotRequests.get(streamId) !== request) break;
              ensureSnapshotContext(fileId);
              if (acknowledgement?.supported !== false) break;
            } catch (error) {
              if (snapshotRequests.get(streamId) !== request) break;
              snapshotRequests.delete(streamId);
              throw error;
            }
            snapshotRequests.delete(streamId);
          }

          if (shouldDefer()) break;
          const snapshot = await helper.getCurrentFileSnapshot();
          ensureSnapshotContext(fileId);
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
          const { contextId } = message.payload;
          const assertPreviewContext = () => {
            if (contextId != null && (contextId !== canvasContextId() || isApplyingDocument || isInsertingContent)) {
              throw new Error("The drawing has changed or is still loading.");
            }
          };
          assertPreviewContext();
          const api = helper._api;
          const document = contextId == null ? message.payload.document : {
            elements: api?.getSceneElements?.(),
            appState: api?.getAppState?.(),
            files: api?.getFiles?.(),
          };
          if (!document || typeof document !== "object" || Array.isArray(document) ||
              (contextId != null && !Array.isArray(document.elements))) {
            throw new Error("The document.requestPreview payload is invalid.");
          }

          const appState = {
            ...(document.appState ?? {}),
            theme: message.payload.theme,
          };
          const maxEdge = message.payload.maxViewportEdge;
          if (message.payload.fitToElements !== true && Number.isSafeInteger(maxEdge) && maxEdge > 0) {
            const liveState = helper._api?.getAppState?.() ?? {};
            const width = Number(appState.width ?? liveState.width);
            const height = Number(appState.height ?? liveState.height);
            const scale = maxEdge / Math.max(width, height);
            if (width > 0 && height > 0 && scale > 0 && scale < 1) {
              // Scale viewport dimensions and zoom together to preserve the saved framing.
              const zoom = appState.zoom ?? liveState.zoom;
              const value = Number(zoom?.value);
              appState.width = Math.max(1, Math.round(width * scale));
              appState.height = Math.max(1, Math.round(height * scale));
              appState.zoom = { ...zoom, value: (Number.isFinite(value) && value > 0 ? value : 1) * scale };
            }
          }
          const preview = message.payload.fitToElements === true
            ? await helper.exportElementsToBlob(document.elements ?? [], document.files ?? {}, {
              withBackground: true, exportWithDarkMode: message.payload.theme === "dark",
              viewBackgroundColor: document.appState?.viewBackgroundColor ?? "#ffffff", exportScale: 1,
            }) : await helper.exportViewportToBlob({
            elements: document.elements ?? [],
            appState,
            files: contextId == null ? document.files ?? {} : document.files,
          });
          assertPreviewContext();
          post("document.preview", contextId == null ? preview : { ...preview, contextId }, message.messageId);
          break;
        }

        case "canvas.insertContent": {
          await insertContent(message.payload, helper);
          post("canvas.contentInserted", { contextId: message.payload.contextId }, message.messageId);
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

        case "canvas.performCommand": {
          if (isApplyingDocument || isInsertingContent || !canvasContextId() || message.payload.contextId !== canvasContextId())
            throw new Error("The target canvas has changed or is still loading.");
          switch (message.payload.command) {
            case "undo": await helper.undo(); break;
            case "redo": await helper.redo(); break;
            case "delete-selection": helper.toggleToolbarAction("Backspace"); break;
            case "select-all": {
              const api = helper._api;
              if (!api?.getSceneElements || !api?.updateScene) throw new Error("The canvas is not ready for selection.");
              const state = api.getAppState?.() ?? {};
              if (state.viewModeEnabled || state.selectedLinearElement?.isEditing)
                throw new Error("Selection is unavailable in the current editing mode.");
              api.updateScene({ appState: { selectedElementIds: Object.fromEntries(api.getSceneElements()
                .filter(element => !element.isDeleted && !element.locked && !(element.type === "text" && element.containerId))
                .map(element => [element.id, true])), selectedGroupIds: {}, editingGroupId: null, selectedLinearElement: null } });
              break;
            }
            case "zoom-fit": await helper.zoomToFit({}); break;
            case "zoom-reset": await helper.zoomTo(1); break;
            case "zoom-in":
            case "zoom-out": {
              const camera = await helper.getCamera();
              if (isApplyingDocument || message.payload.contextId !== canvasContextId())
                throw new Error("The target canvas has changed or is still loading.");
              const zoom = Number(camera?.zoom?.value ?? camera?.zoom);
              if (!Number.isFinite(zoom) || zoom <= 0) throw new Error("The canvas camera is not ready.");
              await helper.zoomTo(Math.max(0.1, Math.min(30, zoom * (message.payload.command === "zoom-in" ? 1.25 : 0.8))));
              break;
            }
            default: throw new Error("The requested canvas command is not supported.");
          }
          break;
        }

        case "canvas.setCollaborationProfile": {
          const username = message.payload.username;
          if (typeof username !== "string" || !username.trim()) {
            throw new Error("The collaboration display name must not be empty.");
          }
          const profile = { username };
          let previous = {};
          try { previous = JSON.parse(window.localStorage.getItem("excalidraw-collab")) || {}; } catch {}
          window.localStorage.setItem("excalidraw-collab", JSON.stringify({ ...previous, ...profile }));
          await helper.setExcalidrawCollabInfo(profile);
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
          if (key !== "escape") {
            throw new Error(`The canvas keyboard action '${key}' is not supported.`);
          }
          helper.toggleToolbarAction("Escape");
          break;
        }

        case "canvas.requestPreferences": {
          const preferences = await helper.getCanvasPreferences();
          post("canvas.preferencesChanged", { preferences: preferences ?? {} }, message.messageId);
          break;
        }

        case "canvas.setPreferences": {
          const context = message.payload.contextId;
          if (context != null && (context !== canvasContextId() || isApplyingDocument))
            throw new Error("The active drawing changed.");
          await helper.setCanvasPreferences(message.payload.preferences);
          if (context != null) {
            const preferences = await helper.getCanvasPreferences();
            if (context !== canvasContextId()) throw new Error("The active drawing changed.");
            post("canvas.preferencesChanged", { preferences: preferences ?? {} }, message.messageId);
          }
          break;
        }

        case "canvas.setDrawingSettings": {
          await helper.applyUserSettings(message.payload.settings);
          break;
        }

        case "canvas.setFreehandAutoClose": {
          helper.setFreehandAutoCloseEnabled?.(message.payload.enabled);
          break;
        }

        case "canvas.search": {
          const results = await helper.searchElements(message.payload.query, {
            highlightOnCanvas: true,
            caseSensitive: message.payload.caseSensitive,
          });
          post("canvas.searchResults", { results: Array.isArray(results) ? results : [] }, message.messageId);
          break;
        }

        case "canvas.focusSearchResult": {
          await helper.focusSearchResult(message.payload.elementId);
          break;
        }

        case "canvas.clearSearch": {
          await helper.clearCanvasHighlights();
          break;
        }
      }
    } catch (error) {
      if (message.event === "document.open") isApplyingDocument = false;
      post(
        "bridge.error",
        { message: error instanceof Error ? error.message : String(error) },
        message.messageId,
      );
    }
  };

  window.chrome?.webview?.addEventListener("message", (event) => {
    const message = event.data;
    if (message?.event !== "document.open") {
      void receive(message);
      return;
    }

    // Native can retry after a timeout even while the core is still applying the old scene.
    const open = () => receive(message);
    const pending = documentOpenQueue ? documentOpenQueue.then(open, open) : open();
    documentOpenQueue = pending;
    const clear = () => { if (documentOpenQueue === pending) documentOpenQueue = null; };
    void pending.then(clear, clear);
  });
})();
