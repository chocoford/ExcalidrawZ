const assert = require("node:assert/strict");
const fs = require("node:fs/promises");
const http = require("node:http");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
const { pathToFileURL } = require("node:url");
const { chromium } = require("playwright");
const { PNG } = require("pngjs");
const { createCanvas, DOMMatrix, ImageData, Path2D } = require("@napi-rs/canvas");

Object.assign(globalThis, { DOMMatrix, ImageData, Path2D });
const root = path.resolve(__dirname, "../src/ExcalidrawZ.App/Content/Canvas");
const repo = path.resolve(__dirname, "../..");

function countColors(pixels) {
  const colors = { red: 0, blue: 0, green: 0, purple: 0, dark: 0 };
  for (let i = 0; i < pixels.length; i += 4) {
    const [r, g, b] = pixels.subarray(i, i + 3);
    if (r > 130 && r > g * 1.4 && r > b * 1.4) colors.red++;
    if (b > 130 && b > r * 1.4 && b > g * 1.15) colors.blue++;
    if (g > 100 && g > r * 1.4 && g > b * 1.4) colors.green++;
    if (r > 80 && b > 100 && r > g * 1.3 && b > g * 1.3) colors.purple++;
    if (Math.max(r, g, b) < 90) colors.dark++;
  }
  return colors;
}

async function main() {
  const inputDocument = process.argv[2] ? JSON.parse((await fs.readFile(process.argv[2], "utf8")).replace(/^\uFEFF/, "")) : null;
  const output = await fs.mkdtemp(path.join(os.tmpdir(), "excalidrawz-pdf-render-"));
  let html;
  const server = http.createServer(async (request, response) => {
    try {
      const relative = decodeURIComponent(new URL(request.url, "http://localhost").pathname).slice(1);
      if (relative === "__pdf-fixture__.html" && html) {
        response.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
        response.end(html);
        return;
      }
      const file = path.resolve(root, relative || "index.html");
      if (!file.startsWith(root + path.sep)) throw new Error("Invalid asset path.");
      const types = { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml", ".woff2": "font/woff2", ".json": "application/json" };
      const bytes = await fs.readFile(file);
      response.writeHead(200, { "Content-Type": types[path.extname(file)] || "application/octet-stream" });
      response.end(bytes);
    } catch {
      response.writeHead(404);
      response.end();
    }
  });
  await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
  const origin = `http://127.0.0.1:${server.address().port}`;
  let browser;
  try {
    browser = await chromium.launch({ channel: "msedge", headless: true });
    const page = await browser.newPage({ viewport: { width: 1024, height: 768 } });
    await page.route("**/*", route => route.request().url().startsWith(origin + "/") ? route.continue() : route.abort());
    await page.goto(origin + "/index.html");
    await page.waitForFunction(() => !!window.excalidrawZHelper?._api, null, { timeout: 30000 });

    const image = new PNG({ width: 24, height: 24 });
    for (let i = 0; i < image.data.length; i += 4) {
      image.data.set([20, 170, 70, 255], i);
    }
    const dataURL = "data:image/png;base64," + PNG.sync.write(image).toString("base64");
    const exported = await page.evaluate(async ({ dataURL, inputDocument }) => {
      const base = { angle: 0, strokeColor: "#111111", backgroundColor: "transparent", fillStyle: "solid", strokeWidth: 2,
        strokeStyle: "solid", roughness: 0, opacity: 100, groupIds: [], frameId: null, roundness: null, seed: 1,
        version: 1, versionNonce: 1, isDeleted: false, boundElements: null, updated: 1, link: null, locked: false };
      const elements = [
        { ...base, id: "red-rectangle", type: "rectangle", x: 20, y: 20, width: 140, height: 90, backgroundColor: "#e53935", strokeColor: "#b71c1c" },
        { ...base, id: "blue-ellipse", type: "ellipse", x: 210, y: 20, width: 120, height: 90, backgroundColor: "#1976d2", strokeColor: "#0d47a1" },
        { ...base, id: "pdf-text", type: "text", x: 20, y: 160, width: 350, height: 30, text: "PDF EXPORT CONTENT", originalText: "PDF EXPORT CONTENT",
          fontSize: 24, fontFamily: 2, textAlign: "left", verticalAlign: "top", containerId: null, autoResize: true, lineHeight: 1.25 },
        { ...base, id: "green-image", type: "image", x: 380, y: 20, width: 90, height: 90, fileId: "green-resource", status: "saved", scale: [1, 1] },
      ];
      const files = { "green-resource": { id: "green-resource", mimeType: "image/png", dataURL, created: 1, lastRetrieved: 1 } };
      const helper = window.excalidrawZHelper;
      const framed = [...elements.map(element => ({ ...element, frameId: "fixture-frame" })),
        { ...base, id: "fixture-frame", type: "frame", x: 0, y: 0, width: 520, height: 230, strokeColor: "#bbbbbb" }];
      const document = inputDocument || { type: "excalidraw", version: 2, source: "https://excalidrawz.com", elements: framed, files, appState: { viewBackgroundColor: "#ffffff" } };
      await helper.loadFileBuffer(new TextEncoder().encode(JSON.stringify(document)), "pdf-render-smoke", "pdf-render-smoke");
      const snapshot = await helper.getCurrentFileSnapshot();
      if (snapshot.elements.filter(element => !element.isDeleted).length !== document.elements.filter(element => !element.isDeleted).length) throw new Error("The drawing elements did not load.");
      const svg = (await helper.exportElementsToSvg(snapshot.elements, snapshot.files, false, true, false, 1, "#ffffff")).svg;
      const reference = await helper.exportElementsToBlob(snapshot.elements, snapshot.files, { withBackground: true, exportWithDarkMode: false, viewBackgroundColor: "#ffffff", exportScale: 1 });
      return { svg, png: reference.blobData };
    }, { dataURL, inputDocument });
    const reference = PNG.sync.read(Buffer.from(exported.png, "base64"));
    const referenceColors = countColors(reference.data);
    await fs.writeFile(path.join(output, "reference.png"), PNG.sync.write(reference));
    const input = path.join(output, "drawing.svg");
    const htmlPath = path.join(output, "drawing.html");
    await fs.writeFile(input, exported.svg);
    const fixture = spawnSync("dotnet", ["run", "--file", path.join(__dirname, "Build-PdfFixture.cs"), "--", input, htmlPath], { cwd: repo, encoding: "utf8" });
    assert.equal(fixture.status, 0, fixture.stdout + fixture.stderr);
    const dimensions = JSON.parse(fixture.stdout.trim().split(/\r?\n/).findLast(line => line.startsWith("{")));
    html = await fs.readFile(htmlPath, "utf8");
    const pdfjs = await import(pathToFileURL(require.resolve("pdfjs-dist/legacy/build/pdf.mjs")).href);
    const summaries = [];
    for (const width of [1, 1024]) {
      await page.setViewportSize({ width, height: width === 1 ? 1 : 768 });
      await page.goto(origin + "/__pdf-fixture__.html");
      await page.emulateMedia({ media: "print" });
      await page.evaluate(() => document.fonts.ready);
      const bounds = await page.evaluate(() => ({ svg: document.querySelector("svg.drawing").getBoundingClientRect().toJSON(), paths: document.querySelectorAll("svg path").length }));
      const pdfBytes = await page.pdf({ path: path.join(output, `drawing-${width}.pdf`), width: `${dimensions.WidthInches}in`, height: `${dimensions.HeightInches}in`,
        printBackground: true, margin: { top: 0, right: 0, bottom: 0, left: 0 }, preferCSSPageSize: false });
      const pdf = await pdfjs.getDocument({ data: new Uint8Array(pdfBytes), useSystemFonts: true }).promise;
      const first = await pdf.getPage(1);
      const text = (await first.getTextContent()).items.map(item => item.str).join(" ");
      const viewport = first.getViewport({ scale: 1.5 });
      const canvas = createCanvas(Math.ceil(viewport.width), Math.ceil(viewport.height));
      await first.render({ canvasContext: canvas.getContext("2d"), viewport }).promise;
      const pixels = canvas.getContext("2d").getImageData(0, 0, canvas.width, canvas.height).data;
      const colors = countColors(pixels);
      await fs.writeFile(path.join(output, `drawing-${width}.png`), canvas.toBuffer("image/png"));
      const pixelRatio = (canvas.width * canvas.height) / (reference.width * reference.height);
      const coverage = Object.fromEntries(Object.entries(referenceColors).filter(([, count]) => count > 500)
        .map(([name, count]) => [name, colors[name] / (count * pixelRatio)]));
      const summary = { width, pages: pdf.numPages, text, colors, coverage, bounds };
      summaries.push(summary);
      console.log(JSON.stringify(summary));
      await pdf.destroy();
    }
    console.log(`PDF render artifacts: ${output}`);
    for (const summary of summaries) {
      assert.equal(summary.pages, 1, "The entire drawing must fit on one page.");
      for (const [name, ratio] of Object.entries(summary.coverage))
        assert.ok(ratio > 0.65 && ratio < 1.5, `The PDF must preserve the drawing's ${name} content; coverage ratio was ${ratio}.`);
      if (inputDocument) {
        for (const element of inputDocument.elements.filter(element => !element.isDeleted && element.type === "text"))
          assert.ok(summary.text.includes(element.text), `The printed PDF must retain text: ${element.text}`);
      } else {
        assert.ok(summary.text.includes("PDF EXPORT CONTENT"), "The printed PDF must retain the text element.");
        assert.ok(summary.colors.red > 500, "The red rectangle must be present in the PDF.");
        assert.ok(summary.colors.blue > 500, "The blue ellipse must be present in the PDF.");
        assert.ok(summary.colors.green > 500, "The embedded image must be present in the PDF.");
      }
    }

    const tileSvg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="-100 -200 1440 1920">
      <g transform="translate(-100,-200)" font-family="Arial" font-size="28">
        <rect x="96" y="96" width="400" height="400" fill="#e53935"/><text x="100" y="550">UPPER LEFT</text>
        <rect x="816" y="96" width="400" height="400" fill="#1976d2"/><text x="820" y="550">UPPER RIGHT</text>
        <rect x="96" y="1056" width="400" height="400" fill="#15aa46"/><text x="100" y="1510">LOWER LEFT</text>
        <rect x="816" y="1056" width="400" height="400" fill="#ab47bc"/><text x="820" y="1510">LOWER RIGHT</text>
      </g></svg>`;
    const pageSetups = [
      { name: "a4-portrait", options: { Paper: "A4" }, svg: exported.svg },
      { name: "a4-landscape", options: { Paper: "A4", Orientation: "Landscape" }, svg: exported.svg },
      { name: "a3-landscape", options: { Paper: "A3", Orientation: "Landscape", MarginInches: 0.25 }, svg: exported.svg },
      { name: "letter-no-margins", options: { Paper: "Letter", MarginInches: 0 }, svg: exported.svg },
      { name: "legal-portrait", options: { Paper: "Legal" }, svg: exported.svg },
      { name: "letter-tiled", options: { Paper: "Letter", Pagination: "Tile" }, svg: tileSvg,
        expectedPages: 4, labels: ["UPPER LEFT", "UPPER RIGHT", "LOWER LEFT", "LOWER RIGHT"], colors: ["red", "blue", "green", "purple"] },
      { name: "a4-tiled", options: { Paper: "A4", Pagination: "Tile" }, svg: tileSvg,
        expectedPages: 6, labels: ["UPPER LEFT", "UPPER RIGHT", "", "LOWER LEFT", "LOWER RIGHT", ""] },
      { name: "letter-tiled-50", options: { Paper: "Letter", Pagination: "Tile", ScalePercent: 50 }, svg: tileSvg,
        expectedPages: 1, labels: ["UPPER LEFT UPPER RIGHT LOWER LEFT LOWER RIGHT"] },
    ];
    for (const setup of pageSetups) {
      const sourcePath = path.join(output, setup.name + ".svg");
      const documentPath = path.join(output, setup.name + ".html");
      await fs.writeFile(sourcePath, setup.svg);
      const built = spawnSync("dotnet", ["run", "--file", path.join(__dirname, "Build-PdfFixture.cs"), "--", sourcePath, documentPath, JSON.stringify(setup.options)],
        { cwd: repo, encoding: "utf8" });
      assert.equal(built.status, 0, built.stdout + built.stderr);
      const layout = JSON.parse(built.stdout.trim().split(/\r?\n/).findLast(line => line.startsWith("{")));
      assert.equal(layout.PageCount, setup.expectedPages || 1);
      html = await fs.readFile(documentPath, "utf8");
      await page.setViewportSize({ width: 1, height: 1 });
      await page.goto(origin + "/__pdf-fixture__.html");
      await page.emulateMedia({ media: "print" });
      await page.evaluate(() => document.fonts.ready);
      const bytes = await page.pdf({ path: path.join(output, setup.name + ".pdf"), width: `${layout.WidthInches}in`, height: `${layout.HeightInches}in`,
        printBackground: true, margin: { top: 0, right: 0, bottom: 0, left: 0 }, preferCSSPageSize: false });
      const printed = await pdfjs.getDocument({ data: new Uint8Array(bytes), useSystemFonts: true }).promise;
      assert.equal(printed.numPages, layout.PageCount, `${setup.name}: printed pages must match the layout, with no extra blank pages.`);
      const pageTexts = [];
      for (let index = 1; index <= printed.numPages; index++) {
        const printedPage = await printed.getPage(index);
        const actualWidth = printedPage.view[2] - printedPage.view[0];
        const actualHeight = printedPage.view[3] - printedPage.view[1];
        assert.ok(Math.abs(actualWidth - layout.WidthInches * 72) < 1, `${setup.name}: incorrect paper width.`);
        assert.ok(Math.abs(actualHeight - layout.HeightInches * 72) < 1, `${setup.name}: incorrect paper height.`);
        const text = (await printedPage.getTextContent()).items.map(item => item.str).join(" ").replace(/\s+/g, " ").trim();
        pageTexts.push(text);
        if (setup.labels) assert.equal(text, setup.labels[index - 1], `${setup.name}: missing or reordered page content.`);
        else if (!inputDocument) assert.ok(text.includes("PDF EXPORT CONTENT"), `${setup.name}: the framed text must survive page fitting.`);
        const viewport = printedPage.getViewport({ scale: 1 });
        const canvas = createCanvas(Math.ceil(viewport.width), Math.ceil(viewport.height));
        await printedPage.render({ canvasContext: canvas.getContext("2d"), viewport }).promise;
        const colors = countColors(canvas.getContext("2d").getImageData(0, 0, canvas.width, canvas.height).data);
        if (setup.colors) {
          assert.ok(colors[setup.colors[index - 1]] > 5000, `${setup.name}: missing colored content on tile ${index}.`);
          for (const color of setup.colors.filter(color => color !== setup.colors[index - 1]))
            assert.equal(colors[color], 0, `${setup.name}: another tile's ${color} content leaked onto tile ${index}.`);
          const pixels = canvas.getContext("2d").getImageData(0, 0, canvas.width, canvas.height).data;
          const inset = Math.floor(0.5 * 72) - 1;
          for (let y = 0; y < canvas.height; y++) for (let x = 0; x < canvas.width; x++) {
            if (x >= inset && x < canvas.width - inset && y >= inset && y < canvas.height - inset) continue;
            const offset = (y * canvas.width + x) * 4;
            assert.ok(pixels[offset] > 250 && pixels[offset + 1] > 250 && pixels[offset + 2] > 250,
              `${setup.name}: drawing content entered the paper margin.`);
          }
        }
        await fs.writeFile(path.join(output, `${setup.name}-${index}.png`), canvas.toBuffer("image/png"));
      }
      console.log(JSON.stringify({ setup: setup.name, pages: printed.numPages, width: layout.WidthInches, height: layout.HeightInches, text: pageTexts }));
      await printed.destroy();
    }
  } finally {
    await browser?.close();
    server.closeAllConnections();
    await new Promise(resolve => server.close(resolve));
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
