const assert = require("node:assert/strict");
const fs = require("node:fs/promises");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");
const { randomUUID } = require("node:crypto");
const { chromium } = require("playwright");
const { PNG } = require("pngjs");

const root = path.resolve(__dirname, "../src/ExcalidrawZ.App/Content/Canvas");
const bridge = path.resolve(__dirname, "../src/ExcalidrawZ.Canvas/Hosting/canvas-bridge.js");
const flowchart = "flowchart TD\n    A[Start] --> B{Ready?}\n    B -->|Yes| C[Finish]\n    B -->|No| A";
const sequence = "sequenceDiagram\n    Alice->>Bob: Hello\n    Bob-->>Alice: Welcome";

async function serve() {
  const server = http.createServer(async (request, response) => {
    try {
      const relative = decodeURIComponent(new URL(request.url, "http://localhost").pathname).slice(1);
      const file = path.resolve(root, relative || "index.html");
      if (!file.startsWith(root + path.sep)) throw new Error("Invalid asset path.");
      const types = { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml", ".woff2": "font/woff2", ".json": "application/json" };
      const bytes = await fs.readFile(file);
      response.writeHead(200, { "Content-Type": types[path.extname(file)] || "application/octet-stream", "Cache-Control": "no-store" });
      response.end(bytes);
    } catch { response.writeHead(404); response.end(); }
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  return { server, origin: `http://127.0.0.1:${server.address().port}` };
}

async function request(page, event, payload) {
  const messageId = randomUUID();
  await page.evaluate(message => window.__receiveNative({ data: message }), { protocolVersion: 1, messageId, event, payload });
  await page.waitForFunction(id => window.__canvasMessages.some(message => message.correlationId === id), messageId, { timeout: 45000 });
  return page.evaluate(id => window.__canvasMessages.find(message => message.correlationId === id), messageId);
}

async function snapshot(page) {
  return page.evaluate(() => ({
    elements: JSON.stringify(window.excalidrawZHelper._api.getSceneElements()),
    files: JSON.stringify(window.excalidrawZHelper._api.getFiles()),
    camera: window.excalidrawZHelper.getCamera(),
    selected: window.excalidrawZHelper._api.getAppState().selectedElementIds,
  }));
}

async function main() {
  const output = await fs.mkdtemp(path.join(os.tmpdir(), "excalidrawz-mermaid-"));
  const mainServer = await serve();
  const previewServer = await serve();
  const bootstrap = await fs.readFile(bridge, "utf8");
  let browser;
  try {
    browser = await chromium.launch({ channel: "msedge", headless: true });
    const context = await browser.newContext({ viewport: { width: 1000, height: 760 } });
    await context.addInitScript({ content: `
      window.__canvasMessages = [];
      window.chrome = window.chrome || {};
      window.chrome.webview = {
        postMessage: message => window.__canvasMessages.push(message),
        addEventListener: (_, receive) => window.__receiveNative = receive,
      };
      ${bootstrap}` });
    const allowed = [mainServer.origin + "/", previewServer.origin + "/"];
    await context.route("**/*", route => allowed.some(origin => route.request().url().startsWith(origin)) ? route.continue() : route.abort());
    const active = await context.newPage();
    const preview = await context.newPage();
    await preview.setViewportSize({ width: 1, height: 1 });
    await active.goto(mainServer.origin + "/index.html");
    await preview.goto(previewServer.origin + "/index.html");
    for (const page of [active, preview])
      await page.waitForFunction(() => window.__canvasMessages.some(message => message.event === "canvas.ready"), null, { timeout: 30000 });
    const document = await active.evaluate(() => ({ type: "excalidraw", version: 2, source: "https://excalidrawz.com", elements: window.excalidrawZHelper.createElements([
      { type: "rectangle", id: "existing", x: 120, y: 80, width: 140, height: 90, backgroundColor: "#1976d2" },
    ], { regenerateIds: false }), files: {}, appState: { viewBackgroundColor: "#ffffff" } }));
    const loaded = await request(active, "document.open", { fileId: "active-drawing", fileName: "Active", document, theme: "light" });
    assert.equal(loaded.event, "document.loaded", loaded.payload.message);
    await active.waitForFunction(() => window.excalidrawZHelper._api.getSceneElements().length === 1);
    for (const page of [active, preview]) await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const original = await snapshot(active);
    const emptyPreview = await snapshot(preview);
    await preview.evaluate(() => { window.__canvasMessages.length = 0; });

    async function checkPreview(name, source) {
      const result = await request(preview, "canvas.requestMermaidPreview", { source });
      assert.equal(result.event, "canvas.mermaidPreview", result.payload.message);
      const bytes = Buffer.from(result.payload.blobData, "base64");
      const image = PNG.sync.read(bytes);
      assert.ok(image.width > 100 && image.height > 50, "Preview must have usable diagram dimensions.");
      let painted = 0;
      for (let offset = 0; offset < image.data.length; offset += 4) {
        if (image.data[offset + 3] > 0 && Math.min(image.data[offset], image.data[offset + 1], image.data[offset + 2]) < 180) painted++;
      }
      assert.ok(painted > 100, "Preview must contain visible shapes/text rather than a blank image.");
      await fs.writeFile(path.join(output, name + ".png"), bytes);
      assert.deepEqual(await snapshot(active), original, "Preview must not change the open document, resources, selection or camera.");
      assert.deepEqual(await snapshot(preview), emptyPreview, "Preview conversion must not modify even its isolated scene.");
      assert.equal(await preview.evaluate(() => window.__canvasMessages.filter(message =>
        message.event === "document.changed" || message.event === "canvas.contentInserted").length), 0);
      console.log(JSON.stringify({ preview: name, width: image.width, height: image.height, painted }));
    }

    await checkPreview("flowchart", flowchart);
    const invalid = await request(preview, "canvas.requestMermaidPreview", { source: "flowchart TD\n A[broken" });
    assert.equal(invalid.event, "bridge.error");
    assert.ok(invalid.payload.message.length > 0);
    assert.deepEqual(await snapshot(active), original);
    await checkPreview("sequence-after-error", sequence);
    const inserted = await request(active, "canvas.insertContent", { contextId: "active-drawing", kind: "mermaid", source: flowchart });
    assert.equal(inserted.event, "canvas.contentInserted", inserted.payload.message);
    await active.waitForFunction(() => window.excalidrawZHelper._api.getSceneElements().length > 1);
    await active.waitForFunction(() => {
      const api = window.excalidrawZHelper._api;
      const elements = api.getSceneElements().filter(element => element.id !== "existing");
      const state = api.getAppState();
      const minX = Math.min(...elements.map(element => element.x));
      const minY = Math.min(...elements.map(element => element.y));
      const maxX = Math.max(...elements.map(element => element.x + element.width));
      const maxY = Math.max(...elements.map(element => element.y + element.height));
      return Math.abs(((minX + maxX) / 2 + state.scrollX) * state.zoom.value - state.width / 2) < 10 &&
        Math.abs(((minY + maxY) / 2 + state.scrollY) * state.zoom.value - state.height / 2) < 10;
    }, null, { timeout: 5000 });
    const after = await snapshot(active);
    assert.ok(after.elements.includes('"existing"'), "Insertion must retain existing shapes.");
    assert.equal(after.camera.zoom, original.camera.zoom, "Center focus must preserve the current zoom, as on macOS.");
    assert.ok(await active.evaluate(() => window.__canvasMessages.some(message =>
      message.event === "document.changed" && message.payload.fileId === "active-drawing" && message.payload.contentDirty)));
    console.log(JSON.stringify({ insertion: "confirmed and centered", camera: after.camera }));
    console.log(`Mermaid preview artifacts: ${output}`);
  } finally {
    await browser?.close();
    for (const { server } of [mainServer, previewServer]) {
      server.closeAllConnections();
      await new Promise(resolve => server.close(resolve));
    }
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
