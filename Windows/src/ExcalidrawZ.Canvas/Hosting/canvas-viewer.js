(() => {
  const isViewer = new URLSearchParams(location.search ?? "").get("viewer") === "1";
  const source = { enabled: false, sessionId: null, point: null, queued: false, subscriptions: [],
    generation: 0, sequence: 0, contextId: null, dirty: true, full: true, sending: false,
    versions: new Map(), files: {}, sceneState: "", inFlight: null };
  const audience = { sessionId: null, contextId: null, following: true, pointerVisible: true,
    color: "#ffa8a8", viewport: null, pointer: null, elements: new Map(), files: new Map(), fileIds: new Map(), pointerKey: null, fileSequence: 0 };
  const collaboratorId = "excalidrawz-local-viewer-presenter";
  let api, helper, post, context;
  const color = value => /^#[0-9a-f]{6}$/i.test(value ?? "") ? value.toLowerCase() : "#ffa8a8";
  const viewport = state => ({ scrollX: state.scrollX ?? 0, scrollY: state.scrollY ?? 0,
    zoom: state.zoom?.value ?? 1, width: state.width ?? window.innerWidth, height: state.height ?? window.innerHeight });
  const sceneState = state => ({ viewBackgroundColor: state.viewBackgroundColor, theme: state.theme,
    gridModeEnabled: state.gridModeEnabled, gridSize: state.gridSize, gridStep: state.gridStep });
  const version = element => `${element.version}:${element.versionNonce}:${element.index}:${element.isDeleted}`;
  const validViewport = value => value && [value.scrollX, value.scrollY, value.zoom, value.width, value.height].every(Number.isFinite)
    && value.zoom > 0 && value.width > 0 && value.height > 0;
  const pointerAt = state => {
    const point = source.point, view = viewport(state);
    return point ? { visible: true, x: (point.x - (state.offsetLeft ?? 0)) / view.zoom - view.scrollX,
      y: (point.y - (state.offsetTop ?? 0)) / view.zoom - view.scrollY, pressed: point.pressed,
      laser: state.activeTool?.type === "laser" } : { visible: false };
  };

  const sendScene = async (generation, contextId) => {
    if (!source.streamScene || source.sending || source.inFlight || !source.dirty) return;
    source.sending = true; source.dirty = false;
    try {
      const elements = api.getSceneElementsIncludingDeleted?.() ?? api.getSceneElements();
      const ids = new Set(elements.map(element => element.id));
      const full = source.full || [...source.versions.keys()].some(id => !ids.has(id)) ||
        elements.some(element => element.version < Number(source.versions.get(element.id)?.split(":")[0]));
      const nextVersions = new Map(elements.map(element => [element.id, version(element)]));
      const changed = elements.filter(element => source.versions.get(element.id) !== version(element));
      let files = api.getFiles();
      const referenced = new Set(elements.filter(element => !element.isDeleted && element.fileId).map(element => element.fileId));
      if ([...referenced].some(id => !files[id]) && helper.getCurrentFileSnapshot) {
        const snapshot = await helper.getCurrentFileSnapshot(); files = { ...snapshot.files, ...files };
      }
      if (!source.enabled || source.generation !== generation || context?.() !== contextId) return;
      const nextFiles = Object.fromEntries([...referenced].filter(id => files[id]).map(id => [id, files[id]]));
      const changedFiles = Object.fromEntries(Object.entries(nextFiles).filter(([id, file]) =>
        !source.files[id] || source.files[id].dataURL !== file.dataURL || source.files[id].mimeType !== file.mimeType));
      const state = api.getAppState(), syncedState = sceneState(state), signature = JSON.stringify(syncedState);
      if (full || changed.length || Object.keys(changedFiles).length || signature !== source.sceneState) {
        const sequence = ++source.sequence;
        source.inFlight = { sequence, contextId, generation };
        post("canvas.viewerSceneChanged", { sessionId: source.sessionId, contextId, sequence,
          ...viewport(state), pointer: pointerAt(state), scene: { reset: full, elements: full ? elements : changed,
            elementIds: elements.map(element => element.id), files: full ? nextFiles : changedFiles, appState: syncedState } });
        source.versions = nextVersions; source.files = nextFiles; source.sceneState = signature; source.full = false;
      }
    } catch (error) {
      if (source.enabled && source.generation === generation && context?.() === contextId)
        post("canvas.viewerStreamFailed", { sessionId: source.sessionId, contextId, message: String(error?.message ?? error).slice(0, 500) });
    } finally {
      if (source.generation === generation) source.sending = false;
    }
  };
  const sendSource = generation => {
    if (generation !== source.generation) return;
    source.queued = false;
    if (!source.enabled || !api || !context?.()) return;
    const contextId = context();
    if (source.contextId !== contextId) {
      source.contextId = contextId; source.full = true; source.dirty = true; source.inFlight = null;
      source.versions = new Map(); source.files = {}; source.sceneState = "";
    }
    const state = api.getAppState(), view = viewport(state);
    if (!validViewport(view)) return;
    post("canvas.viewerStateChanged", { sessionId: source.sessionId, contextId, viewport: view,
      pointer: pointerAt(state) });
    void sendScene(generation, contextId);
  };
  const queueSource = () => {
    if (!source.enabled || source.queued) return;
    source.queued = true; const generation = source.generation;
    requestAnimationFrame(() => sendSource(generation));
  };
  const hideSource = () => { source.point = null; queueSource(); };
  const onCanvas = element => !!element?.closest?.("canvas.excalidraw__canvas");
  for (const name of ["pointermove", "pointerdown", "pointerup"]) window.addEventListener(name, event => {
    if (!source.enabled) return;
    source.point = onCanvas(event.target) ? { x: event.clientX, y: event.clientY, pressed: (event.buttons & 1) !== 0 } : null;
    queueSource();
  }, true);
  window.addEventListener("pointerout", event => { if (onCanvas(event.target) && !onCanvas(event.relatedTarget)) hideSource(); }, true);
  window.addEventListener("pointercancel", hideSource, true);
  window.addEventListener("blur", hideSource);

  if (isViewer) {
    window.__excalidrawZLocalViewer = true;
    const installStyle = () => {
      const style = document.createElement("style");
      style.textContent = `.excalidraw .layer-ui__wrapper,.excalidraw .App-menu_top,.excalidraw .App-menu__left,
        .excalidraw .App-bottom-bar,.excalidraw .welcome-screen-center{display:none!important}
        html.excalidrawz-viewer-inert body{pointer-events:none}`;
      document.head.appendChild(style); document.documentElement.classList.add("excalidrawz-viewer-inert");
    };
    if (document.head) installStyle(); else document.addEventListener("DOMContentLoaded", installStyle, { once: true });
  }
  const fitCamera = view => {
    const ratio = Math.min(window.innerWidth / view.width, window.innerHeight / view.height);
    return { zoom: { value: view.zoom * ratio },
      scrollX: view.scrollX + (window.innerWidth / ratio - view.width) / (2 * view.zoom),
      scrollY: view.scrollY + (window.innerHeight / ratio - view.height) / (2 * view.zoom) };
  };
  const follow = () => {
    if (audience.following && validViewport(audience.viewport)) {
      const camera = fitCamera(audience.viewport), current = api.getAppState();
      if (camera.scrollX !== current.scrollX || camera.scrollY !== current.scrollY || camera.zoom.value !== current.zoom?.value)
        api.updateScene({ appState: camera, captureUpdate: "NEVER" });
    }
  };
  // Match macOS LocalViewerSession.applyPointerAppearance: let the shared core render
  // its collaborator cursor, pressed state and native laser trail. No substitute SVG.
  const applyPointer = () => {
    if (!isViewer || !api) return;
    const point = audience.pointer;
    const visible = audience.pointerVisible && point?.visible && Number.isFinite(point.x) && Number.isFinite(point.y);
    const key = JSON.stringify([visible, point?.x, point?.y, point?.pressed, point?.laser, audience.color]);
    if (audience.pointerKey === key) return;
    audience.pointerKey = key;
    const collaborators = new Map(api.getAppState().collaborators ?? []);
    if (visible) collaborators.set(collaboratorId, {
      pointer: { x: point.x, y: point.y, tool: point.laser ? "laser" : "pointer", laserColor: audience.color },
      button: point.pressed ? "down" : "up", color: { background: audience.color, stroke: audience.color },
    });
    else if (!collaborators.delete(collaboratorId)) return;
    api.updateScene({ collaborators, captureUpdate: "NEVER" });
  };
  window.addEventListener("resize", () => { if (isViewer && api) follow(); });
  window.excalidrawZViewer = {
    track(core, publish, getContext, options) {
      if (isViewer) return;
      helper = core; api = core._api; post = publish; context = getContext;
      for (const unsubscribe of source.subscriptions) unsubscribe?.(); source.subscriptions = [];
      source.generation++; source.queued = false; source.sending = false; source.inFlight = null;
      source.enabled = !!options.enabled; source.sessionId = options.sessionId; source.point = null;
      source.streamScene = !!options.streamScene; source.contextId = null; source.full = true; source.dirty = true;
      source.versions = new Map(); source.files = {}; source.sceneState = "";
      if (source.enabled) {
        let lastElements, lastFiles, lastState;
        const change = (elements, state, files) => {
          const signature = JSON.stringify(sceneState(state ?? api.getAppState()));
          if (elements !== lastElements || files !== lastFiles || signature !== lastState) source.dirty = true;
          lastElements = elements; lastFiles = files; lastState = signature; queueSource();
        };
        if (api.onChange) source.subscriptions.push(api.onChange(change));
        if (api.onIncrement) source.subscriptions.push(api.onIncrement(event => {
          if (event?.change?.elements && Object.keys(event.change.elements).length) { source.dirty = true; queueSource(); }
        }));
        if (api.onScrollChange) source.subscriptions.push(api.onScrollChange(queueSource));
        queueSource();
      }
    },
    acknowledge(frame) {
      const pending = source.inFlight;
      if (frame.sessionId !== source.sessionId || !pending || pending.sequence !== frame.sequence || pending.contextId !== frame.contextId || pending.generation !== source.generation) return;
      source.inFlight = null; if (source.dirty) queueSource();
    },
    configure(core, options) {
      if (!isViewer) throw new Error("This canvas is not a Viewer.");
      api = core._api;
      if (audience.sessionId !== options.sessionId) {
        audience.contextId = null; audience.pointer = null; audience.elements.clear(); audience.files.clear(); audience.fileIds.clear(); audience.pointerKey = null;
      }
      audience.sessionId = options.sessionId; audience.following = options.followCamera !== false;
      audience.pointerVisible = options.pointerVisible !== false; audience.color = color(options.pointerColor);
      document.documentElement.classList.toggle("excalidrawz-viewer-inert", audience.following);
      follow(); applyPointer();
    },
    scene(core, payload) {
      if (!isViewer || payload.sessionId !== audience.sessionId) return false;
      api = core._api;
      const scene = payload.scene, state = { ...scene.appState }, first = audience.contextId !== payload.contextId;
      const reset = first || scene.reset;
      audience.contextId = payload.contextId;
      if (reset) { audience.elements.clear(); audience.files.clear(); audience.fileIds.clear(); }
      if (first) { audience.pointer = null; audience.pointerKey = null; }
      if (payload.pointer) audience.pointer = payload.pointer;
      if (first) api.resetScene?.();
      for (const element of scene.elements ?? []) audience.elements.set(element.id, element);
      const elements = scene.elementIds ? scene.elementIds.map(id => audience.elements.get(id)).filter(Boolean) : [...audience.elements.values()];
      if (scene.elementIds) { const ids = new Set(scene.elementIds); for (const id of audience.elements.keys()) if (!ids.has(id)) audience.elements.delete(id); }
      const view = payload.viewport ?? viewport({ ...state, width: payload.width, height: payload.height,
        scrollX: payload.scrollX ?? state.scrollX, scrollY: payload.scrollY ?? state.scrollY,
        zoom: { value: payload.zoom ?? state.zoom?.value ?? 1 } });
      if (validViewport(view)) audience.viewport = view;
      delete state.width; delete state.height; delete state.offsetLeft; delete state.offsetTop;
      const camera = (first || audience.following) && validViewport(view) ? fitCamera(view) : viewport(api.getAppState());
      state.scrollX = camera.scrollX; state.scrollY = camera.scrollY;
      state.zoom = typeof camera.zoom === "number" ? { value: camera.zoom } : camera.zoom;
      state.viewModeEnabled = true; state.zenModeEnabled = true; state.selectedElementIds = {}; state.selectedGroupIds = {};
      state.activeTool = { type: "selection" };
      const files = Object.values(scene.files ?? {}).filter(file => { const prior = audience.files.get(file.id);
        if (prior?.dataURL === file.dataURL && prior?.mimeType === file.mimeType) return false;
        audience.files.set(file.id, file);
        audience.fileIds.set(file.id, `local-viewer-${audience.sessionId}-${++audience.fileSequence}`); return true;
      }).map(file => ({ ...file, id: audience.fileIds.get(file.id) }));
      if (files.length) api.addFiles(files);
      api.updateScene({ elements: elements.map(element => element.type === "image" && audience.fileIds.has(element.fileId)
          ? { ...element, fileId: audience.fileIds.get(element.fileId) } : element),
        appState: state, ...(first ? { collaborators: new Map() } : {}), captureUpdate: "NEVER" });
      follow(); applyPointer(); return reset;
    },
    pointer(core, frame) {
      if (!isViewer || frame.sessionId !== audience.sessionId || frame.contextId !== audience.contextId) return;
      api = core._api;
      if (validViewport(frame.viewport)) audience.viewport = frame.viewport;
      audience.pointer = frame.pointer; follow(); applyPointer();
    },
    hide(options) { if (options && options.sessionId !== audience.sessionId) return;
      audience.pointer = null; audience.pointerKey = null; if (isViewer && api) applyPointer(); },
  };
})();
