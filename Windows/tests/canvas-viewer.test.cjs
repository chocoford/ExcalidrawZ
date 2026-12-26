const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const script = fs.readFileSync(path.join(__dirname, '../src/ExcalidrawZ.Canvas/Hosting/canvas-viewer.js'), 'utf8');

function editor() {
  const events = {}, frames = [], posts = [];
  const state = { scrollX: -30, scrollY: 40, zoom: { value: 2 }, width: 900, height: 600, offsetLeft: 12, offsetTop: 24 };
  let changed, context = 'drawing-a', unsubscribed = 0, elements = [], files = {};
  const scenes = [];
  const api = { getAppState: () => state, onChange: callback => { changed = callback; return () => unsubscribed++; },
    getSceneElementsIncludingDeleted: () => elements, getFiles: () => files };
  const window = { innerWidth: 900, innerHeight: 600, addEventListener: (name, callback) => { events[name] = callback; } };
  vm.runInNewContext(script, { window, location: { search: '' }, URLSearchParams, requestAnimationFrame: callback => frames.push(callback) });
  const target = { closest: selector => selector === 'canvas.excalidraw__canvas' ? target : null };
  return { state, posts, frames, events, api, target,
    scenes, setElements(value) { elements = value; }, setFiles(value) { files = value; },
    acknowledge(frame = scenes.at(-1)) { window.excalidrawZViewer.acknowledge(frame); },
    track(enabled, streamScene = false) { window.excalidrawZViewer.track({ _api: api }, (event, payload) => {
      if (event === 'canvas.viewerSceneChanged') scenes.push(payload); else if(event === 'canvas.viewerStateChanged') posts.push(payload);
    }, () => context, { enabled, streamScene, sessionId: 'mirror' }); },
    flush() { while (frames.length) frames.shift()(); },
    move(x, y, buttons = 0) { events.pointermove({ target, clientX: x, clientY: y, buttons }); },
    change() { changed(elements, state, files); }, setContext(value) { context = value; }, get unsubscribed() { return unsubscribed; } };
}

function viewer() {
  const state = {scrollX:0,scrollY:0,zoom:{value:1},width:1200,height:800,collaborators:new Map()}, updates=[], added=[], events={};
  let elements=[];
  const api={getAppState:()=>state,updateScene:update=>{updates.push(update);Object.assign(state,update.appState);if(update.collaborators)state.collaborators=update.collaborators;if(update.elements)elements=update.elements;},
    addFiles:files=>added.push(...files)};
  const document={head:{appendChild(){}},createElement:()=>({}),documentElement:{classList:{add(){},toggle(){}}}};
  const window={innerWidth:1200,innerHeight:800,addEventListener:(name,callback)=>events[name]=callback};
  vm.runInNewContext(script,{window,document,location:{search:'?viewer=1'},URLSearchParams});
  const bridge=window.excalidrawZViewer;
  const configure=(options={})=>bridge.configure({_api:api},{sessionId:'mirror',followCamera:true,pointerVisible:true,pointerColor:'#ffa8a8',...options});
  configure();
  return {state,updates,added,events,configure,bridge,get elements(){return elements;},
    scene:(scene,contextId='drawing-a')=>bridge.scene({_api:api},{sessionId:'mirror',contextId,width:900,height:600,scrollX:-30,scrollY:40,zoom:2,scene}),
    pointer:point=>bridge.pointer({_api:api},{sessionId:'mirror',contextId:'drawing-a',viewport:{width:900,height:600,scrollX:-30,scrollY:40,zoom:2},pointer:point}),
    get cursor(){return state.collaborators.get('excalidrawz-local-viewer-presenter');}};
}

test('Scene changes stream on animation frames without a fixed refresh interval', () => {
  const h=editor();h.track(true,true);h.flush();assert.equal(h.scenes.length,1);assert.equal(h.scenes[0].scene.reset,true);h.acknowledge();
  for(let i=1;i<=12;i++){
    h.setElements([{id:'shape',version:i,versionNonce:i,index:'a0'}]);h.change();h.flush();
    assert.equal(h.scenes.length,i+1);assert.equal(h.scenes.at(-1).scene.elements[0].version,i);h.acknowledge();
  }
  const before=h.scenes.length;h.state.scrollX=100;h.change();h.flush();assert.equal(h.scenes.length,before,'Camera-only changes must not resend the scene.');
});

test('Backpressure keeps the newest scene and does not resend unchanged image data', () => {
  const h=editor();h.setFiles({image:{id:'image',dataURL:'data:old',mimeType:'image/png'}});
  h.setElements([{id:'shape',version:1,fileId:'image',type:'image'}]);h.track(true,true);h.flush();
  for(let i=2;i<=100;i++){h.setElements([{id:'shape',version:i,fileId:'image',type:'image'}]);h.change();h.flush();}
  assert.equal(h.scenes.length,1);
  h.acknowledge({...h.scenes[0],sequence:999});h.flush();assert.equal(h.scenes.length,1);
  h.acknowledge(h.scenes[0]);h.flush();assert.equal(h.scenes.length,2);assert.equal(h.scenes[1].scene.elements[0].version,100);
  assert.equal(Object.keys(h.scenes[1].scene.files).length,0);
  h.acknowledge();h.setFiles({image:{id:'image',dataURL:'data:new',mimeType:'image/png'}});h.change();h.flush();
  assert.equal(h.scenes.at(-1).scene.files.image.dataURL,'data:new');
});

test('Undo, deletion and document switches produce complete replacement snapshots', () => {
  const h=editor();h.setElements([{id:'one',version:4},{id:'two',version:2}]);h.track(true,true);h.flush();h.acknowledge();
  h.setElements([{id:'one',version:5}]);h.change();h.flush();assert.equal(h.scenes.at(-1).scene.reset,true);h.acknowledge();
  h.setElements([{id:'one',version:1}]);h.change();h.flush();assert.equal(h.scenes.at(-1).scene.reset,true);
  const old=h.scenes.at(-1);h.setContext('drawing-b');h.track(true,true);h.flush();
  assert.equal(h.scenes.at(-1).contextId,'drawing-b');assert.equal(h.scenes.at(-1).scene.reset,true);
  h.setElements([{id:'latest',version:1}]);h.change();h.flush();const count=h.scenes.length;
  h.acknowledge(old);h.flush();assert.equal(h.scenes.length,count,'A retired acknowledgement must not unlock the new scene.');
});

test('Viewer uses the same core collaborator pointer, press feedback and laser color as macOS', () => {
  const h=viewer();h.scene({reset:true,elements:[{id:'shape'}],files:{},appState:{}});
  h.pointer({visible:true,x:20,y:40,pressed:false,laser:false});
  assert.equal(h.cursor.pointer.tool,'pointer');assert.equal(h.cursor.button,'up');assert.equal(h.cursor.color.stroke,'#ffa8a8');
  h.pointer({visible:true,x:21,y:41,pressed:true,laser:true});
  assert.equal(h.cursor.pointer.tool,'laser');assert.equal(h.cursor.button,'down');assert.equal(h.cursor.pointer.laserColor,'#ffa8a8');
  h.configure({pointerColor:'#a8e2ff'});assert.equal(h.cursor.pointer.laserColor,'#a8e2ff');assert.equal(h.cursor.color.background,'#a8e2ff');
  h.configure({pointerVisible:false});assert.equal(h.cursor,undefined);
  assert.equal(h.elements.length,1,'A presenter pointer must not become drawing content.');
});

test('Incremental Viewer scenes preserve held camera, pointer and image resources', () => {
  const h=viewer();h.scene({reset:true,elements:[{id:'image',type:'image',fileId:'same'}],elementIds:['image'],files:{same:{id:'same',dataURL:'data:old',mimeType:'image/png'}},appState:{}});
  const firstId=h.elements[0].fileId;assert.notEqual(firstId,'same');assert.equal(h.added.length,1);
  h.configure({followCamera:false});h.state.scrollX=77;h.state.zoom={value:1.3};h.pointer({visible:true,x:20,y:30});
  h.scene({reset:false,elements:[{id:'shape'}],elementIds:['image','shape'],files:{},appState:{viewBackgroundColor:'#222222'}});
  assert.equal(h.elements.length,2);assert.equal(h.added.length,1);assert.equal(h.state.scrollX,77);assert.equal(h.state.zoom.value,1.3);assert.ok(h.cursor);
  h.scene({reset:true,elements:[{id:'shape'}],elementIds:['shape'],files:{},appState:{}});
  assert.equal(h.elements.length,1);assert.equal(h.state.scrollX,77,'A full undo snapshot must preserve the held camera.');
  h.scene({reset:true,elements:[{id:'image',type:'image',fileId:'same'}],elementIds:['image'],files:{same:{id:'same',dataURL:'data:new',mimeType:'image/png'}},appState:{}},'drawing-b');
  assert.notEqual(h.elements[0].fileId,firstId,'Another document must not reuse an incompatible cached image.');assert.equal(h.cursor,undefined);
});

test('Viewer tracks scene coordinates with viewport offsets and coalesces pointer motion per frame', () => {
  const h = editor(); h.move(99, 88); h.flush(); assert.equal(h.posts.length, 0);
  h.track(true); h.flush();
  for (let i = 0; i < 100; i++) h.move(12 + i * 2, 224);
  assert.equal(h.posts.length, 1); h.flush();
  assert.equal(h.posts.length, 2);
  assert.equal(h.posts[1].pointer.x, 129); assert.equal(h.posts[1].pointer.y, 60);
  assert.equal(h.posts[1].contextId, 'drawing-a'); assert.equal(h.posts[1].sessionId, 'mirror');
});

test('Viewer camera tracking works without mouse motion and marks laser and pressed state', () => {
  const h = editor(); h.track(true); h.flush(); h.move(112, 224, 1); h.flush();
  h.state.zoom.value = 4; h.state.scrollX = -90; h.state.activeTool = { type: 'laser' }; h.change(); h.flush();
  const last = h.posts.at(-1); assert.equal(last.pointer.x, 115); assert.equal(last.pointer.pressed, true);
  assert.equal(last.pointer.laser, true); assert.equal(last.viewport.zoom, 4);
});

test('Pointer leaves, loading contexts, disabled tracking and old queued frames cannot leak a cursor', () => {
  const h = editor(); h.track(true); h.move(112, 224); h.flush();
  h.events.pointerout({ target: h.target, relatedTarget: null }); h.flush(); assert.equal(h.posts.at(-1).pointer.visible, false);
  h.move(112, 224); h.setContext(null); const count = h.posts.length; h.flush(); assert.equal(h.posts.length, count);
  h.setContext('drawing-b'); h.change(); h.flush(); assert.equal(h.posts.at(-1).contextId, 'drawing-b');
  h.move(200, 224); h.track(false); h.flush(); assert.equal(h.posts.at(-1).contextId, 'drawing-b');
  const disabledCount = h.posts.length; h.change(); h.move(10, 10); h.flush(); assert.equal(h.posts.length, disabledCount);
  assert.equal(h.unsubscribed, 1);
});
