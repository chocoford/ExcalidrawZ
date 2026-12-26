const assert = require("node:assert/strict");
const fs = require("node:fs/promises");
const http = require("node:http");
const path = require("node:path");
const { randomUUID } = require("node:crypto");
const { chromium } = require("playwright");
const { PNG } = require("pngjs");

const root = path.resolve(__dirname, "../src/ExcalidrawZ.App/Content/Canvas");
async function request(page, event, payload) {
  const messageId = randomUUID();
  await page.evaluate(message => window.__receiveNative({ data: message }), { protocolVersion: 1, messageId, event, payload });
  await page.waitForFunction(id => window.__messages.some(message => message.correlationId === id), messageId, { timeout: 20000 });
  return page.evaluate(id => window.__messages.find(message => message.correlationId === id), messageId);
}
async function main() {
  const server = http.createServer(async (request, response) => {
    try {
      const file = path.resolve(root, decodeURIComponent(new URL(request.url, "http://localhost").pathname).slice(1) || "index.html");
      if (!file.startsWith(root + path.sep)) throw new Error("Invalid path.");
      const bytes = await fs.readFile(file);
      response.writeHead(200, { "Content-Type": ({ ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml", ".woff2": "font/woff2" })[path.extname(file)] || "application/octet-stream" });
      response.end(bytes);
    } catch { response.writeHead(404); response.end(); }
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  let browser;
  try {
    browser = await chromium.launch({ channel: "msedge", headless: true });
    const context = await browser.newContext({ viewport: { width: 1000, height: 760 } });
    const bootstrap = await fs.readFile(path.resolve(__dirname, "../src/ExcalidrawZ.Canvas/Hosting/canvas-bridge.js"), "utf8");
    await context.addInitScript({ content: `window.__messages=[];window.__browserPickers=0;window.chrome=window.chrome||{};
      window.showOpenFilePicker=async()=>{window.__browserPickers++;throw new DOMException('No user activation','SecurityError')};
      window.chrome.webview={postMessage:message=>window.__messages.push(message),addEventListener:(_,receive)=>window.__receiveNative=receive};${bootstrap}` });
    const origin = `http://127.0.0.1:${server.address().port}`;
    await context.route("**/*", route => route.request().url().startsWith(origin + "/") ? route.continue() : route.abort());
    const page = await context.newPage();
    await page.goto(origin);
    await page.waitForFunction(() => window.__messages.some(message => message.event === "canvas.ready"));
    const document = await page.evaluate(() => ({ type: "excalidraw", version: 2, elements: window.excalidrawZHelper.createElements([
      { type: "rectangle", id: "existing", x: 20, y: 30, width: 100, height: 80, backgroundColor: "#2f9e44" },
    ], { regenerateIds: false }), appState: { viewBackgroundColor: "#ffffff" }, files: {} }));
    assert.equal((await request(page, "document.open", { fileId: "image-target", document, theme: "light" })).event, "document.loaded");
    const picture = new PNG({ width: 80, height: 40 });
    for (let i = 0; i < picture.data.length; i += 4) { picture.data[i] = 220; picture.data[i + 1] = 20; picture.data[i + 2] = 20; picture.data[i + 3] = 255; }
    const png = { fileName: "red.png", mimeType: "image/png", base64: PNG.sync.write(picture).toString("base64") };
    const svg = { fileName: "blue.svg", mimeType: "image/svg+xml", base64: Buffer.from('<svg xmlns="http://www.w3.org/2000/svg" width="120" height="60"><rect width="120" height="60" fill="#1971c2"/></svg>').toString("base64") };
    let count = 1;
    for (const images of [[png], [svg], [png, svg], [png]]) {
      const ack = await request(page, "canvas.insertContent", { contextId: "image-target", kind: "images", images });
      assert.equal(ack.event, "canvas.contentInserted", ack.payload.message);
      count += images.length;
      await page.waitForFunction(expected => window.excalidrawZHelper._api.getSceneElements().length === expected, count);
      await page.waitForFunction(expected => Object.keys(window.excalidrawZHelper._api.getAppState().selectedElementIds).length === expected, images.length);
      const state = await page.evaluate(() => ({ tool: window.excalidrawZHelper._api.getAppState().activeTool.type, pickerCount: window.__browserPickers }));
      assert.equal(state.tool, "selection"); assert.equal(state.pickerCount, 0);
      if (images.length === 2) {
        await page.evaluate(() => document.querySelector(".excalidraw-container").focus());
        await page.keyboard.press("Control+z");
        await page.waitForFunction(expected => window.excalidrawZHelper._api.getSceneElements().length === expected, count - 2, { timeout: 5000 });
        await page.keyboard.press("Control+Shift+z");
        await page.waitForFunction(expected => window.excalidrawZHelper._api.getSceneElements().length === expected, count, { timeout: 5000 });
      }
    }
    const before = await page.evaluate(() => JSON.stringify(window.excalidrawZHelper._api.getSceneElements()));
    for (const payload of [{ contextId: "stale", images: [png] }, { images: [png, { ...svg, base64: Buffer.from("not an image").toString("base64") }] }]) {
      assert.equal((await request(page, "canvas.insertContent", { contextId: "image-target", kind: "images", ...payload })).event, "bridge.error");
      assert.equal(await page.evaluate(() => JSON.stringify(window.excalidrawZHelper._api.getSceneElements())), before);
    }
    const saved = await request(page, "document.requestExport", { contextId: "image-target", format: "snapshot" });
    assert.equal(saved.event, "document.export");
    assert.ok(saved.payload.document.elements.some(item => item.id === "existing"));
    assert.equal(Object.keys(saved.payload.document.files).length, 5);
    const output = await request(page, "document.requestExport", { contextId: "image-target", format: "png", document: saved.payload.document,
      theme: "light", withBackground: true, embedScene: false, scale: 1 });
    assert.equal(output.event, "document.export", output.payload.message);
    const rendered = PNG.sync.read(Buffer.from(output.payload.blobData, "base64"));
    let red = 0, blue = 0;
    for (let i = 0; i < rendered.data.length; i += 4) { if (rendered.data[i] > 180 && rendered.data[i + 1] < 80) red++; if (rendered.data[i + 2] > 130 && rendered.data[i] < 80) blue++; }
    assert.ok(red > 100 && blue > 100, "Both raster and vector images must render on the canvas.");
    // An editable export is still inserted as a picture, never interpreted as a replacement drawing.
    const editable = await request(page, "document.requestExport", { contextId: "image-target", format: "svg", document: saved.payload.document,
      theme: "light", withBackground: true, embedScene: true, scale: 1 });
    assert.equal(editable.event, "document.export", editable.payload.message);
    const embedded = { fileName: "editable.excalidraw.svg", mimeType: "image/svg+xml", base64: Buffer.from(editable.payload.svg).toString("base64") };
    assert.equal((await request(page, "canvas.insertContent", { contextId: "image-target", kind: "images", images: [embedded] })).event, "canvas.contentInserted");
    assert.equal(await page.evaluate(() => window.excalidrawZHelper._api.getSceneElements().length), count + 1);
    assert.equal(await page.evaluate(() => window.excalidrawZHelper._api.getSceneElements().filter(item => item.id === "existing").length), 1);
    const final = await request(page, "document.requestExport", { contextId: "image-target", format: "snapshot" });
    assert.equal((await request(page, "document.open", { fileId: "reopened", document: final.payload.document, theme: "light" })).event, "document.loaded");
    assert.equal(await page.evaluate(() => window.excalidrawZHelper._api.getSceneElements().length), count + 1);
    assert.equal(await page.evaluate(() => window.__browserPickers), 0);
    console.log(JSON.stringify({ inserted: 6, browserPickers: 0, batchUndoRedo: "single step", corruptBatch: "no mutation", embeddedScene: "retained as picture", persistence: "snapshot and reopen", paintedPixels: { red, blue } }));
  } finally {
    await browser?.close(); server.closeAllConnections(); await new Promise(resolve => server.close(resolve));
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
