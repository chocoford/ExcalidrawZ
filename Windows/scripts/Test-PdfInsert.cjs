const assert = require("node:assert/strict");
const fs = require("node:fs/promises");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");
const { randomUUID } = require("node:crypto");
const { spawnSync } = require("node:child_process");
const { chromium } = require("playwright");
const { PNG } = require("pngjs");
const root = path.resolve(__dirname, "../src/ExcalidrawZ.App/Content/Canvas");

function fixturePdf() {
  const objects = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [4 0 R 6 0 R 8 0 R] /Count 3 >>",
    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"];
  for (const [index, width, height, color] of [[0, 300, 400, "1 0 0"], [1, 400, 300, "0 0 1"], [2, 300, 300, "0 0.6 0"]]) {
    const content = `${color} rg 24 24 120 120 re f 0 0 0 rg BT /F1 20 Tf 24 180 Td (Page ${index + 1}) Tj ET\n`;
    objects.push(`<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${width} ${height}] /Resources << /Font << /F1 3 0 R >> >> /Contents ${5 + index * 2} 0 R >>`);
    objects.push(`<< /Length ${Buffer.byteLength(content)} >>\nstream\n${content}endstream`);
  }
  let pdf = "%PDF-1.4\n";
  const offsets = [0];
  for (let index = 0; index < objects.length; index++) { offsets.push(Buffer.byteLength(pdf)); pdf += `${index + 1} 0 obj\n${objects[index]}\nendobj\n`; }
  const xref = Buffer.byteLength(pdf);
  pdf += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n`;
  for (const offset of offsets.slice(1)) pdf += `${String(offset).padStart(10, "0")} 00000 n \n`;
  return Buffer.from(pdf + `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`);
}

async function request(page, event, payload) {
  const messageId = randomUUID();
  await page.evaluate(message => window.__receiveNative({ data: message }), { protocolVersion: 1, messageId, event, payload });
  await page.waitForFunction(id => window.__messages.some(message => message.correlationId === id), messageId);
  const response = await page.evaluate(id => window.__messages.find(message => message.correlationId === id), messageId);
  assert.notEqual(response.event, "bridge.error", response.payload.message);
  return response;
}

async function main() {
  const output = await fs.mkdtemp(path.join(os.tmpdir(), "excalidrawz-pdf-insert-"));
  const pdfPath = path.join(output, "mixed-pages.pdf"), payloadPath = path.join(output, "insert.json");
  await fs.writeFile(pdfPath, fixturePdf());
  const built = spawnSync("dotnet", ["run", "--file", path.join(__dirname, "Build-PdfInsertFixture.cs"), "--", pdfPath, payloadPath],
    { cwd: path.resolve(__dirname, "../.."), encoding: "utf8" });
  assert.equal(built.status, 0, built.stdout + built.stderr);
  const fixture = JSON.parse(await fs.readFile(payloadPath, "utf8"));
  assert.equal(fixture.totalPages, 3);
  for (let index = 0; index < 3; index++) {
    const bytes = Buffer.from(fixture.pages[index].imageData.split(",")[1], "base64");
    const image = PNG.sync.read(bytes);
    assert.equal(image.width, 800);
    assert.ok(Math.abs(image.height / image.width - fixture.pages[index].height / fixture.pages[index].width) < 0.002);
    assert.ok(image.data.some((value, offset) => offset % 4 !== 3 && value < 100), "Native PDF page images must contain content.");
    await fs.writeFile(path.join(output, `page-${index + 1}.png`), bytes);
  }
  console.log("PASS: Windows native PDF rendering preserves all three pages and their mixed paper dimensions.");
  const server = http.createServer(async (req, res) => {
    try {
      const file = path.resolve(root, decodeURIComponent(new URL(req.url, "http://localhost").pathname).slice(1) || "index.html");
      if (!file.startsWith(root + path.sep)) throw new Error("Invalid asset path.");
      const types = { ".html": "text/html", ".js": "text/javascript", ".mjs": "text/javascript", ".css": "text/css", ".woff2": "font/woff2", ".json": "application/json", ".svg": "image/svg+xml" };
      const bytes = await fs.readFile(file);
      res.writeHead(200, { "Content-Type": types[path.extname(file)] || "application/octet-stream" }); res.end(bytes);
    } catch { res.writeHead(404); res.end(); }
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  const origin = `http://127.0.0.1:${server.address().port}`;
  let browser;
  try {
    browser = await chromium.launch({ channel: "msedge", headless: true });
    const page = await browser.newPage();
    const bridge = await fs.readFile(path.resolve(__dirname, "../src/ExcalidrawZ.Canvas/Hosting/canvas-bridge.js"), "utf8");
    await page.addInitScript({ content: `window.__messages=[]; window.chrome=window.chrome||{};
      window.chrome.webview={postMessage:m=>window.__messages.push(m),addEventListener:(_,receive)=>window.__receiveNative=receive};\n${bridge}` });
    await page.route("**/*", route => route.request().url().startsWith(origin + "/") ? route.continue() : route.abort());
    await page.goto(origin + "/index.html");
    await page.waitForFunction(() => window.__messages.some(message => message.event === "canvas.ready"));
    const blank = { type: "excalidraw", version: 2, source: "https://excalidrawz.com", elements: [], files: {}, appState: { viewBackgroundColor: "#ffffff" } };
    await request(page, "document.open", { fileId: "pdf-test", fileName: "PDF test", theme: "light", document: blank });
    await page.evaluate(data => window.webkit.messageHandlers.excalidrawZ.postMessage({ event: "onDropPDF", data }),
      { fileName: "mixed-pages.pdf", fileSize: fixturePdf().length, base64Data: fixture.base64, sceneX: 25, sceneY: -40 });
    assert.equal(await page.evaluate(() => window.excalidrawZHelper._api.getSceneElements().length), 0);
    assert.ok(await page.evaluate(() => window.__messages.some(message => message.event === "canvas.pdfDropRequested")));
    await request(page, "canvas.insertContent", { contextId: "pdf-test", kind: "pdfViewer", base64: fixture.base64, totalPages: 3, position: { x: 25, y: -40 } });
    await page.waitForFunction(() => window.excalidrawZHelper._api.getSceneElements().length === 1);
    const viewer = await page.evaluate(() => { const helper=window.excalidrawZHelper; const element=helper._api.getSceneElements()[0]; return { element, resource: helper._api.getFiles()[element.fileId] }; });
    assert.equal(viewer.element.type, "pdf"); assert.equal(viewer.element.totalPages, 3);
    assert.equal(viewer.element.x, 25); assert.equal(viewer.element.y, -40);
    assert.equal(viewer.resource.dataURL, "data:application/pdf;base64," + fixture.base64);
    console.log("PASS: dropped PDF is confirmed before insertion; viewer preserves the PDF, page count and drop point.");
    for (const direction of ["vertical", "horizontal"]) {
      await request(page, "document.open", { fileId: "pdf-test", fileName: "PDF test", theme: "light", document: blank });
      await request(page, "canvas.insertContent", { contextId: "pdf-test", kind: "pdfTiles", pages: fixture.pages, direction, itemsPerLine: 2 });
      await page.waitForFunction(() => window.excalidrawZHelper._api.getSceneElements().length === 3);
      const images = await page.evaluate(() => window.excalidrawZHelper._api.getSceneElements());
      for (let index = 0; index < 3; index++) { assert.equal(images[index].type, "image"); assert.equal(images[index].width, 400); assert.equal(images[index].height, fixture.pages[index].height); }
      const [a,b,c]=images;
      if (direction === "vertical") { assert.equal(a.x,b.x); assert.ok(b.y>a.y+a.height); assert.ok(c.x>a.x+a.width); assert.equal(c.y,a.y); }
      else { assert.equal(a.y,b.y); assert.ok(b.x>a.x+a.width); assert.equal(c.x,a.x); assert.ok(c.y>=a.y+Math.max(a.height,b.height)+20); }
      console.log(`PASS: ${direction} image tiles preserve mixed page dimensions and wrap in the preview's order.`);
      await page.waitForTimeout(500);
    }
    console.log(`PDF insertion artifacts: ${output}`);
  } finally { await browser?.close(); server.closeAllConnections(); await new Promise(resolve => server.close(resolve)); }
}
main().catch(error => { console.error(error); process.exitCode=1; });
