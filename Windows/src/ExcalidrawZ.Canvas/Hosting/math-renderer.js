(() => {
  "use strict";
  const runtimes = new Map();
  const load = (name) => {
    if (!runtimes.has(name)) runtimes.set(name, new Promise((resolve, reject) => {
      const script = document.createElement("script");
      script.src = `/native/${name}`;
      script.onload = resolve;
      script.onerror = () => { script.remove(); runtimes.delete(name); reject(new Error("The bundled math renderer could not be loaded.")); };
      document.head.append(script);
    }));
    return runtimes.get(name);
  };
  const color = value => typeof value === "string" && /^#[\da-f]{6}$/i.test(value);
  const source = value => typeof value === "string" && value.trim() && value.length <= 100000;
  const normalize = input => {
    let value = input.trim();
    const equals = value.indexOf("=");
    if (equals >= 0 && (value.slice(0, equals).trim() === "y" || value.slice(0, equals).trim().endsWith("(x)"))) value = value.slice(equals + 1).trim();
    for (const [from, to] of [["\\left", ""], ["\\right", ""], ["\\sin", "sin"], ["\\cos", "cos"], ["\\tan", "tan"],
      ["\\log", "log"], ["\\ln", "log"], ["\\exp", "exp"], ["\\sqrt", "sqrt"], ["\\pi", "PI"], ["\\cdot", "*"], ["\\times", "*"], ["\\div", "/"]]) value = value.split(from).join(to);
    return value.replace(/\^\{([^{}]+)\}/g, "^($1)").replace(/sqrt\{([^{}]+)\}/g, "sqrt($1)")
      .replace(/(\d|\))\s*x\b/g, "$1*x").replace(/(\d|\))\s*(PI)\b/g, "$1*$2").replace(/(\d|\)|x)\s*\(/g, "$1*(");
  };
  const validate = request => {
    if (request.workspace === "formula") {
      if (!source(request.source) || !color(request.color)) throw new Error("Enter a LaTeX expression and choose a valid color.");
    } else if (request.workspace === "function") {
      if (!Array.isArray(request.expressions) || request.expressions.length < 1 || request.expressions.length > 32 ||
          request.expressions.some(item => typeof item.expression !== "string" || item.expression.length > 10000 || !color(item.colorHex)) ||
          !request.expressions.some(item => item.expression.trim()) || request.expressions.map(item => item.expression).join("\n").length > 100000)
        throw new Error("Enter at least one function (up to 32 curves and 100,000 characters).");
      for (const key of ["xMin", "xMax", "yMin", "yMax"]) if (!Number.isFinite(request[key]) || Math.abs(request[key]) > 1000000) throw new Error("Axis bounds must be finite numbers between −1,000,000 and 1,000,000.");
      if (request.xMin >= request.xMax || request.yMin >= request.yMax) throw new Error("Each axis minimum must be less than its maximum.");
      if (typeof request.xLabel !== "string" || typeof request.yLabel !== "string" || request.xLabel.length > 100 || request.yLabel.length > 100 ||
          typeof request.showGrid !== "boolean" || (request.backgroundColor != null && !color(request.backgroundColor))) throw new Error("The plot labels, grid or background are invalid.");
    } else throw new Error("Choose Formula or Function.");
    if (request.previewBackground != null && !color(request.previewBackground)) throw new Error("Invalid preview background.");
  };
  const formula = async request => {
    await load("mathjax-svg-3.2.2.js");
    const latex = request.source.trim();
    const result = window.svg.SVGConverter.tex2svg([latex], false, false, false, true,
      { display: true, em: 16, ex: 8, containerWidth: 640, lineWidth: 100000, scale: 1 },
      { enableAssistiveMml: false, enableMenu: false },
      { loadPackages: ["base", "ams", "autoload", "cases", "color", "empheq", "mathtools", "newcommand", "noundefined", "require"] },
      { fontCache: "local", internalSpeechTitles: true });
    const xml = new DOMParser().parseFromString(Array.isArray(result) ? result[0] : result, "image/svg+xml");
    const error = xml.querySelector("parsererror, [data-mjx-error]");
    if (error) throw new Error(error.getAttribute("data-mjx-error") || error.textContent || "Invalid LaTeX.");
    const svg = xml.documentElement;
    if (svg.nodeName.toLowerCase() !== "svg") throw new Error("MathJax did not produce an SVG.");
    const pixels = value => {
      const match = String(value).match(/^([0-9]+(?:\.[0-9]+)?)(px|em|ex|pt)?$/i);
      return match ? Number(match[1]) * ({ em: 16, ex: 8, pt: 4 / 3 }[match[2]] ?? 1) : 0;
    };
    const width = pixels(svg.getAttribute("width")), height = pixels(svg.getAttribute("height"));
    svg.setAttribute("width", `${width}px`); svg.setAttribute("height", `${height}px`);
    svg.setAttribute("xmlns", "http://www.w3.org/2000/svg");
    svg.setAttribute("color", request.color); svg.setAttribute("fill", request.color);
    return { svg: new XMLSerializer().serializeToString(svg), width, height, latex, renderer: "mathjax" };
  };
  const plot = async request => {
    await load("function-plot-1.25.4.js");
    const target = document.createElement("div");
    target.style.cssText = "position:fixed;left:-10000px;top:0;width:520px;height:520px";
    document.body.append(target);
    try {
      const data = request.expressions.filter(item => item.expression.trim()).map(item => ({ fn: normalize(item.expression), color: item.colorHex, graphType: "polyline", sampler: "builtIn" }));
      window.functionPlot({ target, width: 520, height: 520, grid: request.showGrid, disableZoom: true,
        xAxis: { domain: [request.xMin, request.xMax], label: request.xLabel.trim() || "x" },
        yAxis: { domain: [request.yMin, request.yMax], label: request.yLabel.trim() || "y" }, data });
      const svg = target.querySelector("svg");
      if (!svg) throw new Error("The functions did not produce a plot.");
      svg.setAttribute("xmlns", "http://www.w3.org/2000/svg");
      svg.setAttribute("width", "520"); svg.setAttribute("height", "520"); svg.setAttribute("viewBox", "0 0 520 520");
      const background = request.backgroundColor;
      const rgb = background ? background.match(/[\da-f]{2}/ig).map(part => parseInt(part, 16)) : [255, 255, 255];
      const dark = rgb[0] * .299 + rgb[1] * .587 + rgb[2] * .114 < 128;
      if (background) {
        const rect = document.createElementNS("http://www.w3.org/2000/svg", "rect");
        for (const [key, value] of Object.entries({ width: "520", height: "520", fill: background })) rect.setAttribute(key, value);
        svg.prepend(rect);
      }
      for (const node of svg.querySelectorAll("text")) {
        node.setAttribute("font-family", "Segoe UI, sans-serif"); node.setAttribute("font-size", "15"); node.setAttribute("fill", dark ? "#f8f9fa" : "#212529");
      }
      for (const node of svg.querySelectorAll(".axis path, .axis line")) { node.setAttribute("stroke", dark ? "#f1f3f5" : "#343a40"); node.setAttribute("stroke-width", "1.56"); }
      for (const node of svg.querySelectorAll(".grid line, .grid path, .tick line")) { node.setAttribute("stroke", dark ? "#495057" : "#d0d7de"); node.setAttribute("stroke-width", ".94"); }
      for (const node of svg.querySelectorAll(".graph path")) { node.setAttribute("stroke-width", "2.5"); node.setAttribute("fill", "none"); }
      return { svg: new XMLSerializer().serializeToString(svg), width: 520, height: 520,
        latex: request.expressions.map(item => item.expression).join("\n"), renderer: "function-plot" };
    } finally { target.remove(); }
  };
  const validateMath = math => {
    if (!math || typeof math.svg !== "string" || math.svg.length > 2000000 || !source(math.latex) ||
        !["mathjax", "function-plot"].includes(math.renderer) || !Number.isFinite(math.width) || !Number.isFinite(math.height) ||
        math.width <= 0 || math.height <= 0 || math.width > 100000 || math.height > 100000) throw new Error("The math image is empty or too large.");
    const xml = new DOMParser().parseFromString(math.svg, "image/svg+xml");
    if (xml.documentElement.localName !== "svg" || xml.querySelector("parsererror, script, foreignObject, iframe, image") ||
        [...xml.querySelectorAll("*")].some(node => [...node.attributes].some(attr => /^on/i.test(attr.name) ||
          (/href$/i.test(attr.name) && !attr.value.startsWith("#"))))) throw new Error("The math SVG is invalid.");
  };
  const render = async request => { validate(request); const math = await (request.workspace === "formula" ? formula(request) : plot(request)); validateMath(math); return math; };
  const preview = async request => {
    const math = await render(request);
    const image = new Image();
    const url = URL.createObjectURL(new Blob([math.svg], { type: "image/svg+xml" }));
    try {
      await new Promise((resolve, reject) => { image.onload = resolve; image.onerror = () => reject(new Error("The math preview could not be decoded.")); image.src = url; });
      const scale = Math.min(2, 1600 / Math.max(math.width, math.height));
      const canvas = document.createElement("canvas");
      canvas.width = Math.max(1, Math.ceil(math.width * scale)); canvas.height = Math.max(1, Math.ceil(math.height * scale));
      const ctx = canvas.getContext("2d");
      ctx.fillStyle = request.previewBackground || "#ffffff"; ctx.fillRect(0, 0, canvas.width, canvas.height);
      if (request.dark) ctx.filter = "invert(1) hue-rotate(180deg)";
      ctx.drawImage(image, 0, 0, canvas.width, canvas.height);
      return { math, blobData: canvas.toDataURL("image/png").split(",")[1] };
    } finally { URL.revokeObjectURL(url); }
  };
  window.excalidrawZMath = { render, preview, validateMath, normalize };
})();
