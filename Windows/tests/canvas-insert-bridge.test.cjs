const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const { webcrypto } = require('node:crypto');
const script = fs.readFileSync(path.join(__dirname, '../src/ExcalidrawZ.Canvas/Hosting/canvas-bridge.js'), 'utf8');

class TestElement {
  constructor(isTextEntry = false) { this.isTextEntry = isTextEntry; }
  closest() { return this.isTextEntry ? this : null; }
}

function keyEvent(type, key, overrides = {}) {
  return { type, key, target: new TestElement(), defaultPrevented: false,
    propagationStopped: false, repeat: false, isComposing: false,
    ctrlKey: false, metaKey: false, altKey: false, shiftKey: false,
    preventDefault() { this.defaultPrevented = true; },
    stopImmediatePropagation() { this.propagationStopped = true; },
    ...overrides };
}

async function harness(overrides = {}, globals = {}, loadDocument = true) {
  const posts = [], calls = [], listeners = {};
  let receive;
  const helper = {
    loadFileBuffer: async (_, fileId, requestId) => ({ fileId, requestId }),
    insertFromMermaid: async (...args) => calls.push(['mermaid', ...args]),
    insertMathImage: async (...args) => calls.push(['latex', ...args]),
    loadPDFViewer: async (...args) => calls.push(['pdfViewer', ...args]),
    loadPDFTiles: async (...args) => calls.push(['pdfTiles', ...args]),
    insertElements: async (...args) => { calls.push(['libraryItem', ...args]); return { elementIds: args[0].map(element => element.id) }; },
    exportElementsToBlob: async (...args) => { calls.push(['libraryPreview', ...args]); return { blobData: 'eA==' }; },
    exportViewportToBlob: async (...args) => { calls.push(['viewportPreview', ...args]); return { blobData: 'eA==' }; },
    getCamera: () => ({ scrollX: 10, scrollY: 20, zoom: 2 }),
    getCanvasPreferences: async () => ({ gridModeEnabled: true }),
    setCanvasPreferences: async (...args) => calls.push(['preferences', ...args]),
    applyUserSettings: async (...args) => calls.push(['drawingSettings', ...args]),
    searchElements: async (...args) => [{ elementId: 'text-1', elementType: 'text',
      matchIndex: 0, matchLength: 4, preview: { text: 'test', matchStart: 0, matchLength: 4 } }],
    focusSearchResult: async (...args) => calls.push(['focusSearchResult', ...args]),
    clearCanvasHighlights: async () => calls.push(['clearSearch']),
    ...overrides,
  };
  const window = {
    matchMedia: () => ({ addEventListener() {}, matches: false }),
    addEventListener: (name, callback) => listeners[name] = callback,
    excalidrawZHelper: helper, innerWidth: 1200, innerHeight: 800,
    chrome: { webview: { postMessage: message => posts.push(message), addEventListener: (_, callback) => receive = callback } },
  };
  const context = vm.createContext({ window, location: { hash: '' }, crypto: webcrypto, TextEncoder,
    queueMicrotask, Uint8Array, atob, console, Element: TestElement, ...globals });
  vm.runInContext(script, context);
  window.webkit.messageHandlers.excalidrawZ.postMessage({ event: 'onload' });
  const send = (event, payload) => {
    const messageId = webcrypto.randomUUID();
    receive({ data: { protocolVersion: 1, messageId, event, payload } });
    return messageId;
  };
  const settle = () => new Promise(resolve => setImmediate(resolve));
  const capabilities = new Set(posts.find(message => message.event === 'canvas.ready')?.payload.capabilities);
  if (loadDocument) send('document.open', { document: { elements: [] }, fileId: 'file-a' });
  await settle();
  posts.length = 0;
  return { posts, calls, send, settle, context, listeners, capabilities };
}

test('Freehand auto-close is advertised only by an editor with the core setter', async () => {
  const old = await harness();
  assert.equal(old.capabilities.has('canvas.setFreehandAutoClose'), false);

  const changes = [];
  const current = await harness({ setFreehandAutoCloseEnabled: value => changes.push(value) });
  assert.equal(current.capabilities.has('canvas.setFreehandAutoClose'), true);
  current.send('canvas.setFreehandAutoClose', { enabled: false });
  current.send('canvas.setFreehandAutoClose', { enabled: true });
  await current.settle();
  assert.deepEqual(changes, [false, true]);
});

test('Autosave waits for pointer and text activity while a forced save can still snapshot', async () => {
  let time = 0, snapshots = 0;
  const h = await harness({
    getCurrentFileSnapshot: async () => { snapshots++; return { elements: [], files: {}, revision: 1 }; },
  }, { performance: { now: () => time } });
  const pointerTarget = new TestElement();
  pointerTarget.matches = selector => selector === 'canvas.excalidraw__canvas.interactive';
  const textTarget = new TestElement(true);
  textTarget.matches = selector => selector === 'textarea.excalidraw-wysiwyg';
  textTarget.isConnected = true;
  const request = async (streamId, deferWhileDrawing) => {
    h.send('document.requestSnapshot', { fileId: 'file-a', streamId, includeFiles: true, deferWhileDrawing });
    await h.settle();
  };
  h.listeners.pointerdown({ target: pointerTarget, button: 0, pointerId: 7 });
  await request('drawing', true);
  await request('forced', false);
  h.listeners.pointercancel({ pointerId: 7 });
  time = 299;
  await request('settling', true);
  time = 300;
  await request('idle', true);
  h.listeners.compositionstart({ target: textTarget });
  time = 2000;
  await request('composing', true);
  h.listeners.compositionend({ target: textTarget });
  time = 3001;
  await request('text-settled', true);
  assert.equal(snapshots, 3);
  assert.deepEqual(h.posts.filter(post => post.event === 'document.snapshotStreamFailed')
    .map(post => [post.payload.streamId, post.payload.code]),
  [['drawing', 'autosaveDeferred'], ['settling', 'autosaveDeferred'], ['composing', 'autosaveDeferred']]);
});

test('A cloud refresh reserves idle canvas input and only its matching release unlocks it', async () => {
  let now = 0;
  const canvas = new TestElement();
  canvas.matches = selector => selector === 'canvas.excalidraw__canvas.interactive';
  const h = await harness({}, { performance: { now: () => now } });
  const pause = async pauseId => {
    const id = h.send('document.pauseForCloudRefresh', { fileId: 'file-a', pauseId });
    await h.settle();
    return h.posts.find(post => post.correlationId === id)?.payload.paused;
  };
  h.listeners.pointerdown({ target: canvas, pointerId: 3, button: 0 });
  assert.equal(await pause('busy'), false);
  h.listeners.pointerup({ pointerId: 3 });
  now = 301;
  assert.equal(await pause('cloud-1'), true);
  h.send('document.resumeAfterCloudRefresh', { pauseId: 'old' });
  assert.equal(await pause('cloud-2'), false);
  h.send('document.resumeAfterCloudRefresh', { pauseId: 'cloud-1' });
  assert.equal(await pause('cloud-2'), true);
});

test('Large PNG export measures, streams core chunks, and releases the Blob after a document switch', async () => {
  const calls = [];
  const h = await harness({
    measureNativePngExport: async () => ({ width: 10000, height: 8000, isLarge: true, canExport: true }),
    startNativePngExport: options => { calls.push(['start', options]); return { accepted: true, exportID: options.exportID }; },
    readNativePngExportChunk: async (exportID, offset, length) => ({ exportID, offset, length, base64: 'YWJj' }),
    cancelNativePngExport: id => calls.push(['cancel', id]),
    releaseNativePngExport: id => calls.push(['release', id]),
  });
  const request = { contextId: 'file-a', document: { elements: [{ id: 'shape' }] },
    theme: 'dark', withBackground: false, embedScene: true, scale: 3, allowLargeScene: true };
  const exportID = webcrypto.randomUUID();
  const query = async (format, args = {}) => presentationReply(h, 'document.requestExport', { ...request, format, exportID, ...args });
  assert.equal((await query('png-measure')).payload.width, 10000);
  assert.equal((await query('png-begin')).payload.exportID, exportID);
  assert.equal(calls[0][1].options.allowLargeScene, true);
  assert.equal(calls[0][1].options.exportEmbedScene, true);
  assert.equal((await query('png-chunk', { offset: 0, length: 3 })).event, 'bridge.error');
  const sendCore = (event, data) => h.context.window.webkit.messageHandlers.excalidrawZ.postMessage({ event, data });
  sendCore('nativePngExportProgress', { exportID, progress: 0.5 });
  assert.equal((await query('png-status')).payload.progress, 0.5);
  sendCore('nativePngExportFinished', { exportID, width: 10000, height: 8000, totalBytes: 100,
    mimeType: 'image/png', maxChunkBytes: 16 });
  assert.equal((await query('png-status')).payload.totalBytes, 100);
  assert.equal((await query('png-chunk', { offset: 8, length: 3 })).payload.base64, 'YWJj');
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' });
  await h.settle();
  assert.equal((await query('png-chunk', { offset: 8, length: 3 })).event, 'bridge.error');
  assert.equal((await query('png-release')).payload.exportID, exportID);
  assert.deepEqual(calls.slice(1), [['cancel', exportID], ['release', exportID]]);
});

test('Native drawing drops prevent the core default and release their bytes on cancellation', async () => {
  const h = await harness({}, { setTimeout() {}, btoa });
  const payload = Buffer.from('abc');
  const file = { name: 'Test.excalidraw', size: payload.length,
    slice: (offset, end) => new Blob([payload.subarray(offset, end)]) };
  const drop = keyEvent('drop', '', { dataTransfer: { files: [file] }, clientX: 100, clientY: 100 });
  h.listeners.drop(drop);
  assert.ok(drop.defaultPrevented && drop.propagationStopped);
  const started = h.posts.find(message => message.event === 'canvas.nativeDropStarted').payload;
  assert.equal(started.contextId, 'file-a');
  const first = h.send('canvas.readNativeDrop', { id: started.id, offset: 0, length: 2 }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === first).payload.base64, 'YWI=');
  h.send('canvas.releaseNativeDrop', { id: started.id });
  const cancelled = h.send('canvas.readNativeDrop', { id: started.id, offset: 2, length: 1 }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === cancelled).event, 'bridge.error');
});

test('A document change invalidates pending native drop bytes', async () => {
  const h = await harness({}, { setTimeout() {}, btoa });
  h.listeners.drop(keyEvent('drop', '', { dataTransfer: { files: [{ name: 'Test.pdf', size: 1 }] }, clientX: 100, clientY: 100 }));
  const started = h.posts.find(message => message.event === 'canvas.nativeDropStarted').payload;
  assert.equal(started.sceneX, 40);
  assert.equal(started.sceneY, 30);
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' }); await h.settle();
  const stale = h.send('canvas.readNativeDrop', { id: started.id, offset: 0, length: 1 }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === stale).event, 'bridge.error');
});

test('Annotation chrome and defaults never affect ordinary drawings or proposals', async () => {
  const h = await harness({ prepareCanvas: () => { throw new Error('Unexpected annotation preparation'); } },
    { document: { createElement: () => { throw new Error('Unexpected annotation stylesheet'); } } });
  assert.equal(h.calls.length, 0);
  h.send('document.open', { document: { elements: [] }, fileId: 'proposal' }); await h.settle();
  assert.ok(h.posts.some(message => message.event === 'document.loaded'));
  assert.ok(!h.posts.some(message => message.event === 'bridge.error'));
});

test('AI navigation dispatches all seven Apple actions through the core helpers', async () => {
  let camera = { scrollX: 10, scrollY: 20, zoom: 2 };
  const calls = [];
  const h = await harness({ _api: {}, getCamera: () => camera,
    setCamera: patch => { calls.push(['setCamera', patch]); camera = { ...camera, ...patch }; },
    scrollToCenter: () => calls.push(['scrollToCenter']),
    scrollToElement: (...args) => calls.push(['scrollToElement', ...args]),
    zoomToFit: options => calls.push(['zoomToFit', options]),
    zoomToFitElements: (...args) => calls.push(['zoomToFitElements', ...args]),
    zoomTo: zoom => { calls.push(['zoomTo', zoom]); camera.zoom = zoom; } });
  for (const args of [{ action: 'get_camera' }, { action: 'set_camera', camera: { scrollX: 50, zoom: 1.5 } },
    { action: 'scroll_to_center' }, { action: 'scroll_to_element', elementId: 'shape' },
    { action: 'zoom_to_fit' }, { action: 'zoom_to_fit_elements', elementIds: ['shape', 'text'] }, { action: 'zoom_to', zoom: 3 }]) {
    const id = h.send('canvas.navigate', { contextId: 'file-a', arguments: { ...args, options: { animate: false } } }); await h.settle();
    const reply = h.posts.find(message => message.correlationId === id && message.event === 'canvas.navigated');
    assert.equal(reply?.payload.ok, true, JSON.stringify(h.posts)); assert.equal(reply.payload.action, args.action);
    assert.equal(reply.payload.camera.zoom, camera.zoom);
  }
  assert.deepEqual(JSON.parse(JSON.stringify(calls)), [ ['setCamera', { scrollX: 50, zoom: 1.5 }], ['scrollToCenter'],
    ['scrollToElement', 'shape', { mode: 'fitContent', animate: false, duration: 300 }],
    ['zoomToFit', { animate: false, duration: 300, viewportZoomFactor: 0.9 }],
    ['zoomToFitElements', ['shape', 'text'], { animate: false, duration: 300, viewportZoomFactor: 0.9 }], ['zoomTo', 3] ]);
});

test('AI navigation rejects missing targets, invalid cameras and stale drawings', async () => {
  const h = await harness({ _api: {}, zoomTo: () => { throw new Error('Must not mutate'); }, setCamera: () => { throw new Error('Must not mutate'); } });
  for (const [contextId, args] of [['stale', { action: 'get_camera' }], ['file-a', { action: 'zoom_to', zoom: 0 }],
    ['file-a', { action: 'scroll_to_element' }], ['file-a', { action: 'zoom_to_fit_elements', elementIds: [] }],
    ['file-a', { action: 'set_camera', camera: { scrollX: 'bad' } }]]) {
    const id = h.send('canvas.navigate', { contextId, arguments: args }); await h.settle();
    assert.ok(h.posts.some(message => message.event === 'bridge.error' && message.correlationId === id));
    assert.ok(!h.posts.some(message => message.event === 'canvas.navigated' && message.correlationId === id));
  }
});

const annotationScene = () => ({ elements: [],
  appState: { scrollX: 0, scrollY: 0, zoom: { value: 0.75 }, viewBackgroundColor: 'transparent' }, files: {} });

async function annotationSelectionHarness(elements) {
  let notify = () => {}, state = { selectedElementIds: {}, scrollX: 10, scrollY: 20, zoom: { value: 2 } };
  const patches = [], defaults = [];
  const h = await harness({
    _api: { _excalidrawZ: { applyFileScene: async () => ({ elementCount: 0 }) },
      onChange: callback => { notify = callback; }, getSceneElements: () => elements, getAppState: () => state,
      updateScene: change => { defaults.push(change); Object.assign(state, change.appState); notify(); },
      mutateElement: (element, updates, informMutation) => {
        assert.equal(informMutation, false); assert.ok(!elements.includes(element), 'Never mutate live elements before history capture');
        Object.assign(element, updates);
      } },
    _getCommonBounds: () => [100, 200, 180, 260],
    createElements: input => input.map(element => ({ type: 'text', text: element.label?.text ?? element.text ?? '',
      x: element.x ?? 0, y: element.y ?? 0, width: 100, height: (element.label?.fontSize ?? element.fontSize ?? 20) * 1.2, lineHeight: 1.2 })),
    getElementsByIds: ids => elements.filter(element => ids.includes(element.id)),
    replaceAllElements: (next, options) => { patches.push({ elements: next, options }); elements.splice(0, elements.length, ...next); notify(); },
    toggleColorTheme: async () => {}, prepareCanvas: async () => {},
  }, { location: { hash: '', search: '?screenAnnotation=1' },
    document: { createElement: () => ({}), head: { appendChild() {} } }, requestAnimationFrame: queueMicrotask }, false);
  h.send('document.open', { document: annotationScene(), fileId: 'annotation' }); await h.settle();
  return { ...h, patches, defaults, elements, state,
    async select(ids) { state.selectedElementIds = Object.fromEntries(ids.map(id => [id, true])); notify(); await h.settle();
      return h.posts.filter(message => message.event === 'canvas.annotationSelectionChanged').at(-1).payload; },
    async changed() { notify(); await h.settle(); return h.posts.filter(message => message.event === 'canvas.annotationSelectionChanged').at(-1).payload; },
  };
}

test('Annotation HUD follows selection, bound text, viewport and pointer interactions', async () => {
  const h = await annotationSelectionHarness([
    { id: 'box', type: 'rectangle', strokeWidth: 2, opacity: 80, boundElements: [{ type: 'text', id: 'label' }] },
    { id: 'label', type: 'text', fontSize: 28, fontFamily: 8, textAlign: 'right' },
  ]);
  const selection = await h.select(['box']);
  assert.equal(selection.kind, 'shapeWithText');
  assert.deepEqual(JSON.parse(JSON.stringify(selection.bounds)), { x: 220, y: 440, width: 160, height: 120 });
  assert.equal(selection.settings.currentItemFontSize, 28);
  assert.deepEqual([...selection.boundTextIds], ['label']);
  h.listeners.pointerdown({ button: 0 });
  assert.equal(h.posts.at(-1).payload.isInteracting, true);
  h.listeners.pointerup({ button: 0 }); await h.settle();
  assert.equal(h.posts.at(-1).payload.isInteracting, false);
  h.state.zoom.value = 1;
  const moved = await h.changed();
  assert.equal(moved.bounds.x, 110); assert.equal(moved.selectionKey, selection.selectionKey);
  const wheel = keyEvent('wheel'); h.listeners.wheel(wheel);
  assert.equal(wheel.defaultPrevented, true); assert.equal(wheel.propagationStopped, true);
  assert.equal((await h.select([])).bounds, null);
});

test('Annotation properties update selected shapes and bound text with undo capture without restyling unrelated elements', async () => {
  const h = await annotationSelectionHarness([
    { id: 'box', type: 'rectangle', strokeWidth: 2, strokeColor: '#111111', boundElements: [{ type: 'text', id: 'label' }] },
    { id: 'label', type: 'text', fontSize: 20, strokeColor: '#222222' },
    { id: 'other', type: 'ellipse', strokeWidth: 1 },
  ]);
  const selection = await h.select(['box']);
  const id = h.send('canvas.setAnnotationProperties', { ...selection,
    settings: { currentItemStrokeColor: '#e03131', currentItemFontSize: 36, currentItemRoundness: 'round' } });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'canvas.annotationPropertiesApplied');
  assert.equal(h.elements[0].strokeColor, '#e03131');
  assert.equal(h.elements[1].strokeColor, '#222222');
  assert.equal(h.elements[1].fontSize, 36); assert.equal(h.elements[0].fontSize, undefined);
  assert.equal(h.elements[2].strokeWidth, 1);
  assert.equal(h.patches[0].options.captureUpdate, 'IMMEDIATELY');
  assert.equal(h.defaults[0].captureUpdate, 'NEVER');
});

test('Annotation rejects stale popover edits even after selecting the same element again', async () => {
  const h = await annotationSelectionHarness([{ id: 'box', type: 'rectangle', strokeWidth: 2 }, { id: 'other', type: 'ellipse' }]);
  const old = await h.select(['box']);
  // Both selection changes happen before the coalesced HUD publication frame.
  h.state.selectedElementIds = { other: true }; const switching = h.changed();
  h.state.selectedElementIds = { box: true }; const current = await h.changed(); await switching;
  assert.notEqual(current.selectionKey, old.selectionKey);
  const id = h.send('canvas.setAnnotationProperties', { ...old, settings: { currentItemOpacity: 0 } });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.equal(h.patches.length, 0); assert.equal(h.defaults.length, 0);
});

test('Annotation keeps macOS freedraw widths and pressure options and preserves null arrowheads', async () => {
  const h = await annotationSelectionHarness([
    { id: 'ink', type: 'freedraw', strokeWidth: 0.5, strokeOptions: { thinning: 0.6 } },
    { id: 'arrow', type: 'arrow', x: 0, y: 0, width: 100, height: 80, angle: 0, points: [[0,0],[100,80]], strokeWidth: 2, endArrowhead: 'arrow' },
  ]);
  let selection = await h.select(['ink']);
  assert.equal(selection.kind, 'freedraw'); assert.equal(selection.settings.currentItemStrokeWidthKey, 'thin');
  h.send('canvas.setAnnotationProperties', { ...selection, settings: { currentItemStrokeWidthKey: 'bold', currentItemStrokeVariability: 'variable' } });
  await h.settle(); assert.equal(h.elements[0].strokeWidth, 2);
  assert.equal(h.elements[0].strokeOptions.thinning, 0.6); assert.equal(h.elements[0].strokeOptions.variability, 'variable');
  selection = await h.select(['arrow']);
  h.send('canvas.setAnnotationProperties', { ...selection, settings: { currentItemArrowType: 'elbow', currentItemEndArrowhead: null } });
  await h.settle(); assert.equal(h.elements[1].endArrowhead, null);
  assert.equal(h.elements[1].elbowed, true);
  assert.equal(h.patches.at(-1).options.captureUpdate, 'IMMEDIATELY');
});

test('Annotation reveals only after the live transparent scene, defaults and two paint frames are ready', async () => {
  const styles = [], order = [], frames = [];
  let finishLoad, finishPrepare;
  const h = await harness({
    loadFileBuffer: () => { throw new Error('The annotation must not query the pending media database.'); },
    _api: { _excalidrawZ: { applyFileScene: (scene, acknowledge) => {
      assert.equal(Object.keys(scene.files).length, 0);
      assert.equal(scene.elements.length, 0);
      assert.equal(scene.appState.zoom.value, 0.75);
      return new Promise(resolve => finishLoad = () => {
        acknowledge();
        order.push('scene-loaded');
        resolve({ elementCount: 0 });
      });
    } } },
    toggleColorTheme: async theme => order.push(theme),
    applyUserSettings: async settings => { assert.equal(settings.currentItemStrokeColor, '#e03131'); order.push('defaults'); },
    prepareCanvas: options => {
      assert.equal(options.transparent, true);
      assert.equal(options.clearHistory, true);
      assert.equal(options.activeTool, 'laser');
      assert.equal(options.appState.gridModeEnabled, false);
      assert.equal(options.appState.viewModeEnabled, false);
      assert.equal(options.appState.zenModeEnabled, true);
      return new Promise(resolve => finishPrepare = resolve);
    },
  }, {
    location: { hash: '', search: '?screenAnnotation=1&canvasSession=example' },
    document: { createElement: () => ({}), head: { appendChild: style => styles.push(style.textContent) } },
    requestAnimationFrame: callback => frames.push(callback),
  }, false);
  assert.equal(styles.length, 1);
  for (const selector of ['.App-menu_top__left', '.App-bottom-bar', '.layer-ui__wrapper__footer'])
    assert.ok(styles[0].includes(selector));
  assert.match(styles[0], /display: none !important/);
  const id = h.send('document.open', { document: annotationScene(), fileId: 'annotation' });
  await h.settle();
  assert.equal(finishPrepare, undefined);
  finishLoad(); await h.settle();
  assert.deepEqual(order, ['scene-loaded', 'light', 'defaults']);
  assert.equal(frames.length, 0);
  assert.equal(h.posts.length, 0);
  finishPrepare(); await h.settle();
  assert.equal(frames.length, 1);
  frames.shift()(); await h.settle();
  assert.equal(h.posts.length, 0);
  frames.shift()(); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'document.loaded');
});

test('Annotation installs its chrome rules when document-created bootstrap precedes the head', async () => {
  const styles = [], document = { createElement: () => ({}), head: null };
  let onReady;
  document.addEventListener = (name, callback, options) => {
    assert.equal(name, 'DOMContentLoaded'); assert.equal(options.once, true); onReady = callback;
  };
  await harness({}, { document, location: { hash: '', search: '?screenAnnotation=1' } }, false);
  assert.equal(styles.length, 0);
  document.head = { appendChild: style => styles.push(style) }; onReady();
  assert.equal(styles.length, 1);
});

test('Failed annotation preparation cannot acknowledge a blank or incomplete canvas', async () => {
  const h = await harness({ _api: { _excalidrawZ: { applyFileScene: async () => ({ elementCount: 1 }) } },
    toggleColorTheme: () => {}, prepareCanvas: async () => { throw new Error('Preparation failed'); } }, {
    location: { hash: '', search: '?screenAnnotation=1' },
    document: { createElement: () => ({}), head: { appendChild() {} } },
  }, false);
  const id = h.send('document.open', { document: annotationScene(), fileId: 'annotation' }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.ok(!h.posts.some(message => message.event === 'document.loaded'));
});

test('Live annotation rejects persisted or malformed scenes before changing the canvas', async () => {
  let mutations = 0;
  const h = await harness({ _api: { _excalidrawZ: { applyFileScene: () => mutations++ } } }, {
    location: { hash: '', search: '?screenAnnotation=1' },
    document: { createElement: () => ({}), head: { appendChild() {} } },
  }, false);
  for (const change of [scene => scene.elements = null, scene => scene.elements.push({type:'image'}),
    scene => scene.files.screenshot = { dataURL:'data:image/png;base64,eA==' }]) {
    const scene = annotationScene(); change(scene);
    const id = h.send('document.open', { document: scene, fileId: 'annotation' }); await h.settle();
    assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  }
  assert.equal(mutations, 0);
});

test('Annotation clear works without a screenshot and preserves camera and undo capture policy', async () => {
  let elements = [], state = {scrollX:123, zoom:{value:0.75}}, lastUpdate;
  const api = { getSceneElements:()=>elements, getAppState:()=>state, getFiles:()=>annotationScene().files,
    _excalidrawZ:{applyFileScene:async scene=>{elements=scene.elements;return{elementCount:elements.length};}},
    updateScene: update=>{lastUpdate=update;elements=update.elements;state={...state,...update.appState};} };
  const h = await harness({_api:api, toggleColorTheme:()=>{}, prepareCanvas:()=>{}}, {
    location:{hash:'',search:'?screenAnnotation=1'}, document:{createElement:()=>({}),head:{appendChild(){}}},
  },false);
  h.send('document.open',{document:annotationScene(),fileId:'annotation'});await h.settle();
  elements.push({id:'mark',type:'rectangle'});
  const id=h.send('canvas.updateScreenAnnotation',{contextId:'annotation',action:'clear'});await h.settle();
  assert.equal(h.posts.find(message=>message.correlationId===id).event,'canvas.screenAnnotationUpdated');
  assert.deepEqual(Array.from(elements,element=>element.id),[]);
  assert.equal(state.scrollX,123);assert.equal(state.zoom.value,0.75);
  assert.equal(lastUpdate.captureUpdate,'IMMEDIATELY');
  const stale=h.send('canvas.updateScreenAnnotation',{contextId:'another-file',action:'clear'});await h.settle();
  assert.equal(h.posts.find(message=>message.correlationId===stale).event,'bridge.error');
});

test('Background transitions cannot replace live annotations through the bridge', async () => {
  let elements=[], mutations=0;
  const api={getSceneElements:()=>elements,
    _excalidrawZ:{applyFileScene:async scene=>{mutations++;elements=scene.elements;return{elementCount:0};}}};
  const h=await harness({_api:api,toggleColorTheme:()=>{},prepareCanvas:()=>{}},{
    location:{hash:'',search:'?screenAnnotation=1'},document:{createElement:()=>({}),head:{appendChild(){}}},
  },false);
  h.send('document.open',{document:annotationScene(),fileId:'annotation'});await h.settle();
  const mark={id:'mark',type:'text',text:'Keep me'};elements.push(mark);
  const id=h.send('canvas.updateScreenAnnotation',{contextId:'annotation',action:'background',document:{}});await h.settle();
  assert.equal(h.posts.find(message=>message.correlationId===id).event,'bridge.error');
  assert.equal(mutations,1);assert.equal(elements[0],mark);
});

test('Annotation commands cannot change an ordinary document', async () => {
  const h=await harness();
  const id=h.send('canvas.updateScreenAnnotation',{contextId:'file-a',action:'clear'});await h.settle();
  assert.equal(h.posts.find(message=>message.correlationId===id).event,'bridge.error');assert.equal(h.calls.length,0);
});

test('AI operation batches stage all changes and retain bound text and frame relationships', async () => {
  let scene = [{id:'a',type:'rectangle',x:10,y:20,width:100,height:80,version:1},
    {id:'label',type:'text',text:'A',containerId:'a',x:20,y:30,width:20,height:20,version:1}];
  const updates = [];
  const h = await harness({_api:{getSceneElements:()=>scene,getSceneElementsIncludingDeleted:()=>scene,addFiles:()=>{},
    updateScene:value=>{updates.push(value);scene=value.elements;}},
    createElements:async items=>items.map((item,index)=>({...item,id:item.id??`new-${index}`,version:1}))});
  h.send('canvas.applyOperations',{contextId:'file-a',ops:[{op:'move',id:'a',dx:30,dy:40},{op:'createFrame',targetIds:['a','label'],name:'Slide'}]});
  await h.settle();
  assert.equal(updates.length,1); assert.equal(scene.find(item=>item.id==='label').x,50);
  const frame=scene.find(item=>item.type==='frame'); assert.equal(scene.find(item=>item.id==='a').frameId,frame.id);
  assert.equal(scene.find(item=>item.id==='label').frameId,frame.id);
  const dirty = h.posts.findIndex(message=>message.event==='document.changed' && message.payload.fileId==='file-a' && message.payload.contentDirty);
  const applied = h.posts.findIndex(message=>message.event==='canvas.operationsApplied');
  assert.ok(dirty >= 0 && dirty < applied, 'Native autosave must see the committed edit before the operation completes');
});

test('AI invalid batches cannot partially mutate the scene or introduce remote image files', async () => {
  const original=[{id:'a',type:'rectangle',x:10,y:20,width:100,height:80,version:1}]; let writes=0;
  const h=await harness({_api:{getSceneElements:()=>original,updateScene:()=>writes++,addFiles:()=>writes++},
    createElements:async items=>items.map(item=>({...item,id:'new'}))});
  for(const ops of [[{op:'move',id:'a',dx:40},{op:'delete',id:'missing'}],
    [{op:'update',id:'a',patch:{bounds:{width:-1}}}],
    [{op:'add',elements:[{type:'image',x:0,y:0,width:30,height:30}],files:{image:{id:'image',dataURL:'https://private.invalid/secret'}}}]]) {
    h.send('canvas.applyOperations',{contextId:'file-a',ops}); await h.settle();
  }
  assert.equal(writes,0); assert.equal(original[0].x,10);
  assert.equal(h.posts.filter(message=>message.event==='bridge.error').length,3);
});

test('MCP dry run validates replacement without writing scene, files or camera', async () => {
  const scene = [{id:'old',type:'rectangle',x:0,y:0,width:100,height:100}];
  const updates = [];
  let fileWrites = 0;
  const h = await harness({
    _api: {getSceneElements:()=>scene, getAppState:()=>({width:800,height:600}),
      updateScene:value=>updates.push(value), addFiles:()=>fileWrites++},
    createElements:async items=>items,
  });
  const replacement = {
    contextId:'file-a', replace:true, camera:{x:10,y:20,width:400,height:300},
    ops:[{op:'add',elements:[{id:'old',type:'ellipse',x:20,y:30,width:40,height:50}]}],
  };
  const checked = h.send('canvas.applyOperations', {...replacement,dryRun:true});
  await h.settle();
  assert.equal(h.posts.find(message=>message.correlationId===checked).payload.dryRun,true);
  assert.equal(fileWrites,0);
  assert.equal(updates.length,0);
  assert.ok(!h.posts.some(message=>message.event==='document.changed'));
  const invalid = h.send('canvas.applyOperations', {...replacement,dryRun:true,camera:{width:0,height:300}});
  await h.settle();
  assert.equal(h.posts.find(message=>message.correlationId===invalid).event,'bridge.error');
  assert.equal(updates.length,0);
  h.send('canvas.applyOperations', replacement);
  await h.settle();
  assert.equal(updates.length,1);
  assert.equal(updates[0].elements[0].type,'ellipse');
  assert.equal(updates[0].appState.zoom.value,2);
  assert.equal(updates[0].appState.scrollY,-20);
});

test('AI edits stop when the user changes the scene during asynchronous conversion', async () => {
  const scene=[{id:'a',type:'rectangle',x:0,y:0,width:100,height:100}];let writes=0, finish;
  const h=await harness({_api:{getSceneElements:()=>scene,updateScene:()=>writes++,addFiles:()=>writes++},
    createElements:()=>new Promise(resolve=>finish=resolve)});
  h.send('canvas.applyOperations',{contextId:'file-a',ops:[{op:'add',elements:[{type:'rectangle',x:1,y:1,width:1,height:1}]}]});
  await h.settle();scene[0].x=90;finish([{id:'new',type:'rectangle',x:1,y:1,width:1,height:1}]);await h.settle();
  assert.equal(writes,0);assert.ok(h.posts.some(message=>message.event==='bridge.error'&&message.payload.message.includes('changed')));
});

test('AI add passes regeneration to the core and rejects another file context', async () => {
  let options, writes=0;
  const h=await harness({_api:{getSceneElements:()=>[],addFiles:()=>{},updateScene:()=>writes++},
    createElements:async (items,settings)=>{options=settings;return items.map(item=>({...item,id:'fresh'}));}});
  h.send('canvas.applyOperations',{contextId:'file-a',ops:[{op:'add',elements:[{id:'old',type:'rectangle',width:1,height:1}],regenerateIds:true}]});await h.settle();
  assert.equal(options.regenerateIds,true);assert.equal(writes,1);
  h.send('canvas.applyOperations',{contextId:'file-b',ops:[{op:'delete',id:'fresh'}]});await h.settle();assert.equal(writes,1);
});

test('Native edit menu commands use the same core undo, redo and delete actions', async () => {
  const actions = [];
  const h = await harness({ undo: () => actions.push('undo'), redo: () => actions.push('redo'),
    toggleToolbarAction: key => actions.push(key) });
  for (const command of ['undo', 'redo', 'delete-selection']) {
    h.send('canvas.performCommand', { contextId: 'file-a', command }); await h.settle();
  }
  assert.deepEqual(actions, ['undo', 'redo', 'Backspace']);
  assert.ok(!h.posts.some(message => ['bridge.error', 'document.loaded', 'document.changed'].includes(message.event)));
});

test('Select all excludes deleted, locked and bound text and leaves scene elements unchanged', async () => {
  const scene = [{ id: 'shape', type: 'rectangle' }, { id: 'locked', locked: true }, { id: 'deleted', isDeleted: true },
    { id: 'label', type: 'text', containerId: 'shape' }, { id: 'text', type: 'text' }];
  const before = JSON.stringify(scene), updates = [];
  let viewModeEnabled = false;
  const h = await harness({ _api: { getSceneElements: () => scene, getAppState: () => ({ viewModeEnabled }), updateScene: value => updates.push(value) } });
  h.send('canvas.performCommand', { contextId: 'file-a', command: 'select-all' }); await h.settle();
  assert.deepEqual(Object.keys(updates[0].appState.selectedElementIds), ['shape', 'text']);
  assert.equal(updates[0].appState.editingGroupId, null);
  assert.equal(JSON.stringify(scene), before);
  viewModeEnabled = true;
  const id = h.send('canvas.performCommand', { contextId: 'file-a', command: 'select-all' }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.equal(updates.length, 1);
});

test('View menu zoom commands use the live camera and core viewport helpers', async () => {
  const zooms = [], fits = [];
  let zoom = 2;
  const h = await harness({ getCamera: () => ({ zoom }), zoomTo: value => zooms.push(value), zoomToFit: value => fits.push(value) });
  for (const command of ['zoom-in', 'zoom-out', 'zoom-reset', 'zoom-fit']) {
    h.send('canvas.performCommand', { contextId: 'file-a', command }); await h.settle();
  }
  assert.deepEqual(zooms, [2.5, 1.6, 1]); assert.equal(fits.length, 1);
  zoom = { value: 30 };
  h.send('canvas.performCommand', { contextId: 'file-a', command: 'zoom-in' }); await h.settle();
  assert.equal(zooms.at(-1), 30);
  zoom = 0.1;
  h.send('canvas.performCommand', { contextId: 'file-a', command: 'zoom-out' }); await h.settle();
  assert.equal(zooms.at(-1), 0.1);
});

test('Stale, unsupported and loading menu commands cannot edit another drawing', async () => {
  const actions = [];
  const h = await harness({ undo: () => actions.push('undo') });
  for (const payload of [{ contextId: 'file-b', command: 'undo' }, { contextId: 'file-a', command: 'eval' }]) {
    const id = h.send('canvas.performCommand', payload); await h.settle();
    assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  }
  let finish;
  h.context.window.excalidrawZHelper.loadFileBuffer = (_, fileId, requestId) => new Promise(resolve => finish = () => resolve({ fileId, requestId }));
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' });
  const id = h.send('canvas.performCommand', { contextId: 'file-a', command: 'undo' }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.equal(actions.length, 0);
  finish(); await h.settle();
  h.send('canvas.performCommand', { contextId: 'file-b', command: 'undo' }); await h.settle();
  assert.deepEqual(actions, ['undo']);
});

test('Changing drawings while reading the camera prevents a late menu zoom', async () => {
  let finish;
  const zooms = [];
  const h = await harness({ getCamera: () => new Promise(resolve => finish = resolve), zoomTo: value => zooms.push(value) });
  const id = h.send('canvas.performCommand', { contextId: 'file-a', command: 'zoom-in' }); await h.settle();
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' }); await h.settle();
  finish({ zoom: 2 }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.equal(zooms.length, 0);
});

test('File shortcuts inside WebView request native window actions and preserve export and editing keys', async () => {
  const h = await harness();
  for (const [key, command] of [['n', 'new-file'], ['o', 'open-file'], ['s', 'save-file'], ['w', 'close-file']]) {
    const event = keyEvent('keydown', key, { ctrlKey: true }); h.listeners.keydown(event);
    assert.ok(event.defaultPrevented);
    assert.equal(h.posts.at(-1).event, 'canvas.windowCommandRequested');
    assert.equal(h.posts.at(-1).payload.command, command);
  }
  for (const key of ['c', 'v', 'z']) {
    const event = keyEvent('keydown', key, { ctrlKey: true }); h.listeners.keydown(event);
    assert.equal(event.defaultPrevented, false);
  }
  const exportEvent = keyEvent('keydown', 's', { ctrlKey: true, shiftKey: true }); h.listeners.keydown(exportEvent);
  assert.equal(h.posts.at(-1).event, 'canvas.exportRequested');
  const composing = keyEvent('keydown', 'n', { ctrlKey: true, isComposing: true }); h.listeners.keydown(composing);
  assert.equal(composing.defaultPrevented, false);
});

test('Updating a retained room profile preserves its seeded document and live scene', async () => {
  let loads = 0, stored = JSON.stringify({ username: 'Before', color: 'purple' });
  const scene = { elements: [{ id: 'live-edit' }], appState: { scrollX: 123 }, files: {} };
  const profiles = [];
  const h = await harness({
    loadFileBuffer: async (_, fileId, requestId) => { loads++; return { fileId, requestId }; },
    setExcalidrawCollabInfo: async profile => profiles.push(profile),
    getCurrentFileSnapshot: async () => scene,
  }, { location: { hash: '#room=room-a,key-a' } });
  h.context.window.localStorage = { getItem: () => stored, setItem: (_, value) => stored = value };
  const username = 'A "quoted" name 雪';
  h.send('canvas.setCollaborationProfile', { username });
  await h.settle();
  assert.equal(profiles[0].username, username);
  assert.equal(JSON.parse(stored).color, 'purple');
  assert.equal(JSON.parse(stored).username, username);
  assert.equal(loads, 1);
  const id = h.send('document.requestExport', { contextId: 'file-a', format: 'snapshot' });
  await h.settle();
  const result = h.posts.find(message => message.correlationId === id);
  assert.equal(result.event, 'document.export');
  assert.equal(result.payload.document.elements[0].id, 'live-edit');
  assert.equal(result.payload.document.appState.scrollX, 123);
  assert.ok(!h.posts.some(message => ['canvas.ready', 'document.loaded', 'document.changed'].includes(message.event)));
});

test('Retained room runtimes keep their snapshots and edits isolated', async () => {
  const rooms = await Promise.all(['a', 'b'].map(async name => {
    const h = await harness({ getCurrentFileSnapshot: async () => ({
      elements: [{ id: name }], appState: { scrollX: name === 'a' ? 10 : 20 }, files: {},
    }) }, { location: { hash: `#room=room-${name},key-${name}` } }, false);
    return { h, name, contextId: `room:room-${name},key-${name}` };
  }));
  for (const { h, contextId, name } of rooms) {
    const id = h.send('document.requestExport', { contextId, format: 'snapshot' });
    await h.settle();
    const result = h.posts.find(message => message.correlationId === id);
    assert.equal(result.payload.contextId, contextId);
    assert.equal(result.payload.document.elements[0].id, name);
  }
  rooms[0].h.context.window.webkit.messageHandlers.excalidrawZ.postMessage({
    event: 'onStateChanged', data: { data: { dirty: true, contentDirty: true, revision: 2 } },
  });
  assert.equal(rooms[0].h.posts.find(message => message.event === 'document.changed').payload.contextId, rooms[0].contextId);
  assert.ok(!rooms[1].h.posts.some(message => message.event === 'document.changed'));
});

test('Invalid profile updates fail without invoking the room helper', async () => {
  let updates = 0;
  const h = await harness({ setExcalidrawCollabInfo: async () => updates++ });
  for (const username of ['', ' ', 123]) {
    const id = h.send('canvas.setCollaborationProfile', { username });
    await h.settle();
    assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  }
  assert.equal(updates, 0);
});

test('Mermaid inserts through core, acknowledges and schedules autosave', async () => {
  const h = await harness();
  const id = h.send('canvas.insertContent', { contextId: 'file-a', kind: 'mermaid', source: 'graph TD; A-->B' });
  await h.settle();
  assert.equal(h.calls[0][0], 'mermaid');
  assert.equal(h.calls[0][2].focus, 'center');
  assert.equal(h.posts.find(m => m.event === 'canvas.contentInserted').correlationId, id);
  assert.equal(h.posts.find(m => m.event === 'document.changed').payload.fileId, 'file-a');
});

test('Joined rooms report live content and viewport changes without a local document load', async () => {
  const room = 'abcdefghijklmnopqrst,abcdefghijklmnopqrstuv';
  const h = await harness({}, { location: { hash: '#room=' + room } }, false);
  for (const state of [{ dirty: true, contentDirty: true, revision: 1 },
    { dirty: true, contentDirty: false, appStateDirty: true, appState: { scrollX: 30 }, revision: 2 }]) {
    h.context.window.webkit.messageHandlers.excalidrawZ.postMessage({ event: 'onStateChanged', data: { data: state } });
  }
  const changes = h.posts.filter(message => message.event === 'document.changed');
  assert.equal(changes.length, 2);
  assert.ok(changes.every(message => message.payload.contextId === 'room:' + room && message.payload.fileId === null));
  assert.equal(changes[1].payload.appState.scrollX, 30);
});

test('A joined room cover snapshot includes live elements, images and viewport without altering the canvas', async () => {
  const room = 'abcdefghijklmnopqrst,abcdefghijklmnopqrstuv';
  const scene = { elements: [{ id: 'remote-image', type: 'image', fileId: 'asset' }],
    appState: { scrollX: 123, zoom: { value: 1.5 } }, files: { asset: { dataURL: 'data:image/png;base64,eA==' } } };
  const original = JSON.stringify(scene);
  const h = await harness({ getCurrentFileSnapshot: async () => scene }, { location: { hash: '#room=' + room } }, false);
  const id = h.send('document.requestExport', { contextId: 'room:' + room, format: 'snapshot' });
  await h.settle();
  const reply = h.posts.find(message => message.correlationId === id);
  assert.equal(reply.event, 'document.export');
  assert.equal(reply.payload.document.elements[0].id, 'remote-image');
  assert.equal(reply.payload.document.appState.scrollX, 123);
  assert.equal(reply.payload.document.files.asset.dataURL, scene.files.asset.dataURL);
  assert.equal(JSON.stringify(scene), original);
  assert.equal(h.calls.length, 0);
  assert.ok(!h.posts.some(message => message.event === 'document.changed'));
});

test('Leaving a joined room rejects its in-flight preview snapshot', async () => {
  let finish;
  const h = await harness({ getCurrentFileSnapshot: () => new Promise(resolve => finish = resolve) },
    { location: { hash: '#room=room-a,key-a' } }, false);
  const id = h.send('document.requestExport', { contextId: 'room:room-a,key-a', format: 'snapshot' });
  await h.settle();
  h.context.location.hash = '#room=room-b,key-b';
  finish({ elements: [{ id: 'wrong-room' }], appState: {}, files: {} });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.ok(!h.posts.some(message => message.event === 'document.export'));
});

test('File load completion waits for the matching core result and two paint frames', async () => {
  const h = await harness();
  const frames = [];
  h.context.requestAnimationFrame = callback => frames.push(callback);
  h.context.setTimeout = () => 1;
  h.context.clearTimeout = () => {};
  let finishLoad;
  h.context.window.excalidrawZHelper.loadFileBuffer = (_, fileId, requestId) => new Promise(resolve => {
    finishLoad = () => resolve({ fileId, requestId, elementCount: 2 });
  });
  const id = h.send('document.open', { fileId: 'file-b', document: { elements: [] } });
  await h.settle();
  assert.equal(frames.length, 0);
  assert.equal(h.posts.length, 0, 'Reading/parsing must not reveal the old canvas.');
  finishLoad();
  await h.settle();
  assert.equal(frames.length, 1);
  assert.equal(h.posts.length, 0, 'A core load result alone is not a painted frame.');
  frames.shift()();
  await h.settle();
  assert.equal(h.posts.length, 0);
  frames.shift()();
  await h.settle();
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'document.loaded');
  assert.equal(h.posts[0].correlationId, id);
  assert.equal(h.posts[0].payload.requestId, id);
  assert.equal(h.posts[0].payload.fileId, 'file-b');
});

test('A stale core file acknowledgement cannot release the loading cover', async () => {
  const h = await harness({ loadFileBuffer: async () => ({ fileId: 'old-file', requestId: 'old-request' }) });
  const id = h.send('document.open', { fileId: 'target-file', document: { elements: [] } });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.ok(!h.posts.some(message => message.event === 'document.loaded'));
});

test('A slow file load cannot finish after a newer drawing has been painted', async () => {
  const h = await harness();
  const frames = [];
  const loads = new Map();
  h.context.requestAnimationFrame = callback => frames.push(callback);
  h.context.window.excalidrawZHelper.loadFileBuffer = (_, fileId, requestId) => new Promise(resolve => {
    loads.set(fileId, () => resolve({ fileId, requestId }));
  });
  const first = h.send('document.open', { fileId: 'file-b', document: { elements: [] } });
  const second = h.send('document.open', { fileId: 'file-c', document: { elements: [] } });
  await h.settle();
  assert.deepEqual([...loads.keys()], ['file-b']);

  loads.get('file-b')();
  await h.settle();
  frames.shift()();
  await h.settle();
  assert.ok(!loads.has('file-c'), 'The first load still owns the canvas until its paint finishes.');
  frames.shift()();
  await h.settle();
  assert.ok(loads.has('file-c'));
  loads.get('file-c')();
  await h.settle();
  frames.shift()();
  frames.shift()();
  await h.settle();

  assert.deepEqual(h.posts.filter(message => message.event === 'document.loaded').map(message => message.correlationId), [first, second]);
});

test('A direct save snapshot cannot return another drawing under the old file ID', async () => {
  let finishSnapshot;
  const h = await harness({ getCurrentFileSnapshot: () => new Promise(resolve => finishSnapshot = resolve) });
  const snapshot = h.send('document.requestSnapshot', { fileId: 'file-a', streamId: 'stream-a', includeFiles: true });
  await h.settle();
  const newer = h.send('document.open', { fileId: 'file-b', document: { elements: [] } });
  await h.settle();
  assert.ok(h.posts.some(message => message.event === 'document.loaded' && message.correlationId === newer));

  finishSnapshot({ elements: [{ id: 'file-b-element' }], appState: {}, files: {} });
  await h.settle();

  assert.equal(h.posts.find(message => message.correlationId === snapshot).event, 'bridge.error');
  assert.ok(!h.posts.some(message => message.event === 'document.snapshot'));
});

test('A failed load does not allow saving a potentially changed canvas under the previous file ID', async () => {
  let scene = [{ id: 'file-a-element' }];
  const h = await harness({ getCurrentFileSnapshot: async () => ({ elements: scene, appState: {}, files: {} }) });
  h.context.window.excalidrawZHelper.loadFileBuffer = async () => {
    scene = [{ id: 'partially-loaded-file-b' }];
    throw new Error('The renderer could not complete the load');
  };
  const open = h.send('document.open', { fileId: 'file-b', document: { elements: [] } });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === open).event, 'bridge.error');
  const save = h.send('document.requestSnapshot', { fileId: 'file-a', streamId: 'stream-a', includeFiles: true });
  await h.settle();

  assert.equal(h.posts.find(message => message.correlationId === save).event, 'bridge.error');
});

test('Opening a different drawing ends the previous save stream and ignores late chunks', async () => {
  let acknowledgeStream;
  const h = await harness({ requestCurrentFileSaveStream: () => new Promise(resolve => acknowledgeStream = resolve) });
  const core = h.context.window.webkit.messageHandlers.excalidrawZ;
  const save = h.send('document.requestSnapshot', { fileId: 'file-a', streamId: 'stream-a', chunkSize: 1024, includeFiles: true });
  await h.settle();
  core.postMessage({ event: 'currentFileSaveStreamStarted', data: { streamId: 'stream-a', totalBytes: 1 } });
  assert.ok(h.posts.some(message => message.event === 'document.snapshotStreamStarted' && message.payload.fileId === 'file-a'));

  h.send('document.open', { fileId: 'file-b', document: { elements: [] } });
  await h.settle();
  core.postMessage({ event: 'currentFileSaveStreamChunk', data: { streamId: 'stream-a', index: 0, base64: 'YQ==' } });
  core.postMessage({ event: 'currentFileSaveStreamFinished', data: { streamId: 'stream-a', totalBytes: 1 } });
  acknowledgeStream({ supported: true });
  await h.settle();

  assert.equal(h.posts.filter(message => message.event === 'document.snapshotStreamFailed' && message.payload.streamId === 'stream-a').length, 1);
  assert.ok(!h.posts.some(message => message.event === 'bridge.error' && message.correlationId === save));
  assert.ok(!h.posts.some(message => ['document.snapshotStreamChunk', 'document.snapshotStreamFinished'].includes(message.event)));
});

class DecodedImage {
  naturalWidth = 640;
  naturalHeight = 480;
  async decode() {}
}
const imageGlobals = { File, URL, Image: DecodedImage };
const imageSelection = [{ fileName: 'cover.png', mimeType: 'image/png', base64: 'eA==' },
  { fileName: 'diagram.svg', mimeType: 'image/svg+xml', base64: 'eA==' }];

test('Native image selections insert one decoded batch with resources and select the new images', async () => {
  const apiCalls = [];
  const h = await harness({
    _api: { getAppState: () => ({ height: 800, zoom: { value: 2 }, preferredSelectionTool: { type: 'selection' } }),
      setActiveTool: value => apiCalls.push(['tool', value]), updateScene: value => apiCalls.push(['scene', value]) },
    createImage: options => [{ id: webcrypto.randomUUID(), type: 'image', ...options }],
  }, imageGlobals);
  const id = h.send('canvas.insertContent', { contextId: 'file-a', kind: 'images', images: imageSelection });
  await h.settle();
  const call = h.calls.find(call => call[0] === 'libraryItem');
  assert.equal(call[1].length, 2);
  assert.equal(call[1][0].height, 200);
  assert.ok(Math.abs(call[1][0].width / call[1][0].height - 640 / 480) < 1e-10);
  assert.ok(call[1][1].x >= call[1][0].x + call[1][0].width + 25);
  assert.equal(call[2].position, 'viewport-center');
  assert.equal(call[2].captureUpdate, 'IMMEDIATELY');
  assert.equal(Object.keys(call[2].files).length, 2);
  assert.equal(call[2].files[call[1][1].fileId].mimeType, 'image/svg+xml');
  assert.equal(apiCalls[0][1].type, 'selection');
  assert.equal(Object.keys(apiCalls[1][1].appState.selectedElementIds).length, 2);
  assert.equal(h.posts.find(message => message.event === 'canvas.contentInserted').correlationId, id);
  assert.ok(h.posts.some(message => message.event === 'document.changed' && message.payload.contentDirty));
});

test('Corrupt image batches never partially insert or change the active tool', async () => {
  let attempts = 0;
  const h = await harness({
    _api: { getAppState: () => ({ height: 800, zoom: { value: 1 } }), setActiveTool: () => assert.fail('Do not change tools.'), updateScene() {} },
    createImage: options => [{ id: webcrypto.randomUUID(), type: 'image', ...options }],
  }, { ...imageGlobals, Image: class extends DecodedImage { async decode() { if (++attempts === 2) throw new Error('Invalid image'); } } });
  const id = h.send('canvas.insertContent', { contextId: 'file-a', kind: 'images', images: imageSelection });
  await h.settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'bridge.error');
  assert.equal(h.posts[0].correlationId, id);
});

test('Stale and malformed image selections never mutate the canvas', async () => {
  const h = await harness({}, imageGlobals);
  for (const payload of [{ contextId: 'file-b', images: imageSelection }, { images: [] },
    { images: [{ ...imageSelection[0], mimeType: 'application/pdf' }] }, { images: Array(21).fill(imageSelection[0]) }]) {
    const id = h.send('canvas.insertContent', { contextId: 'file-a', kind: 'images', ...payload });
    await h.settle();
    assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  }
  assert.equal(h.calls.length, 0);
  assert.ok(h.posts.every(message => message.event === 'bridge.error'));
});

test('Math preview returns SVG metadata without mutating the drawing', async () => {
  const h = await harness();
  const math = { svg: '<svg/>', latex: 'x^2', renderer: 'mathjax', width: 30, height: 20 };
  let previewRequest;
  h.context.window.excalidrawZMath = { preview: async request => { previewRequest = request; return { math, blobData: 'eA==' }; } };
  const id = h.send('canvas.requestMathPreview', { workspace: 'formula', source: 'x^2', color: '#e03131' });
  await h.settle();
  assert.equal(previewRequest.color, '#e03131');
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'canvas.mathPreview');
  assert.equal(h.posts[0].correlationId, id);
  assert.equal(h.posts[0].payload.math.svg, math.svg);
  assert.equal(h.calls.length, 0);
});

test('Math insertion uses the successful preview SVG and centers without zooming', async () => {
  const h = await harness();
  const math = { svg: '<svg/>', latex: 'y = x', renderer: 'function-plot', width: 520, height: 520 };
  let validated;
  h.context.window.excalidrawZMath = { validateMath: value => { validated = value; } };
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'math', math });
  await h.settle();
  assert.equal(validated, math);
  assert.equal(h.calls[0][0], 'latex');
  assert.equal(h.calls[0][1], math);
  assert.equal(h.calls[0][2].focus, 'center');
  assert.equal(h.calls[0][2].captureUpdate, 'IMMEDIATELY');
  assert.ok(h.posts.some(message => message.event === 'document.changed' && message.payload.contentDirty));
});

test('Failed math validation cannot insert, acknowledge or dirty the document', async () => {
  const h = await harness();
  h.context.window.excalidrawZMath = { validateMath: () => { throw new Error('Invalid math SVG'); } };
  const id = h.send('canvas.insertContent', { contextId: 'file-a', kind: 'math', math: {} });
  await h.settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'bridge.error');
  assert.equal(h.posts[0].correlationId, id);
});

test('Mermaid previews convert and export without inserting, dirtying or changing the active scene', async () => {
  const elements = [{ id: 'preview-node', type: 'rectangle' }];
  const files = { resource: { dataURL: 'data:image/svg+xml;base64,eA==' } };
  const calls = [];
  const h = await harness({ mermaidToElements: async (...args) => { calls.push(args); return { elements, files }; } });
  const request = h.send('canvas.requestMermaidPreview', { source: '  flowchart TD\n A-->B  ' });
  await h.settle();
  assert.equal(calls[0][0], 'flowchart TD\n A-->B');
  assert.equal(calls[0][1].regenerateIds, true);
  assert.equal(h.calls.length, 1);
  assert.equal(h.calls[0][0], 'libraryPreview');
  assert.equal(h.calls[0][1], elements);
  assert.equal(h.calls[0][2], files);
  assert.equal(h.calls[0][3].withBackground, true);
  assert.equal(h.calls[0][3].exportWithDarkMode, false);
  assert.equal(h.calls[0][3].viewBackgroundColor, '#ffffff');
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'canvas.mermaidPreview');
  assert.equal(h.posts[0].correlationId, request);
});

test('Invalid Mermaid previews return correlated errors and never dirty the document', async () => {
  const h = await harness({ mermaidToElements: async () => { throw new Error('Parse error'); } });
  for (const source of ['', '   ', 'x'.repeat(100001), 'flowchart TD\n A[broken']) {
    const request = h.send('canvas.requestMermaidPreview', { source });
    await h.settle();
    assert.equal(h.posts.find(message => message.correlationId === request).event, 'bridge.error');
  }
  assert.equal(h.calls.length, 0);
  assert.ok(!h.posts.some(message => message.event === 'document.changed'));
});

test('Empty Mermaid conversion and failed image export cannot become valid previews', async () => {
  const empty = await harness({ mermaidToElements: async () => ({ elements: [] }) });
  empty.send('canvas.requestMermaidPreview', { source: 'flowchart TD' });
  await empty.settle();
  assert.equal(empty.posts[0].event, 'bridge.error');
  assert.equal(empty.calls.length, 0);
  const failed = await harness({ mermaidToElements: async () => ({ elements: [{ id: 'a' }] }),
    exportElementsToBlob: async () => ({ blobData: '' }) });
  failed.send('canvas.requestMermaidPreview', { source: 'flowchart TD\n A-->B' });
  await failed.settle();
  assert.equal(failed.posts[0].event, 'bridge.error');
});

test('Invalid source and stale document never mutate the canvas', async () => {
  const h = await harness();
  h.send('canvas.insertContent', { contextId: 'file-b', kind: 'mermaid', source: 'graph TD' });
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'latex', source: ' ' });
  await h.settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.filter(m => m.event === 'bridge.error').length, 2);
});

test('Library insertion remaps IDs, groups, frames, text containers and arrow bindings without mutating stored items', async () => {
  const h = await harness();
  const geometry = { x: 10, y: 20, width: 40, height: 50 };
  const elements = [
    { ...geometry, id: 'frame', type: 'frame' },
    { ...geometry, id: 'shape', type: 'rectangle', groupIds: ['group'], frameId: 'frame',
      boundElements: [{ id: 'label', type: 'text' }, { id: 'arrow', type: 'arrow' }, { id: 'absent', type: 'text' }], customData: { future: true } },
    { ...geometry, id: 'label', type: 'text', groupIds: ['group'], containerId: 'shape' },
    { ...geometry, id: 'arrow', type: 'arrow', startBinding: { elementId: 'shape', focus: 0 }, endBinding: { elementId: 'absent' } },
  ];
  const original = JSON.stringify(elements);
  const payload = { contextId: 'file-a', kind: 'libraryItem', elements, files: { file: { dataURL: 'data:image/png;base64,eA==' } } };
  const requestId = h.send('canvas.insertContent', payload);
  await h.settle();
  h.send('canvas.insertContent', payload);
  await h.settle();
  const first = h.calls[0][1], second = h.calls[1][1];
  assert.equal(h.calls[0][2].position, 'viewport-center');
  assert.equal(h.calls[0][2].focus, false);
  assert.equal(h.calls[0][2].files, payload.files);
  assert.equal(first[1].frameId, first[0].id);
  assert.equal(first[2].containerId, first[1].id);
  assert.equal(first[3].startBinding.elementId, first[1].id);
  assert.equal(first[3].endBinding, null);
  assert.equal(first[1].boundElements.length, 2);
  assert.equal(first[1].boundElements[0].id, first[2].id);
  assert.equal(first[1].groupIds[0], first[2].groupIds[0]);
  assert.notEqual(first[1].groupIds[0], second[1].groupIds[0]);
  for (let index = 0; index < first.length; index++) assert.notEqual(first[index].id, second[index].id);
  assert.equal(first[1].customData.future, true);
  assert.equal(JSON.stringify(elements), original);
  assert.ok(h.posts.some(message => message.event === 'canvas.contentInserted' && message.correlationId === requestId));
  assert.equal(h.posts.filter(message => message.event === 'document.changed').length, 2);
});

test('Library drop position is converted from viewport pixels to zoomed scene coordinates', async () => {
  const h = await harness();
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'libraryItem', position: { x: 200, y: 300 },
    elements: [{ id: 'shape', type: 'rectangle', x: 0, y: 0, width: 10, height: 10 }] });
  await h.settle();
  const position = h.calls[0][2].position;
  assert.equal(position.x, 90);
  assert.equal(position.y, 130);
  assert.equal(position.anchor, 'center');
});

test('Repeated library drops copy to each pointer position without changing the stored item or camera', async () => {
  const camera = { scrollX: -120, scrollY: 80, zoom: 0.5 };
  const h = await harness({ getCamera: () => camera });
  const elements = [{ id: 'image', type: 'image', x: 10, y: 20, width: 40, height: 50, fileId: 'asset' }];
  const files = { asset: { dataURL: 'data:image/png;base64,eA==' } };
  const original = JSON.stringify({ elements, files, camera });
  for (const position of [{ x: 0, y: 0 }, { x: 450, y: 200 }]) {
    h.send('canvas.insertContent', { contextId: 'file-a', kind: 'libraryItem', elements, files, position });
    await h.settle();
  }
  const first = h.calls[0], second = h.calls[1];
  assert.deepEqual({ ...first[2].position }, { x: 120, y: -80, anchor: 'center' });
  assert.deepEqual({ ...second[2].position }, { x: 1020, y: 320, anchor: 'center' });
  assert.notEqual(first[1][0].id, second[1][0].id);
  assert.equal(first[1][0].fileId, 'asset');
  assert.equal(second[2].files, files);
  assert.ok(h.calls.every(call => call[0] === 'libraryItem' && call[2].focus === false));
  assert.equal(JSON.stringify({ elements, files, camera }), original);
  assert.equal(h.posts.filter(message => message.event === 'document.changed').length, 2);
});

test('A library drop from the previous document is rejected and a new drag can insert normally', async () => {
  const h = await harness();
  const elements = [{ id: 'shape', type: 'rectangle', x: 0, y: 0, width: 10, height: 10 }];
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' });
  await h.settle();
  h.posts.length = 0;
  const stale = h.send('canvas.insertContent', { contextId: 'file-a', kind: 'libraryItem', elements, position: { x: 10, y: 20 } });
  await h.settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'bridge.error');
  assert.equal(h.posts[0].correlationId, stale);
  const current = h.send('canvas.insertContent', { contextId: 'file-b', kind: 'libraryItem', elements, position: { x: 30, y: 40 } });
  await h.settle();
  assert.equal(h.calls.length, 1);
  assert.ok(h.posts.some(message => message.event === 'canvas.contentInserted' && message.correlationId === current));
  assert.equal(h.posts.find(message => message.event === 'document.changed').payload.fileId, 'file-b');
});

test('Invalid and stale library insertions never mutate the canvas', async () => {
  const h = await harness();
  const element = { id: 'shape', type: 'rectangle', x: 0, y: 0, width: 10, height: 10 };
  h.send('canvas.insertContent', { contextId: 'file-b', kind: 'libraryItem', elements: [element] });
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'libraryItem', elements: [element, element] });
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'libraryItem', elements: [{ ...element, isDeleted: true }] });
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'libraryItem', elements: [element], position: { x: 'bad', y: 2 } });
  await h.settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.filter(message => message.event === 'bridge.error').length, 4);
});

test('Library thumbnails use element bounds and never load or modify the active document', async () => {
  const h = await harness();
  const requestId = h.send('document.requestPreview', { document: { elements: [], files: {} }, theme: 'dark', fitToElements: true });
  await h.settle();
  assert.equal(h.calls.length, 1);
  assert.equal(h.calls[0][0], 'libraryPreview');
  assert.equal(h.calls[0][3].exportWithDarkMode, true);
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'document.preview');
  assert.equal(h.posts[0].correlationId, requestId);
  h.send('document.requestPreview', { document: { elements: [] }, theme: 'light' });
  await h.settle();
  assert.equal(h.calls[1][0], 'viewportPreview');
});

test('Export snapshots capture live unsaved elements and resources without changing the canvas', async () => {
  const snapshot = { elements: [{ id: 'latest', type: 'image', fileId: 'asset' }],
    appState: { viewBackgroundColor: '#fffaee' }, files: { asset: { dataURL: 'data:image/png;base64,eA==' } } };
  const h = await harness({ getCurrentFileSnapshot: async () => snapshot });
  h.send('document.open', { document: { elements: [], futureMetadata: { keep: true } }, fileId: 'file-a' });
  await h.settle(); h.posts.length = 0;
  const id = h.send('document.requestExport', { contextId: 'file-a', format: 'snapshot' });
  await h.settle();
  const result = h.posts.find(message => message.event === 'document.export');
  assert.equal(result.correlationId, id);
  assert.equal(result.payload.document.futureMetadata.keep, true);
  assert.equal(result.payload.document.elements[0].id, 'latest');
  assert.equal(result.payload.document.files.asset.dataURL, snapshot.files.asset.dataURL);
  snapshot.elements[0].id = 'changed-again';
  assert.equal(result.payload.document.elements[0].id, 'latest');
  assert.equal(h.posts.length, 1);
  assert.equal(h.calls.length, 0);
});

const exportDocument = { elements: [{ id: 'shape', type: 'rectangle' }, { id: 'deleted', isDeleted: true }],
  appState: { viewBackgroundColor: '#fffaee' }, files: { asset: { dataURL: 'data:image/png;base64,eA==' } } };
const exportOptions = { contextId: 'file-a', format: 'png', theme: 'dark', withBackground: false, embedScene: true, scale: 3, document: exportDocument };

test('PNG export forwards frozen scene, resources, appearance, background, editability and scale to core', async () => {
  const h = await harness();
  const original = JSON.stringify(exportDocument);
  const id = h.send('document.requestExport', exportOptions);
  await h.settle();
  const call = h.calls[0];
  assert.equal(call[1].length, 1);
  assert.equal(call[1][0].id, 'shape');
  assert.equal(call[2].asset.dataURL, exportDocument.files.asset.dataURL);
  assert.equal(call[3].exportEmbedScene, true);
  assert.equal(call[3].withBackground, false);
  assert.equal(call[3].exportWithDarkMode, true);
  assert.equal(call[3].exportScale, 3);
  assert.equal(call[3].viewBackgroundColor, '#fffaee');
  assert.equal(JSON.stringify(exportDocument), original);
  assert.equal(h.posts[0].correlationId, id);
  assert.equal(h.posts[0].event, 'document.export');
  assert.equal(h.posts.length, 1);
});

test('SVG export uses shared core including embedded scene and the frozen background', async () => {
  const calls = [];
  const h = await harness({ exportElementsToSvg: async (...args) => { calls.push(args); return { svg: '<svg viewBox="0 0 200 100" />' }; } });
  h.send('document.requestExport', { ...exportOptions, format: 'svg' });
  await h.settle();
  assert.equal(calls[0][0].length, 1);
  assert.equal(calls[0][2], true);
  assert.equal(calls[0][3], false);
  assert.equal(calls[0][4], true);
  assert.equal(calls[0][5], 1);
  assert.equal(calls[0][6], '#fffaee');
  assert.equal(h.posts[0].payload.svg, '<svg viewBox="0 0 200 100" />');
  assert.equal(h.posts[0].payload.format, 'svg');
});

test('Invalid, empty and stale export requests never invoke render helpers', async () => {
  const h = await harness();
  for (const options of [{ contextId: 'file-b' }, { scale: 0 }, { scale: '3' }, { theme: 'system' },
    { format: 'html' }, { embedScene: 'true' }, { withBackground: undefined }, { document: { elements: [] } }]) {
    h.send('document.requestExport', { ...exportOptions, ...options });
  }
  await h.settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.length, 8);
  assert.ok(h.posts.every(message => message.event === 'bridge.error'));
});

test('Changing files during an export rejects its late result', async () => {
  let complete;
  const h = await harness({ exportElementsToBlob: () => new Promise(resolve => complete = resolve) });
  const id = h.send('document.requestExport', exportOptions);
  await h.settle();
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' });
  await h.settle();
  complete({ blobData: 'eA==' });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.ok(!h.posts.some(message => message.event === 'document.export'));
});

test('Changing files while a snapshot is captured rejects its late snapshot', async () => {
  let complete;
  const h = await harness({ getCurrentFileSnapshot: () => new Promise(resolve => complete = resolve) });
  const id = h.send('document.requestExport', { contextId: 'file-a', format: 'snapshot' });
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' });
  await h.settle();
  complete({ elements: [] });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
});

test('Oversized and incomplete exported images report correlated errors', async () => {
  const h = await harness({ exportElementsToBlob: async () => ({ blobData: '' }) });
  const id = h.send('document.requestExport', exportOptions);
  await h.settle();
  assert.equal(h.posts[0].event, 'bridge.error');
  assert.equal(h.posts[0].correlationId, id);
});

test('Ctrl+Shift+S in the canvas requests native export without opening the core dialog', async () => {
  const h = await harness();
  const key = keyEvent('keydown', 'S', { ctrlKey: true, shiftKey: true });
  h.listeners.keydown(key);
  assert.equal(key.defaultPrevented, true);
  assert.equal(key.propagationStopped, true);
  assert.equal(h.posts[0].event, 'canvas.exportRequested');
  h.listeners.keydown(keyEvent('keydown', 's', { ctrlKey: true }));
  assert.equal(h.posts.length, 2);
  assert.equal(h.posts[1].event, 'canvas.windowCommandRequested');
  assert.equal(h.posts[1].payload.command, 'save-file');
});

test('Core syntax failures return to the dialog without a success or dirty event', async () => {
  const h = await harness({ insertFromMermaid: async () => { throw new Error('Parse error'); } });
  const id = h.send('canvas.insertContent', { contextId: 'file-a', kind: 'mermaid', source: 'invalid' });
  await h.settle();
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'bridge.error');
  assert.equal(h.posts[0].correlationId, id);
});

test('History previews preserve checkpoint content and never mutate or dirty the active drawing', async () => {
  const h = await harness();
  const document = { elements: [{ id: 'old-shape', type: 'rectangle', x: 0, y: 0, width: 50, height: 50 }],
    appState: { viewBackgroundColor: '#abc123', width: 1024, height: 640, scrollX: 100, scrollY: -25, zoom: { value: 2 } },
    files: { image: { dataURL: 'data:image/png;base64,eA==' } } };
  const original = JSON.stringify(document);
  const row = h.send('document.requestPreview', { document, theme: 'dark', fitToElements: false, maxViewportEdge: 256 });
  await h.settle();
  assert.equal(h.calls[0][0], 'viewportPreview');
  assert.equal(h.calls[0][1].files, document.files);
  assert.equal(h.calls[0][1].appState.scrollX, 100);
  assert.equal(h.calls[0][1].appState.scrollY, -25);
  assert.equal(h.calls[0][1].appState.width, 256);
  assert.equal(h.calls[0][1].appState.height, 160);
  assert.equal(h.calls[0][1].appState.zoom.value, 0.5);
  assert.equal(h.calls[0][1].appState.theme, 'dark');
  const detail = h.send('document.requestPreview', { document, theme: 'light', fitToElements: true });
  await h.settle();
  assert.equal(h.calls[1][0], 'libraryPreview');
  assert.equal(h.calls[1][3].viewBackgroundColor, '#abc123');
  assert.equal(h.calls[1][2], document.files);
  assert.equal(JSON.stringify(document), original);
  assert.equal(h.posts.length, 2);
  assert.equal(h.posts[0].correlationId, row);
  assert.equal(h.posts[1].correlationId, detail);
  assert.ok(h.posts.every(message => message.event === 'document.preview'));
});

test('A live file cover preserves the current viewport and rejects results after the editor switches drawings', async () => {
  let finishPreview;
  const scene = { elements: [{ id: 'live-shape' }], files: {}, appState: { width: 1440, height: 800, scrollX: 44, scrollY: -12, zoom: { value: 1.5 } } };
  const rendered = [];
  const h = await harness({
    _api: { getSceneElements: () => scene.elements, getAppState: () => scene.appState, getFiles: () => scene.files },
    exportViewportToBlob: input => {
      rendered.push(input);
      return new Promise(resolve => finishPreview = resolve);
    },
  });
  const request = { contextId: 'file-a', theme: 'dark', maxViewportEdge: 720 };
  const current = h.send('document.requestPreview', request);
  await h.settle();
  assert.equal(rendered[0].elements, scene.elements);
  assert.equal(rendered[0].appState.scrollX, 44);
  assert.equal(rendered[0].appState.scrollY, -12);
  assert.equal(rendered[0].appState.width, 720);
  assert.equal(rendered[0].appState.zoom.value, .75);
  finishPreview({ blobData: 'eA==' });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === current).payload.contextId, 'file-a');

  const pending = h.send('document.requestPreview', request);
  await h.settle();
  h.send('document.open', { fileId: 'file-b', document: { elements: [] } });
  await h.settle();
  finishPreview({ blobData: 'eA==' });
  await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === pending).event, 'bridge.error');
});

test('A file cover can finish refreshing while another drawing is opened without using or modifying its scene', async () => {
  let finishPreview;
  const renderedScenes = [];
  const h = await harness({
    exportViewportToBlob: scene => {
      renderedScenes.push(scene);
      return new Promise(resolve => finishPreview = resolve);
    },
  });
  const saved = { elements: [{ id: 'latest-a', type: 'rectangle', version: 2 }],
    appState: { scrollX: 150, scrollY: -25, zoom: { value: 1.5 } }, files: {} };
  const original = JSON.stringify(saved);
  const preview = h.send('document.requestPreview', { document: saved, theme: 'dark' });
  await h.settle();
  const open = h.send('document.open', { fileId: 'file-b', document: { elements: [{ id: 'b' }] } });
  await h.settle();
  assert.ok(h.posts.some(message => message.event === 'document.loaded' && message.correlationId === open));
  finishPreview({ blobData: 'eA==', width: 1200, height: 800 });
  await h.settle();
  assert.equal(renderedScenes.length, 1);
  assert.equal(renderedScenes[0].elements, saved.elements);
  assert.equal(renderedScenes[0].appState.scrollX, 150);
  assert.equal(renderedScenes[0].appState.zoom.value, 1.5);
  assert.equal(JSON.stringify(saved), original);
  assert.ok(h.posts.some(message => message.event === 'document.preview' && message.correlationId === preview));
  assert.ok(!h.posts.some(message => message.event === 'document.changed'));
  h.send('canvas.insertContent', { contextId: 'file-b', kind: 'mermaid', source: 'graph TD; A-->B' });
  await h.settle();
  assert.ok(h.posts.some(message => message.event === 'canvas.contentInserted' && message.payload.contextId === 'file-b'));
});

test('PDF viewer decodes bytes and inserts in the visible canvas', async () => {
  const h = await harness();
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'pdfViewer', base64: 'JVBERg==', totalPages: 3 });
  await h.settle();
  assert.equal(Buffer.from(h.calls[0][1]).toString(), '%PDF');
  assert.equal(h.calls[0][2].totalPages, 3);
  assert.equal(h.calls[0][2].x, -10);
});

test('Dropping a PDF opens native options with the source and scene position without inserting it', async () => {
  const h = await harness();
  h.context.window.webkit.messageHandlers.excalidrawZ.postMessage({ event: 'onDropPDF', data: {
    fileName: 'Document.pdf', fileSize: 4, base64Data: 'JVBERg==', sceneX: -120.5, sceneY: 240,
  } });
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'canvas.pdfDropRequested');
  assert.equal(h.posts[0].payload.contextId, 'file-a');
  assert.equal(h.posts[0].payload.sceneX, -120.5);
  assert.equal(h.posts[0].payload.base64, 'JVBERg==');
});

test('Malformed or oversized dropped PDFs do not insert content', async () => {
  const h = await harness();
  for (const data of [{ sceneX: NaN }, { fileSize: 21 * 1024 * 1024 }, { base64Data: '' }]) {
    h.context.window.webkit.messageHandlers.excalidrawZ.postMessage({ event: 'onDropPDF', data: {
      fileName: 'Document.pdf', fileSize: 4, base64Data: 'JVBERg==', sceneX: 10, sceneY: 20, ...data,
    } });
  }
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.length, 3);
  assert.ok(h.posts.every(message => message.event === 'bridge.error'));
});

test('A confirmed PDF viewer keeps the original canvas drop point', async () => {
  const h = await harness();
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'pdfViewer', base64: 'JVBERg==', totalPages: 3,
    position: { x: -120.5, y: 240 } });
  await h.settle();
  assert.equal(h.calls[0][2].x, -120.5);
  assert.equal(h.calls[0][2].y, 240);
  assert.equal(h.posts.find(message => message.event === 'canvas.contentInserted').payload.contextId, 'file-a');
});

test('PDF tiles preserve page order, dimensions and wrapping', async () => {
  const h = await harness();
  const pages = [{ imageData: 'data:image/png;base64,eA==', width: 400, height: 600 }];
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'pdfTiles', pages, direction: 'horizontal', itemsPerLine: 2 });
  await h.settle();
  assert.equal(h.calls[0][1], pages);
  assert.equal(h.calls[0][2].itemsPerLine, 2);
  assert.equal(h.calls[0][2].direction, 'horizontal');
});

test('An in-flight conversion blocks document loads and duplicate insertions', async () => {
  let finish;
  const h = await harness({ insertFromMermaid: () => new Promise(resolve => finish = resolve) });
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'mermaid', source: 'graph TD' });
  h.send('document.open', { document: {}, fileId: 'file-b' });
  h.send('canvas.insertContent', { contextId: 'file-a', kind: 'mermaid', source: 'graph TD' });
  await h.settle();
  assert.equal(h.posts.filter(m => m.event === 'bridge.error').length, 2);
  finish();
  await h.settle();
  assert.equal(h.posts.find(m => m.event === 'canvas.contentInserted').payload.contextId, 'file-a');
});

test('Canvas inspector preferences request and update use the helper contract', async () => {
  const h = await harness();
  const requestId = h.send('canvas.requestPreferences', {});
  h.send('canvas.setPreferences', { preferences: { zenModeEnabled: true } });
  await h.settle();
  const response = h.posts.find(m => m.event === 'canvas.preferencesChanged');
  assert.equal(response.correlationId, requestId);
  assert.equal(response.payload.preferences.gridModeEnabled, true);
  assert.deepEqual(h.calls.find(call => call[0] === 'preferences')[1], { zenModeEnabled: true });
});

test('Canvas drawing settings apply through the helper and mirror core changes', async () => {
  const h = await harness();
  h.send('canvas.setDrawingSettings', { settings: { currentItemStrokeColor: '#e03131' } });
  h.context.window.webkit.messageHandlers.excalidrawZ.postMessage({
    event: 'onUserSettingsChanged',
    data: { currentItemBackgroundColor: 'transparent' },
  });
  await h.settle();
  assert.deepEqual(h.calls.find(call => call[0] === 'drawingSettings')[1],
    { currentItemStrokeColor: '#e03131' });
  assert.equal(h.posts.find(m => m.event === 'canvas.drawingSettingsChanged')
    .payload.settings.currentItemBackgroundColor, 'transparent');
});

test('Canvas inspector search returns correlated results and focuses matches', async () => {
  const h = await harness();
  const requestId = h.send('canvas.search', { query: 'test', caseSensitive: true });
  h.send('canvas.focusSearchResult', { elementId: 'text-1' });
  h.send('canvas.clearSearch', {});
  await h.settle();
  const response = h.posts.find(m => m.event === 'canvas.searchResults');
  assert.equal(response.correlationId, requestId);
  assert.equal(response.payload.results[0].elementId, 'text-1');
  assert.deepEqual(h.calls.find(call => call[0] === 'focusSearchResult'), ['focusSearchResult', 'text-1']);
  assert.ok(h.calls.some(call => call[0] === 'clearSearch'));
});

test('Ctrl+F inside the canvas requests the native search inspector', async () => {
  const h = await harness();
  let prevented = false;
  let stopped = false;
  h.listeners.keydown({ key: 'f', ctrlKey: true, metaKey: false, altKey: false,
    repeat: false, isComposing: false, preventDefault: () => prevented = true,
    stopImmediatePropagation: () => stopped = true });
  assert.equal(h.posts[0].event, 'canvas.searchRequested');
  assert.equal(prevented, true);
  assert.equal(stopped, true);
});

test('Held Space reaches the core synchronously, including repeat and release, without a native round trip', async () => {
  const h = await harness();
  const received = [];
  const events = [keyEvent('keydown', ' '), keyEvent('keydown', ' ', { repeat: true }),
    keyEvent('keyup', ' ')];
  for (const event of events) {
    h.listeners[event.type]?.(event);
    if (!event.propagationStopped) received.push(event);
    assert.equal(event.defaultPrevented, false);
  }
  assert.deepEqual(received, events);
  assert.equal(h.posts.length, 0);
  assert.equal(h.calls.length, 0);
});

test('Space in text entry is left alone and tool shortcuts still respect text focus', async () => {
  const h = await harness();
  const target = new TestElement(true);
  for (const key of [' ', 'r', '1', 'q']) {
    const event = keyEvent('keydown', key, { target });
    h.listeners.keydown(event);
    assert.equal(event.defaultPrevented, false);
    assert.equal(event.propagationStopped, false);
  }
  assert.equal(h.posts.length, 0);
});

test('Tool ordering and lock keys continue to use the native toolbar', async () => {
  const h = await harness();
  for (const key of ['1', '0', 'r', 'h', 'q']) {
    const event = keyEvent('keydown', key);
    h.listeners.keydown(event);
    assert.equal(event.defaultPrevented, true);
    assert.equal(event.propagationStopped, true);
  }
  assert.deepEqual(h.posts.map(message => message.payload.key), ['1', '0', 'r', 'h', 'q']);
  assert.ok(h.posts.every(message => message.event === 'canvas.keyboardAction'));
});

test('Physical and synthetic Escape reach the core without being recaptured', async () => {
  const h = await harness();
  for (const isTrusted of [true, false]) {
    const event = keyEvent('keydown', 'Escape', { isTrusted });
    h.listeners.keydown(event);
    assert.equal(event.defaultPrevented, false);
    assert.equal(event.propagationStopped, false);
  }
  assert.equal(h.posts.length, 0);
});

test('A one-shot native Space command is rejected instead of starting a stuck pan', async () => {
  const h = await harness({ toggleToolbarAction: key => h.calls.push(['toolbar', key]) });
  const requestId = h.send('canvas.performKeyboardAction', { key: 'space' });
  await h.settle();
  assert.equal(h.calls.length, 0);
  assert.equal(h.posts.length, 1);
  assert.equal(h.posts[0].event, 'bridge.error');
  assert.equal(h.posts[0].correlationId, requestId);
});

async function presentationReply(h, event, payload) {
  const id = h.send(event, payload);
  for (let attempt = 0; attempt < 100; attempt++) {
    const reply = h.posts.find(message => message.correlationId === id);
    if (reply) return reply;
    await new Promise(resolve => setTimeout(resolve, 5));
  }
  assert.fail('Presentation bridge response timed out');
}

const presentationFrame = { id: 'frame-1', type: 'frame', name: '  Opening  ', x: 100, y: 200,
  width: 1000, height: 500, version: 1, versionNonce: 10 };

test('Presentation reads only live frames and produces stable keys without changing the canvas', async () => {
  const elements = [{ ...presentationFrame }, { ...presentationFrame, id: 'empty-name', name: ' ' },
    { ...presentationFrame, id: 'deleted', isDeleted: true }, { ...presentationFrame, id: 'magic', type: 'magicframe' },
    { ...presentationFrame, id: 'zero', width: 0 }, { id: 'rect', type: 'rectangle', version: 2, frameId: 'frame-1' }];
  const original = JSON.stringify(elements);
  const h = await harness({ _api: { getSceneElements: () => elements, getAppState: () => ({ viewBackgroundColor: '#abc123' }) } });
  const first = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  const second = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  assert.equal(first.event, 'canvas.presentationFrames');
  assert.deepEqual(Array.from(first.payload.frames, frame => frame.title), ['Opening', 'Slide 2']);
  assert.equal(first.payload.frames[0].renderKey.length, 64);
  assert.equal(first.payload.frames[0].renderKey, second.payload.frames[0].renderKey);
  elements.at(-1).version++;
  const changed = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  assert.notEqual(first.payload.frames[0].renderKey, changed.payload.frames[0].renderKey);
  assert.equal(first.payload.frames[1].renderKey, changed.payload.frames[1].renderKey);
  elements.at(-1).version--;
  assert.equal(JSON.stringify(elements), original);
  assert.equal(h.calls.length, 0);
  assert.ok(h.posts.every(message => message.event === 'canvas.presentationFrames'));
});

test('Presentation preview uses frame clipping, bound contents and live image files with background and theme', async () => {
  const frame = { ...presentationFrame, width: 4800 };
  const child = { id: 'image', type: 'image', frameId: frame.id, fileId: 'asset', version: 1 };
  const elements = [frame, child, { id: 'outside', type: 'rectangle' }, { id: 'deleted', frameId: frame.id, isDeleted: true }];
  const original = JSON.stringify(elements);
  const h = await harness({ _api: { getSceneElements: () => elements, getAppState: () => ({ viewBackgroundColor: '#abc123' }) } });
  const metadata = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  const renderKey = metadata.payload.frames[0].renderKey;
  const reply = await presentationReply(h, 'canvas.requestPresentationPreview', { contextId: 'file-a', frameId: frame.id, renderKey, theme: 'dark' });
  assert.equal(reply.event, 'document.preview');
  assert.equal(reply.payload.frameId, frame.id);
  assert.equal(reply.payload.renderKey, renderKey);
  const call = h.calls[0];
  assert.deepEqual(Array.from(call[1], element => element.id), ['image']);
  assert.equal(call[2], undefined);
  assert.equal(call[3].exportingFrame.id, frame.id);
  assert.equal(call[3].withBackground, true);
  assert.equal(call[3].exportWithDarkMode, true);
  assert.equal(call[3].viewBackgroundColor, '#abc123');
  assert.equal(call[3].exportScale, 0.5);
  assert.equal(JSON.stringify(elements), original);
  assert.ok(h.posts.every(message => message.event !== 'document.changed'));
});

test('Presentation rejects stale document and frame render keys before rendering', async () => {
  const elements = [{ ...presentationFrame }];
  const h = await harness({ _api: { getSceneElements: () => elements, getAppState: () => ({}) } });
  const metadata = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  elements[0].version++;
  const invalid = await presentationReply(h, 'canvas.requestPresentationPreview', { contextId: 'file-a', frameId: 'frame-1', renderKey: metadata.payload.frames[0].renderKey, theme: 'light' });
  assert.equal(invalid.event, 'bridge.error');
  const stale = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-b' });
  assert.equal(stale.event, 'bridge.error');
  assert.equal(h.calls.length, 0);
});

test('Changing files while exporting prevents a stale presentation cover from reaching the new file', async () => {
  let finish;
  const h = await harness({ _api: { getSceneElements: () => [{ ...presentationFrame }], getAppState: () => ({}) },
    exportElementsToBlob: () => new Promise(resolve => finish = resolve) });
  const metadata = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  const id = h.send('canvas.requestPresentationPreview', { contextId: 'file-a', frameId: 'frame-1', renderKey: metadata.payload.frames[0].renderKey, theme: 'light' });
  for (let attempt = 0; !finish && attempt < 100; attempt++) await new Promise(resolve => setTimeout(resolve, 5));
  assert.ok(finish);
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' }); await h.settle();
  finish({ blobData: 'eA==' }); await h.settle();
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  assert.ok(h.posts.every(message => message.event !== 'document.changed'));
});

test('A changed frame during export is rejected and the next refreshed request can succeed', async () => {
  let finish;
  const elements = [{ ...presentationFrame }];
  const h = await harness({ _api: { getSceneElements: () => elements, getAppState: () => ({}) },
    exportElementsToBlob: () => new Promise(resolve => finish = resolve) });
  const metadata = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  const id = h.send('canvas.requestPresentationPreview', { contextId: 'file-a', frameId: 'frame-1', renderKey: metadata.payload.frames[0].renderKey, theme: 'light' });
  for (let attempt = 0; !finish && attempt < 100; attempt++) await new Promise(resolve => setTimeout(resolve, 5));
  assert.ok(finish); elements[0].version++; finish({ blobData: 'eA==' });
  for (let attempt = 0; !h.posts.find(message => message.correlationId === id) && attempt < 100; attempt++) await new Promise(resolve => setTimeout(resolve, 5));
  assert.equal(h.posts.find(message => message.correlationId === id).event, 'bridge.error');
  const updated = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  assert.notEqual(updated.payload.frames[0].renderKey, metadata.payload.frames[0].renderKey);
});

test('A rejected presentation request during document loading cannot unlock the document load guard', async () => {
  let finish;
  const h = await harness();
  h.context.window.excalidrawZHelper.loadFileBuffer = (_, fileId, requestId) => new Promise(resolve => finish = () => resolve({ fileId, requestId }));
  h.send('document.open', { document: { elements: [] }, fileId: 'file-b' });
  const first = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  const second = await presentationReply(h, 'canvas.requestPresentationFrames', { contextId: 'file-a' });
  assert.match(first.payload.message, /loading/);
  assert.match(second.payload.message, /loading/);
  finish(); await h.settle();
});

test('Annotation document preparation uses the core helper and rejects stale contexts', async () => {
  let prepared = 0;
  const api = {getSceneElements:()=>[],getAppState:()=>({zoom:{value:1}}),getFiles:()=>({}),
    _excalidrawZ:{applyFileScene:async()=>({elementCount:0})}};
  const h=await harness({_api:api,toggleColorTheme:()=>{},prepareCanvas:()=>{},
    createScreenAnnotationDocument:options=>{prepared++;return {type:'excalidraw',elements:[],files:{},options};}},
    {location:{hash:'',search:'?screenAnnotation=1'},document:{createElement:()=>({}),head:{appendChild(){}}}},false);
  h.send('document.open',{document:annotationScene(),fileId:'annotation'});await h.settle();
  const valid=await presentationReply(h,'canvas.prepareScreenAnnotation',{contextId:'annotation',options:{mode:'raw'}});
  assert.equal(valid.event,'canvas.screenAnnotationPrepared');assert.equal(prepared,1);
  const stale=await presentationReply(h,'canvas.prepareScreenAnnotation',{contextId:'old',options:{mode:'raw'}});
  assert.equal(stale.event,'bridge.error');assert.equal(prepared,1);
});

test('Annotation insertion rejects stale targets and releases its guard after failure', async () => {
  let count=0,fail=true;
  const h=await harness({insertScreenAnnotationDocument:(document,options)=>{
    assert.equal(options.columns,4);assert.equal(options.gap,40);assert.equal(options.captureUpdate,'IMMEDIATELY');
    if(fail)throw new Error('Missing annotation resource');count++;
  }});
  assert.equal((await presentationReply(h,'canvas.insertScreenAnnotation',{contextId:'old',document:{}})).event,'bridge.error');
  assert.equal((await presentationReply(h,'canvas.insertScreenAnnotation',{contextId:'file-a',document:{}})).event,'bridge.error');
  fail=false;
  assert.equal((await presentationReply(h,'canvas.insertScreenAnnotation',{contextId:'file-a',document:{}})).event,'canvas.screenAnnotationInserted');
  assert.equal(count,1);
});

test('Bundled MathJax renders fractions and reports malformed LaTeX without a browser', () => {
  const context = vm.createContext({ console: { warn() {}, log() {}, error() {} } });
  vm.runInContext(fs.readFileSync(path.join(__dirname, '../../ExcalidrawZ/Resources/MathRendering/mathjax-svg-3.2.2.js'), 'utf8'), context);
  const convert = source => context.svg.SVGConverter.tex2svg([source], false, false, false, true,
    { display: true, em: 16, ex: 8, containerWidth: 640 }, {}, { loadPackages: ['base', 'ams'] }, { fontCache: 'local' })[0];
  assert.match(convert(String.raw`\frac{a}{b} = \sqrt{c}`), /<svg[^>]*width=/);
  assert.match(convert(String.raw`\frac{a}{`), /data-mjx-error/);
});
