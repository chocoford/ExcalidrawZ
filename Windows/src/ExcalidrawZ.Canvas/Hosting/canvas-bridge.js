(() => {
  const protocolVersion = 1;
  const sceneKeys = new Set(["elements", "appState", "files"]);
  let coreReady = false;
  let hasDocument = false;
  let isApplyingDocument = false;
  let shouldHandleKeyboard = true;
  let documentMetadata = {};
  let loadedFileId = null;
  let isInsertingContent = false;
  let mathRuntimePromise;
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
          "document.requestExport",
          "canvas.setTheme",
          "canvas.setTool",
          "canvas.toggleToolLock",
          "canvas.keyboardAction",
          "canvas.preferences",
          "canvas.drawingSettings",
          "canvas.search",
          "canvas.insertContent",
          "canvas.requestMermaidPreview",
          "canvas.requestMathPreview",
          "canvas.presentation",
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

    if (message.event === "onStateChanged" && (hasDocument || canvasContextId()?.startsWith("room:")) && !isApplyingDocument) {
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
      const command = { n: "new-file", o: "open-file", s: "save-file", w: "close-file" }[event.key.toLowerCase()];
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

  const canvasContextId = () => loadedFileId ??
    (location.hash.startsWith("#room=") ? `room:${decodeURIComponent(location.hash.slice(6))}` : null);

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
      switch (message.event) {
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
          const { contextId, format, theme, withBackground, embedScene, scale } = message.payload;
          const assertExportContext = () => {
            if (!contextId || contextId !== canvasContextId() || isApplyingDocument) {
              throw new Error("The drawing has changed or is still loading. Open Export again.");
            }
          };
          assertExportContext();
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
          if (!["png", "svg"].includes(format) || !["light", "dark"].includes(theme) ||
              typeof withBackground !== "boolean" || typeof embedScene !== "boolean" ||
              !Number.isInteger(scale) || scale < 1 || scale > 3 || !Array.isArray(message.payload.document?.elements)) {
            throw new Error("Invalid drawing export options.");
          }
          const document = JSON.parse(JSON.stringify(message.payload.document));
          const elements = document.elements.filter(element => !element.isDeleted);
          if (!elements.length) throw new Error("Add something to the drawing before exporting an image.");
          const files = document.files ?? {};
          const background = document.appState?.viewBackgroundColor ?? "#ffffff";
          const result = format === "svg"
            ? await helper.exportElementsToSvg(elements, files, embedScene, withBackground, theme === "dark", 1, background)
            : await helper.exportElementsToBlob(elements, files, { exportEmbedScene: embedScene,
              withBackground, exportWithDarkMode: theme === "dark", exportScale: scale,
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
          await waitForCanvasPaint();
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
          const preview = message.payload.fitToElements === true
            ? await helper.exportElementsToBlob(document.elements ?? [], document.files ?? {}, {
              withBackground: true, exportWithDarkMode: message.payload.theme === "dark",
              viewBackgroundColor: document.appState?.viewBackgroundColor ?? "#ffffff", exportScale: 1,
            }) : await helper.exportViewportToBlob({
            elements: document.elements ?? [],
            appState,
            files: document.files ?? {},
          });
          post("document.preview", preview, message.messageId);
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
          await helper.setCanvasPreferences(message.payload.preferences);
          break;
        }

        case "canvas.setDrawingSettings": {
          await helper.applyUserSettings(message.payload.settings);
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
    void receive(event.data);
  });
})();
