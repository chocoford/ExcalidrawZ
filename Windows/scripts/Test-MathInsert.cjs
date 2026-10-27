const assert = require("node:assert/strict");
const fs = require("node:fs/promises");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");
const { randomUUID } = require("node:crypto");
const { chromium } = require("playwright");
const { PNG } = require("pngjs");

const repository = path.resolve(__dirname, "../..");
const root = path.join(repository, "Windows/src/ExcalidrawZ.App/Content/Canvas");
const bridge = path.join(repository, "Windows/src/ExcalidrawZ.Canvas/Hosting/canvas-bridge.js");
async function serve() {
  const server = http.createServer(async (request, response) => {
    try {
      const relative = decodeURIComponent(new URL(request.url, "http://localhost").pathname).slice(1);
      let file;
      if (relative === "native/math-renderer.js") file = path.join(path.dirname(bridge), "math-renderer.js");
      else if (["native/mathjax-svg-3.2.2.js", "native/function-plot-1.25.4.js"].includes(relative)) file = path.join(repository, "ExcalidrawZ/Resources/MathRendering", path.basename(relative));
      else { file = path.resolve(root, relative || "index.html"); if (!file.startsWith(root + path.sep)) throw new Error("Invalid path."); }
      const bytes = await fs.readFile(file);
      response.writeHead(200, { "Content-Type": ({ ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml", ".woff2": "font/woff2", ".json": "application/json" })[path.extname(file)] || "application/octet-stream" });
      response.end(bytes);
    } catch { response.writeHead(404); response.end(); }
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  return { server, origin: `http://127.0.0.1:${server.address().port}` };
}
async function request(page, event, payload) {
  const messageId = randomUUID();
  await page.evaluate(message => window.__receiveNative({ data: message }), { protocolVersion: 1, messageId, event, payload });
  await page.waitForFunction(id => window.__messages.some(message => message.correlationId === id), messageId, { timeout: 45000 });
  return page.evaluate(id => window.__messages.find(message => message.correlationId === id), messageId);
}
const formula = (source, color = "#1e1e1e") => ({ workspace: "formula", source, color });
const plot = (expressions = ["y = x"]) => ({ workspace: "function", expressions: expressions.map((expression, index) => ({ expression, colorHex: ["#e03131", "#1971c2"][index % 2] })),
  xMin: -10, xMax: 10, yMin: -10, yMax: 10, xLabel: "x", yLabel: "y", showGrid: true, backgroundColor: null });

async function main() {
  const output = await fs.mkdtemp(path.join(os.tmpdir(), "excalidrawz-math-"));
  const activeServer = await serve(), previewServer = await serve();
  let browser;
  try {
    browser = await chromium.launch({ channel: "msedge", headless: true });
    const context = await browser.newContext({ viewport: { width: 1000, height: 760 } });
    await context.addInitScript({ content: `window.__messages=[]; window.chrome=window.chrome||{};
      window.chrome.webview={postMessage:message=>window.__messages.push(message),addEventListener:(_,receive)=>window.__receiveNative=receive};
      ${await fs.readFile(bridge, "utf8")}` });
    const allowed = [activeServer.origin + "/", previewServer.origin + "/"];
    await context.route("**/*", route => allowed.some(origin => route.request().url().startsWith(origin)) ? route.continue() : route.abort());
    const active = await context.newPage(), preview = await context.newPage();
    await preview.setViewportSize({ width: 1, height: 1 });
    await active.goto(activeServer.origin); await preview.goto(previewServer.origin);
    for (const page of [active, preview]) await page.waitForFunction(() => window.__messages.some(message => message.event === "canvas.ready"));
    const document = await active.evaluate(() => ({ type: "excalidraw", version: 2, elements: window.excalidrawZHelper.createElements([
      { type: "rectangle", id: "existing", x: 100, y: 100, width: 120, height: 80 },
    ], { regenerateIds: false }), files: {}, appState: { viewBackgroundColor: "#ffffff" } }));
    assert.equal((await request(active, "document.open", { fileId: "math-target", document, theme: "light" })).event, "document.loaded");
    const original = await active.evaluate(() => JSON.stringify(window.excalidrawZHelper._api.getSceneElements()));
    const previews = [];
    async function checkPreview(name, input) {
      const result = await request(preview, "canvas.requestMathPreview", input);
      assert.equal(result.event, "canvas.mathPreview", `${name}: ${result.payload.message}`);
      const { math, blobData } = result.payload;
      const bytes = Buffer.from(blobData, "base64"), image = PNG.sync.read(bytes);
      assert.ok(image.width > 1 && image.height > 1);
      let painted = 0;
      for (let i = 0; i < image.data.length; i += 4) if (image.data[i + 3] && Math.min(...image.data.subarray(i, i + 3)) < 180) painted++;
      assert.ok(painted > 20, `${name} must contain visible math.`);
      assert.ok(math.svg.startsWith("<svg"));
      await fs.writeFile(path.join(output, name + ".png"), bytes);
      await fs.writeFile(path.join(output, name + ".svg"), math.svg);
      previews.push({ name, width: image.width, height: image.height, painted });
      return math;
    }
    const colored = await checkPreview("colored-formula", formula(String.raw`x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}`, "#e03131"));
    assert.ok(colored.svg.includes('color="#e03131"'));
    const swift = await fs.readFile(path.join(repository, "ExcalidrawZ/ExcalidrawView/Toolbar/components/MathInput/MathInputLibrary.swift"), "utf8");
    const formulaSection = swift.split("static let equationTemplates")[1].split("static let functionTemplates")[0];
    for (const match of formulaSection.matchAll(/\.init\(title: "([^"]+)", category: "[^"]+", latex: ("(?:\\.|[^"\\])*")\)/g)) {
      await checkPreview("template-" + match[1].replaceAll(" ", "-"), formula(JSON.parse(match[2])));
    }
    const invalid = await request(preview, "canvas.requestMathPreview", formula(String.raw`\frac{`));
    assert.equal(invalid.event, "bridge.error");
    const functionsSection = swift.split("static let functionTemplates")[1].split("static let geometryTemplates")[0];
    for (const match of functionsSection.matchAll(/\.init\(title: "([^"]+)", category: "[^"]+", latex: ("(?:\\.|[^"\\])*")\)/g)) {
      await checkPreview("template-" + match[1].replaceAll(" ", "-"), plot([JSON.parse(match[2])]));
    }
    const chartRequest = { ...plot(["y = 2x + 1", String.raw`f(x) = \sin(x)`]), xMin: -3, xMax: 3, yMin: -2, yMax: 2, xLabel: "Time", yLabel: "Value", backgroundColor: "#ffffff" };
    const chart = await checkPreview("two-functions", chartRequest);
    assert.equal(chart.renderer, "function-plot");
    assert.ok(chart.svg.includes("Time") && chart.svg.includes("Value"));
    assert.ok(chart.svg.includes("#e03131") && chart.svg.includes("#1971c2"));
    for (const input of [{ ...plot(), xMin: 10, xMax: -10 }, plot(["y = ?"]), formula("x", "bogus")]) {
      assert.equal((await request(preview, "canvas.requestMathPreview", input)).event, "bridge.error");
    }
    await checkPreview("recovery-dark", { ...formula(String.raw`\int_a^b f(x)\,dx`), dark: true, previewBackground: "#202020" });
    assert.equal(await active.evaluate(() => JSON.stringify(window.excalidrawZHelper._api.getSceneElements())), original);
    assert.equal(await preview.evaluate(() => window.excalidrawZHelper._api.getSceneElements().length), 0);
    assert.equal(await preview.evaluate(() => window.__messages.filter(message => ["document.changed", "canvas.contentInserted"].includes(message.event)).length), 0);
    for (const math of [colored, chart]) {
      const ack = await request(active, "canvas.insertContent", { kind: "math", contextId: "math-target", math });
      assert.equal(ack.event, "canvas.contentInserted", ack.payload.message);
    }
    await active.waitForFunction(() => window.excalidrawZHelper._api.getSceneElements().filter(item => item.type === "image").length === 2);
    const inserted = await active.evaluate(() => ({ elements: window.excalidrawZHelper._api.getSceneElements(), files: window.excalidrawZHelper._api.getFiles() }));
    assert.ok(inserted.elements.some(item => item.id === "existing"));
    for (const [index, image] of inserted.elements.filter(item => item.type === "image").entries()) {
      const file = inserted.files[image.fileId];
      assert.equal(file.mimeType, "image/svg+xml");
      const svg = file.dataURL.slice(file.dataURL.indexOf(",") + 1);
      const decoded = file.dataURL.slice(0, file.dataURL.indexOf(",")).includes(";base64") ? Buffer.from(svg, "base64").toString("utf8") : decodeURIComponent(svg);
      assert.ok(decoded === [colored, chart][index].svg, "Insert the same SVG as the successful preview.");
      assert.ok(JSON.stringify(image.customData).includes([colored, chart][index].renderer), "Persist math renderer metadata.");
    }
    assert.equal((await request(active, "canvas.insertContent", { kind: "math", contextId: "different-document", math: colored })).event, "bridge.error");
    const unsafe = { ...colored, svg: '<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>' };
    assert.equal((await request(active, "canvas.insertContent", { kind: "math", contextId: "math-target", math: unsafe })).event, "bridge.error");
    const saved = await request(active, "document.requestExport", { contextId: "math-target", format: "snapshot" });
    assert.equal(saved.event, "document.export");
    assert.equal(saved.payload.document.elements.filter(item => item.type === "image").length, 2);
    assert.equal((await request(active, "document.open", { fileId: "math-reopened", document: saved.payload.document, theme: "light" })).event, "document.loaded");
    await active.waitForFunction(() => window.excalidrawZHelper._api.getSceneElements().filter(item => item.type === "image").length === 2);
    assert.deepEqual(await active.evaluate(() => window.excalidrawZHelper._api.getSceneElements().filter(item => item.type === "image").map(item => item.customData)), inserted.elements.filter(item => item.type === "image").map(item => item.customData));
    console.log(JSON.stringify({ previews, inserted: 2, persistence: "snapshot and reopen", output }, null, 2));
  } finally {
    await browser?.close();
    for (const { server } of [activeServer, previewServer]) { server.closeAllConnections(); await new Promise(resolve => server.close(resolve)); }
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
