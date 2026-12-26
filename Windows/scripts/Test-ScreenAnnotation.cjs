// Exercises the shipped canvas and native bridge in an isolated, headless Edge profile.
// No desktop window, accounts, screenshots, or network services are used.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const { spawn } = require('node:child_process');

async function main() {
  const bundle = path.resolve(__dirname, '../src/ExcalidrawZ.App/Content/Canvas');
  const bridge = fs.readFileSync(path.resolve(__dirname, '../src/ExcalidrawZ.Canvas/Hosting/canvas-bridge.js'), 'utf8');
  const holdMediaDatabase = process.argv.includes('--hold-media-db');
  const bootstrap = `${holdMediaDatabase ? `
    // Hold only the core helper's media-cache connection, not its independent key/value store.
    const openDatabase = indexedDB.open.bind(indexedDB);
    indexedDB.open = function(...args) {
      const request = openDatabase(...args);
      if (args[0] === 'files-db' && args[1] === 1) {
        Object.defineProperty(request, 'onsuccess', { configurable: true, writable: true, value: null });
        request.addEventListener('success', event => {
          window.__mediaDatabaseHeld = true;
          window.__releaseMediaDatabase = () => request.onsuccess?.call(request, event);
        }, { once: true });
      }
      return request;
    };
  ` : ''}
  window.__nativeMessages = []; window.chrome.webview = {
    postMessage: message => window.__nativeMessages.push(message),
    addEventListener: (_, callback) => window.__nativeReceive = message => callback({data: message})
  };\n${bridge}`;
  const browser = process.env.EDGE_PATH || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'excalidrawz-annotation-'));
  const server = http.createServer((request, response) => {
    if (request.url === '/__native-bridge.js') {
      response.setHeader('Content-Type', 'application/javascript'); response.end(bootstrap); return;
    }
    const file = path.resolve(bundle, '.' + decodeURIComponent(new URL(request.url, 'http://localhost').pathname));
    if (!file.startsWith(bundle + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) {
      response.writeHead(404); response.end(); return;
    }
    const mime = { '.html': 'text/html', '.js': 'application/javascript', '.css': 'text/css', '.json': 'application/json',
      '.woff2': 'font/woff2', '.png': 'image/png', '.svg': 'image/svg+xml' }[path.extname(file)] || 'application/octet-stream';
    response.setHeader('Content-Type', mime);
    if (path.extname(file) === '.html') {
      response.end(fs.readFileSync(file, 'utf8').replace('<head>', '<head><script src="/__native-bridge.js"></script>'));
    } else fs.createReadStream(file).pipe(response);
  });
  let child, socket;
  const pending = new Map();
  let sequence = 0;
  try {
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    child = spawn(browser, ['--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
      '--disable-background-networking', '--remote-debugging-port=0', '--window-size=1280,720',
      `--user-data-dir=${profile}`, 'about:blank'], { windowsHide: true, stdio: 'ignore' });
    const portFile = path.join(profile, 'DevToolsActivePort');
    for (let attempt = 0; !fs.existsSync(portFile) && attempt < 200; attempt++)
      await new Promise(resolve => setTimeout(resolve, 50));
    assert.ok(fs.existsSync(portFile), 'Headless Edge did not start.');
    const port = fs.readFileSync(portFile, 'utf8').split('\n')[0];
    const page = await (await fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' })).json();
    socket = new WebSocket(page.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
    const command = (method, params = {}) => new Promise((resolve, reject) => {
      const id = ++sequence;
      const timer = setTimeout(() => { pending.delete(id); reject(new Error(`Timed out: ${method}`)); }, 45000);
      pending.set(id, { resolve: value => { clearTimeout(timer); resolve(value); }, reject: error => { clearTimeout(timer); reject(error); } });
      socket.send(JSON.stringify({ id, method, params }));
    });
    socket.onmessage = event => {
      const message = JSON.parse(event.data);
      const handler = pending.get(message.id);
      if (handler) {
        pending.delete(message.id);
        message.error ? handler.reject(new Error(JSON.stringify(message.error))) : handler.resolve(message.result);
      }
    };
    const evaluate = async expression => {
      const result = await command('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
      if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description || result.exceptionDetails.text);
      return result.result.value;
    };
    await command('Page.enable');
    await command('Network.enable');
    await command('Network.setBlockedURLs', { urls: ['https://*'] });
    await command('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/index.html?screenAnnotation=1` });
    await evaluate(`(async () => {
      const deadline = Date.now() + 30000;
      while (!window.__nativeMessages?.some(message => message.event === 'canvas.ready')) {
        if (Date.now() > deadline) throw new Error('The bundled canvas did not become ready.');
        await new Promise(resolve => setTimeout(resolve, 20));
      }
    })()`);
    const result = await evaluate(`(async () => {
      const documentScene = { type: 'excalidraw', version: 2, elements: [],
        appState: { scrollX: 0, scrollY: 0, zoom: {value: 1}, viewBackgroundColor: 'transparent' }, files: {} };
      const messageId = crypto.randomUUID();
      window.__nativeReceive({ protocolVersion: 1, messageId, event: 'document.open',
        payload: { document: documentScene, fileName: 'Screen annotation', fileId: 'annotation-smoke' } });
      const deadline = Date.now() + 30000;
      let reply;
      while (!(reply = window.__nativeMessages.find(message => message.correlationId === messageId))) {
        if (Date.now() > deadline) throw new Error('The annotation document did not finish loading.');
        await new Promise(resolve => setTimeout(resolve, 20));
      }
      const api = window.excalidrawZHelper._api;
      const painted = document.querySelector('canvas.excalidraw__canvas.static');
      return { reply, elements: api.getSceneElements().map(element => ({type:element.type, locked:element.locked})),
        mediaDatabaseHeld: window.__mediaDatabaseHeld === true,
        pixel: painted ? [...painted.getContext('2d').getImageData(Math.floor(painted.width / 2), Math.floor(painted.height / 2), 1, 1).data] : null,
        pageBackgrounds: [document.documentElement, document.body, document.getElementById('root'), document.querySelector('.excalidraw')]
          .filter(Boolean).map(node=>getComputedStyle(node).backgroundColor),
        tool: api.getAppState().activeTool.type,
        visibleChrome: [...document.querySelectorAll('.App-menu_top,.App-menu__left,.App-bottom-bar,.layer-ui__wrapper__footer')]
          .filter(node => node.getBoundingClientRect().width && node.getBoundingClientRect().height).map(node => node.className) };
    })()`);
    assert.equal(result.reply.event, 'document.loaded', JSON.stringify(result));
    assert.equal(result.mediaDatabaseHeld, holdMediaDatabase);
    assert.deepEqual(result.elements, []);
    assert.equal(result.tool, 'laser');
    assert.deepEqual(result.pixel, [0, 0, 0, 0], 'The live canvas must be transparent before readiness.');
    assert.deepEqual(result.visibleChrome, []);
    assert.ok(result.pageBackgrounds.every(color=>color==='rgba(0, 0, 0, 0)'), 'Page layers must be clear too: '+JSON.stringify(result.pageBackgrounds));
    const keyboard = await evaluate(`(async () => {
      const cases = [['1','selection'],['2','rectangle'],['3','diamond'],['4','ellipse'],['5','arrow'],
        ['6','line'],['7','freedraw'],['8','text'],['9','eraser'],['0','laser'],['p','freedraw'],['v','selection'],['h','hand']];
      const states = [];
      for (const [key, tool] of cases) {
        const start = window.__nativeMessages.length;
        window.dispatchEvent(new KeyboardEvent('keydown', {key, bubbles:true, cancelable:true}));
        const actions = window.__nativeMessages.slice(start).filter(message => message.event === 'canvas.keyboardAction');
        if (actions.length !== 1 || actions[0].payload.key !== key) throw new Error('Tool key was lost or forwarded twice: ' + key);
        // The headless page has no XAML host; emulate its tool response. Native ordering has C# tests.
        window.__nativeReceive({protocolVersion:1, messageId:crypto.randomUUID(), event:'canvas.setTool', payload:{tool}});
        await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
        states.push(window.excalidrawZHelper._api.getAppState().activeTool.type);
      }
      const input = document.createElement('input'); document.body.appendChild(input); input.focus();
      const start = window.__nativeMessages.length;
      const typing = new KeyboardEvent('keydown', {key:'1', bubbles:true, cancelable:true}); input.dispatchEvent(typing);
      const interceptedTyping = typing.defaultPrevented || window.__nativeMessages.slice(start).some(message => message.event === 'canvas.keyboardAction');
      input.blur(); input.remove();
      return {states, expected:cases.map(item=>item[1]), interceptedTyping};
    })()`);
    assert.deepEqual(keyboard.states, keyboard.expected);
    assert.equal(keyboard.interceptedTyping, false);
    const selectionProperties = await evaluate(`(async () => {
      const helper=window.excalidrawZHelper, api=helper._api;
      const paint=()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));
      const last=()=>window.__nativeMessages.filter(message=>message.event==='canvas.annotationSelectionChanged').at(-1)?.payload;
      const elements=helper.createElements([{type:'rectangle',id:'hud-shape',x:400,y:300,width:100,height:80,
        strokeColor:'#1971c2',strokeWidth:2,roughness:0}],{regenerateIds:false});
      api.updateScene({elements,appState:{selectedElementIds:{'hud-shape':true}},captureUpdate:'IMMEDIATELY'});
      await paint();
      const selected=last();
      if(!selected||selected.elementIds[0]!=='hud-shape'||selected.kind!=='shape'||!selected.bounds)
        throw new Error('No selected-element HUD state: '+JSON.stringify(selected));
      const id=crypto.randomUUID();
      window.__nativeReceive({protocolVersion:1,messageId:id,event:'canvas.setAnnotationProperties',payload:{
        contextId:'annotation-smoke',selectionKey:selected.selectionKey,elementIds:selected.elementIds,
        settings:{currentItemStrokeColor:'#2f9e44',currentItemOpacity:65}}});
      await paint();
      const reply=window.__nativeMessages.find(message=>message.correlationId===id);
      if(reply?.event!=='canvas.annotationPropertiesApplied')throw new Error('Property edit failed: '+JSON.stringify(reply));
      const after=api.getSceneElements()[0];
      if(after.strokeColor!=='#2f9e44'||after.opacity!==65)throw new Error('Property edit did not reach the live scene.');
      await helper.undo(); await paint();
      const undone=api.getSceneElements()[0];
      if(!undone||undone.strokeColor!=='#1971c2'||undone.opacity!==100)throw new Error('Property edit is not undoable: '+JSON.stringify(undone));
      await helper.redo(); await paint();
      if(api.getSceneElements()[0].strokeColor!=='#2f9e44')throw new Error('Property edit cannot redo.');
      window.dispatchEvent(new PointerEvent('pointerdown',{button:0}));
      if(!last().isInteracting)throw new Error('The HUD was not hidden at the start of interaction.');
      window.dispatchEvent(new PointerEvent('pointerup',{button:0})); await paint(); await paint();
      if(last().isInteracting)throw new Error('The HUD did not return after interaction.');
      api.updateScene({appState:{selectedElementIds:{}}}); await paint();
      if(last().elementIds.length||last().bounds)throw new Error('The HUD retained a cleared selection.');
      const labelElements=helper.createElements([{type:'rectangle',id:'hud-container',x:400,y:300,width:160,height:100,
        label:{text:'Bound text',fontSize:20}}],{regenerateIds:false});
      api.updateScene({elements:labelElements,appState:{selectedElementIds:{'hud-container':true}},captureUpdate:'IMMEDIATELY'});
      await paint();
      const bound=last();
      if(bound.kind!=='shapeWithText'||bound.boundTextIds.length!==1)throw new Error('Bound text is missing from the selection context.');
      const oldTextHeight=api.getSceneElements().find(element=>element.id===bound.boundTextIds[0]).height;
      window.__nativeReceive({protocolVersion:1,messageId:crypto.randomUUID(),event:'canvas.setAnnotationProperties',payload:{
        contextId:'annotation-smoke',selectionKey:bound.selectionKey,elementIds:bound.elementIds,settings:{currentItemFontSize:36}}});
      await paint();
      const text=api.getSceneElements().find(element=>element.id===bound.boundTextIds[0]);
      if(text.fontSize!==36||api.getSceneElements().find(element=>element.id==='hud-container').fontSize!==undefined)
        throw new Error('Container font properties were not applied to bound text.');
      if(text.height<=oldTextHeight)throw new Error('Bound text dimensions were not refreshed after changing font size.');
      const arrows=helper.createElements([{type:'arrow',id:'hud-arrow',x:400,y:300,width:120,height:80,
        points:[[0,0],[120,80]],angle:0.4,endArrowhead:'arrow'}],{regenerateIds:false});
      api.updateScene({elements:arrows,appState:{selectedElementIds:{'hud-arrow':true}},captureUpdate:'IMMEDIATELY'});
      await paint();
      for(const type of ['round','elbow','sharp']) {
        const current=last(),id=crypto.randomUUID();
        window.__nativeReceive({protocolVersion:1,messageId:id,event:'canvas.setAnnotationProperties',payload:{
          contextId:'annotation-smoke',selectionKey:current.selectionKey,elementIds:current.elementIds,
          settings:{currentItemArrowType:type,currentItemEndArrowhead:null}}});
        await paint();
        const reply=window.__nativeMessages.find(message=>message.correlationId===id), arrow=api.getSceneElements().find(element=>element.id==='hud-arrow');
        if(reply?.event!=='canvas.annotationPropertiesApplied'||arrow.elbowed!==(type==='elbow')||!!arrow.roundness!==(type==='round')||arrow.endArrowhead!==null)
          throw new Error('Arrow type '+type+' failed: '+JSON.stringify({reply,arrow}));
        if(!arrow.points.every(point=>point.every(Number.isFinite)))throw new Error('Arrow conversion produced invalid geometry.');
      }
      return {kind:selected.kind,bounds:selected.bounds,undo:true,redo:true,interaction:true,boundText:true,arrowTypes:true};
    })()`);
    console.log('Selected-element properties:', JSON.stringify(selectionProperties));
    const saved = await evaluate(`(async () => {
      const helper=window.excalidrawZHelper,api=helper._api;
      const mark=helper.createElements([{type:'rectangle',id:'annotation-mark',x:100,y:100,width:80,height:60,
        strokeColor:'#e03131',backgroundColor:'#e03131',fillStyle:'solid',roughness:0}],{regenerateIds:false});
      api.updateScene({elements:mark,appState:{selectedElementIds:{'annotation-mark':true}},captureUpdate:'IMMEDIATELY'});
      const snapshotId=crypto.randomUUID();
      window.__nativeReceive({protocolVersion:1,messageId:snapshotId,event:'document.requestExport',payload:{contextId:'annotation-smoke',format:'snapshot'}});
      const snapshotDeadline=Date.now()+10000; let snapshotReply;
      while(!(snapshotReply=window.__nativeMessages.find(message=>message.correlationId===snapshotId))) {
        if(Date.now()>snapshotDeadline)throw new Error('Native save snapshot timed out.');
        await new Promise(resolve=>setTimeout(resolve,20));
      }
      if(snapshotReply.event!=='document.export')throw new Error(snapshotReply.payload.message);
      const snapshot=snapshotReply.payload.document;
      const before=JSON.stringify(api.getSceneElements());
      const camera=helper.getCamera();
      const cases=[];
      for (const color of ['#234567','#456789']) {
        const picture=document.createElement('canvas');picture.width=1280;picture.height=720;
        picture.getContext('2d').fillStyle=color;picture.getContext('2d').fillRect(0,0,1280,720);
        const fileId='export-only-background';
        const background=helper.createImage({x:0,y:0,width:1280,height:720,fileId,status:'saved',scale:[1,1],locked:true});
        const output={...snapshot,elements:[...background,...snapshot.elements],
          files:{...snapshot.files,[fileId]:{id:fileId,mimeType:'image/png',created:Date.now(),dataURL:picture.toDataURL()}},
          appState:{...snapshot.appState,width:1280,height:720,scrollX:0,scrollY:0,zoom:{value:1}}};
        const id=crypto.randomUUID();
        window.__nativeReceive({protocolVersion:1,messageId:id,event:'document.requestPreview',payload:{document:output,theme:'light',fitToElements:false}});
        const deadline=Date.now()+30000;let reply;
        while (!(reply=window.__nativeMessages.find(message=>message.correlationId===id))) {
          if(Date.now()>deadline)throw new Error('Annotation preview timed out.');
          await new Promise(resolve=>setTimeout(resolve,20));
        }
        if(reply.event!=='document.preview')throw new Error(reply.payload.message);
        const image=new Image();image.src=reply.payload.blobData.startsWith('data:')?reply.payload.blobData:'data:image/png;base64,'+reply.payload.blobData;
        await image.decode();
        const canvas=document.createElement('canvas');canvas.width=image.naturalWidth;canvas.height=image.naturalHeight;
        const context=canvas.getContext('2d');context.drawImage(image,0,0);
        const pixels=context.getImageData(0,0,canvas.width,canvas.height).data;
        let backgroundPixels=0,markPixels=0;
        const rgb=color.slice(1).match(/../g).map(value=>parseInt(value,16));
        for(let offset=0;offset<pixels.length;offset+=4) {
          if(rgb.every((value,index)=>pixels[offset+index]===value))backgroundPixels++;
          if(pixels[offset]>180&&pixels[offset+1]<80&&pixels[offset+2]<80)markPixels++;
        }
        cases.push({viewport:[canvas.width,canvas.height],backgroundPixels,markPixels});
      }
      const unchanged=JSON.stringify(api.getSceneElements())===before&&JSON.stringify(helper.getCamera())===JSON.stringify(camera);
      const id=crypto.randomUUID();
      window.__nativeReceive({protocolVersion:1,messageId:id,event:'canvas.updateScreenAnnotation',payload:{contextId:'annotation-smoke',action:'clear'}});
      const deadline=Date.now()+10000;
      while(!window.__nativeMessages.some(message=>message.correlationId===id)) {
        if(Date.now()>deadline)throw new Error('Clearing annotation timed out.');
        await new Promise(resolve=>setTimeout(resolve,20));
      }
      await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));
      if(window.__nativeMessages.filter(message=>message.event==='canvas.annotationSelectionChanged').at(-1)?.payload.elementIds.length)
        throw new Error('Clear left a stale selected-element HUD.');
      return{cases,unchanged,snapshot,remaining:api.getSceneElements().length,mediaDatabaseStillHeld:window.__mediaDatabaseHeld===true};
    })()`);
    if(process.argv.includes('--write-fixture')) {
      const directory=path.resolve(__dirname,'../.build/annotation-validation');fs.mkdirSync(directory,{recursive:true});
      fs.writeFileSync(path.join(directory,'canvas-snapshot.json'),JSON.stringify(saved.snapshot));
    }
    assert.ok(saved.unchanged,'Export must not mutate the live scene or camera.');
    for(const item of saved.cases) {
      assert.deepEqual(item.viewport,[1280,720]);
      assert.ok(item.backgroundPixels>100000&&item.markPixels>1000,'Both live and frozen exports must include their desktop and marks.');
    }
    assert.equal(saved.remaining,0);
    assert.equal(saved.mediaDatabaseStillHeld,holdMediaDatabase);
    console.log('Bundled annotation: live transparency, laser default, tool keys/text input, two background exports without scene mutation and clear verified (media cache '+(holdMediaDatabase?'held pending':'normal')+').');
  } finally {
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ id: ++sequence, method: 'Browser.close' }));
    for (const request of pending.values()) request.reject(new Error('Headless test finished.'));
    socket?.close();
    if (child && child.exitCode === null) await Promise.race([
      new Promise(resolve => child.once('exit', resolve)), new Promise(resolve => setTimeout(resolve, 3000)),
    ]);
    if (child && child.exitCode === null) child.kill();
    server.closeAllConnections();
    await new Promise(resolve => server.close(resolve));
    const parent = path.resolve(os.tmpdir());
    if (path.dirname(path.resolve(profile)) === parent && path.basename(profile).startsWith('excalidrawz-annotation-'))
      fs.rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 });
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
