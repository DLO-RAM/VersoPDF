// F28: blacking out. Injected by the host the first time it is asked for, never at startup. The user drags over what must go: the marks are only
// shown, the document is not changed. Then the host asks for the picture of each page to redact, the marked areas painted black in its pixels, and
// has the page read the copy it wrote (redactCheck). Displays no text.
(() => {
  "use strict";
  if (window.versoRedactLoaded) return;
  window.versoRedactLoaded = true;
  const webview = window.chrome.webview;
  const post = msg => webview.postMessage({ v: 1, ...msg });
  const app = window.PDFViewerApplication;
  const lib = globalThis.pdfjsLib;

  const MinSize = 4; // CSS pixels: less is a click
  // Page number -> [{x0, y0, x1, y1}], in the page's own coordinates (points): the same place at any zoom or rotation.
  const marks = new Map();
  const order = []; // the marks as they were made, for Ctrl+Z
  let on = false, locked = false, label = "", drag = null, picture = null;

  const sheet = new CSSStyleSheet();
  sheet.replaceSync(`
    .versoMarks{position:absolute;inset:0;z-index:30;pointer-events:none}
    .versoMark{position:absolute;box-sizing:border-box;border:2px solid #e5484d;background:rgb(0 0 0/.35);forced-color-adjust:none}
    .versoMark button{position:absolute;top:-11px;right:-11px;width:20px;height:20px;padding:0;border:1px solid #fff;border-radius:50%;cursor:pointer;pointer-events:auto;
      background:#e5484d linear-gradient(#fff,#fff) center/10px 2px no-repeat}
    html[data-verso-redact] #viewer .page,html[data-verso-redact] #viewer .page *{cursor:crosshair!important}
    html[data-verso-redact] #viewer .versoMark button{cursor:pointer!important}
    html[data-verso-redact] #editorModeButtons{opacity:.6;pointer-events:none}
    html[data-verso-redact] :is(#printButton,#secondaryPrint){opacity:.6}
  `);
  document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];

  // ---- Marking ----

  const pageViewOf = element => {
    const div = element instanceof Element ? element.closest("#viewer .page") : null;
    const number = Number(div?.dataset.pageNumber);
    return number >= 1 ? app.pdfViewer.getPageView(number - 1) : null;
  };

  const boxOf = (viewport, { x0, y0, x1, y1 }) => {
    const [a, b] = viewport.convertToViewportPoint(x0, y0), [c, d] = viewport.convertToViewportPoint(x1, y1);
    return [Math.min(a, c), Math.min(b, d), Math.max(a, c), Math.max(b, d)];
  };

  // The marks of a page, over it; pdf.js removes them each time it draws the page again.
  function show(number) {
    const view = app.pdfViewer.getPageView(number - 1);
    if (!view?.div) return;
    view.div.querySelector(":scope > .versoMarks")?.remove();
    const list = [...(marks.get(number) ?? []), ...(drag?.number === number && drag.mark ? [drag.mark] : [])];
    if (!list.length) return;
    const layer = document.createElement("div");
    layer.className = "versoMarks";
    const { width, height } = view.viewport;
    for (const mark of list) {
      const [x0, y0, x1, y1] = boxOf(view.viewport, mark);
      const box = document.createElement("div");
      box.className = "versoMark";
      Object.assign(box.style, { left: `${(x0 / width) * 100}%`, top: `${(y0 / height) * 100}%`, width: `${((x1 - x0) / width) * 100}%`, height: `${((y1 - y0) / height) * 100}%` });
      if (on && !locked && mark !== drag?.mark) {
        const remove = document.createElement("button");
        remove.type = "button";
        remove.title = label;
        remove.setAttribute("aria-label", label);
        remove.addEventListener("click", () => forget(number, mark));
        box.append(remove);
      }
      layer.append(box);
    }
    view.div.append(layer);
  }
  const showAll = () => {
    for (let number = 1; number <= app.pagesCount; number++) show(number);
  };

  const changed = number => {
    show(number);
    post({ type: "redactMarks", page: number, count: marks.get(number)?.length ?? 0 });
  };

  function forget(number, mark) {
    if (locked) return;
    const left = (marks.get(number) ?? []).filter(m => m !== mark);
    if (left.length) marks.set(number, left);
    else marks.delete(number);
    const at = order.findIndex(o => o.mark === mark);
    if (at >= 0) order.splice(at, 1);
    changed(number);
  }

  // The pointer within the page, in the page's own coordinates.
  function place(e, view) {
    const { div, viewport } = view;
    const { left, top } = div.getBoundingClientRect();
    const x = Math.min(Math.max((e.clientX - left - div.clientLeft) / div.clientWidth, 0), 1) * viewport.width;
    const y = Math.min(Math.max((e.clientY - top - div.clientTop) / div.clientHeight, 0), 1) * viewport.height;
    return view.viewport.convertToPdfPoint(x, y);
  }

  function endDrag(keep) {
    const { number, mark, e0, e1 } = drag;
    drag = null;
    if (keep && mark && Math.abs(e1.clientX - e0.clientX) >= MinSize && Math.abs(e1.clientY - e0.clientY) >= MinSize) {
      marks.set(number, [...(marks.get(number) ?? []), mark]);
      order.push({ number, mark });
      changed(number);
    } else show(number);
  }

  const onButton = e => e.target instanceof Element && e.target.closest(".versoMark button");
  // Before pdf.js and the page's links: in this mode, the page is only marked.
  const stop = e => {
    e.preventDefault();
    e.stopImmediatePropagation();
  };
  window.addEventListener("pointerdown", e => {
    if (!on || e.button !== 0 || onButton(e)) return;
    const view = pageViewOf(e.target);
    if (!view) return;
    stop(e);
    if (locked) return;
    const [x0, y0] = place(e, view);
    drag = { number: view.id, view, pointer: e.pointerId, e0: e, e1: e, x0, y0, mark: null };
    window.focus();
  }, true);
  window.addEventListener("pointermove", e => {
    if (!drag || e.pointerId !== drag.pointer) return;
    stop(e);
    const [x1, y1] = place(e, drag.view);
    const { x0, y0 } = drag;
    drag.e1 = e;
    drag.mark = { x0: Math.min(x0, x1), y0: Math.min(y0, y1), x1: Math.max(x0, x1), y1: Math.max(y0, y1) };
    show(drag.number);
  }, true);
  window.addEventListener("pointerup", e => {
    if (!drag || e.pointerId !== drag.pointer) return;
    stop(e);
    endDrag(true);
  }, true);
  window.addEventListener("pointercancel", () => drag && endDrag(false), true);
  for (const type of ["mousedown", "mouseup", "click", "dblclick", "dragstart"]) {
    window.addEventListener(type, e => {
      if (on && (e.button ?? 0) === 0 && !onButton(e) && pageViewOf(e.target)) stop(e);
    }, true);
  }
  // A print would show what is marked, not blacked out. pdf.js prints through this function, from its buttons and from Ctrl+P.
  const print = window.print;
  window.print = () => {
    if (on) post({ type: "redactPrint" });
    else print.call(window);
  };
  window.addEventListener("keydown", e => {
    if (!on) return;
    if (e.key === "Escape" && drag) {
      stop(e);
      endDrag(false);
    } else if (e.ctrlKey && !e.shiftKey && !e.altKey && e.key.toLowerCase() === "z" && !locked && order.length) {
      stop(e);
      const last = order.at(-1);
      forget(last.number, last.mark);
    }
  }, true);
  app.eventBus.on("pagerendered", e => show(e.pageNumber));
  for (const name of ["scalechanging", "rotationchanging"]) app.eventBus.on(name, () => requestAnimationFrame(showAll));

  function setMode(m) {
    if (!m.on && drag) endDrag(false);
    on = m.on;
    label = m.label;
    document.documentElement.toggleAttribute("data-verso-redact", on);
    if (on) {
      getSelection()?.removeAllRanges();
      app.eventBus.dispatch("switchannotationeditormode", { source: window, mode: lib.AnnotationEditorType.NONE });
    } else {
      marks.clear();
      order.length = 0;
    }
    showAll();
  }

  // ---- The picture of a page ----

  const open = url => lib.getDocument({ ...window.PDFViewerApplicationOptions.getAll(4 /* OptionKind.API */), url });
  // The document as the host has it, which the copy is made from. The one on the screen is what was opened: a comment or a field saved since is not in it.
  let source = null;
  const saved = () => (source ??= open(new URLSearchParams(location.search).get("file"))).promise;

  // The layers shown on the screen. The saved document may number them otherwise: the same ones, in the same order.
  async function layersOf(doc) {
    const layers = await doc.getOptionalContentConfig({ intent: "print" });
    const own = [...await doc.getOptionalContentConfig({ intent: "display" })], screen = [...await app.pdfViewer.optionalContentConfigPromise];
    const same = own.length === screen.length && own.every(([, layer], i) => layer.name === screen[i][1].name);
    own.forEach(([id, layer], i) => layers.setVisibility(id, (same ? screen[i][1] : layer).visible, false));
    return layers;
  }

  // The comments and fields shown on the screen, each with what it shows.
  async function showAnnotations(doc, page) {
    const [all, shown] = await Promise.all(["any", "display"].map(intent => page.getAnnotations({ intent })));
    const seen = new Set(shown.filter(a => !(a.annotationFlags & 2 /* hidden */)).map(a => a.id));
    for (const a of all) {
      const value = !a.hasAppearance && a.fieldValue ? { value: a.fieldValue } : {}; // a field without a drawing of its own
      doc.annotationStorage.setValue(a.id, { ...value, noPrint: !seen.has(a.id) });
    }
  }

  // As on the screen, where the user marked it: a page may hold other things for the printer. The intent is "print" all the same: no other one draws
  // in a hidden tab. In the pixels, the marked areas are black: what was there is not in them any more.
  async function draw(doc, page, scale, areas) {
    const layers = await layersOf(doc);
    await showAnnotations(doc, page);
    const viewport = page.getViewport({ scale });
    const canvas = document.createElement("canvas");
    canvas.width = Math.max(1, Math.floor(viewport.width));
    canvas.height = Math.max(1, Math.floor(viewport.height));
    const context = canvas.getContext("2d", { willReadFrequently: true });
    await page.render({
      canvas,
      canvasContext: context,
      viewport,
      background: "#ffffff",
      intent: "print",
      annotationMode: lib.AnnotationMode.ENABLE_STORAGE,
      printAnnotationStorage: doc.annotationStorage.print,
      optionalContentConfigPromise: Promise.resolve(layers),
    }).promise;
    for (const area of areas) {
      const [x0, y0, x1, y1] = boxOf(viewport, area);
      // Whole pixels, outwards: none is left half covered. Pixels are replaced, not drawn over: no clip or transparency left by the page counts.
      const black = new ImageData(Math.max(1, Math.ceil(x1) - Math.floor(x0)), Math.max(1, Math.ceil(y1) - Math.floor(y0)));
      new Uint32Array(black.data.buffer).fill(0xff000000);
      context.putImageData(black, Math.floor(x0), Math.floor(y0));
    }
    return { canvas, context };
  }

  // 300 dpi within the host's limits. Text and drawings are kept exactly; a page of photographs or scans, which would be ten times larger, as a JPEG.
  async function pageRequested(m) {
    const mine = (picture = { id: m.requestId, bytes: null });
    const answer = message => {
      if (picture === mine) post({ requestId: m.requestId, ...message });
    };
    let canvas = null;
    try {
      const doc = await saved();
      const page = await doc.getPage(m.page);
      const unit = page.getViewport({ scale: 1 });
      const scale = Math.min(300 / 72, m.maxSide / Math.max(unit.width, unit.height), Math.sqrt(m.maxPixels / (unit.width * unit.height)));
      const drawn = await draw(doc, page, scale, marks.get(m.page) ?? []);
      canvas = drawn.canvas;
      const { width, height } = canvas;
      let grey = true, steps = 0;
      // Some rows at a time, read twice rather than kept: an A4 page is 35 MB.
      const rows = function* () {
        for (let y = 0; y < height; y += 64) yield drawn.context.getImageData(0, y, width, Math.min(64, height - y)).data;
      };
      for (const data of rows()) {
        for (let i = 0; i < data.length; i += 4) {
          if (grey && (data[i] !== data[i + 1] || data[i] !== data[i + 2])) grey = false;
          if (i >= 4 && (data[i] !== data[i - 4] || data[i + 1] !== data[i - 3] || data[i + 2] !== data[i - 2])) steps++;
        }
      }
      page.cleanup(); // a long document would otherwise stay decoded in memory, page after page
      const jpeg = steps > 0.3 * width * height;
      if (jpeg) {
        const blob = await new Promise(resolve => canvas.toBlob(resolve, "image/jpeg", 0.92));
        mine.bytes = new Uint8Array(await blob.arrayBuffer());
      } else {
        const colours = grey ? 1 : 3;
        mine.bytes = new Uint8Array(width * height * colours);
        let to = 0;
        for (const data of rows()) {
          for (let i = 0; i < data.length; i += 4) {
            mine.bytes[to++] = data[i];
            if (grey) continue;
            mine.bytes[to++] = data[i + 1];
            mine.bytes[to++] = data[i + 2];
          }
        }
      }
      // Millionths of a pixel a point: what the size of the page was.
      answer({ type: "redactPageReady", width, height, scale: Math.round(scale * 1e6), format: jpeg ? "jpeg" : grey ? "grey" : "rgb", size: mine.bytes.length });
    } catch {
      answer({ type: "redactPageFailed" });
    } finally {
      if (canvas) canvas.width = canvas.height = 0;
    }
  }

  // ---- The copy, read by pdf.js before it is saved ----

  // Words only, in one spelling: line ends, spaces and punctuation differ from one place to another.
  const Between = "\u2042"; // between two texts, so that no words are found across them
  const words = text => ` ${text.normalize("NFKC").toLowerCase().replace(/[^\p{L}\p{N}\u2042]+/gu, " ").trim()} `;

  // The words of a page, each with its middle, the direction and the size of its text.
  async function* wordsOf(page) {
    for (const item of (await page.getTextContent()).items) {
      if (!item.str) continue;
      const [a, b, c, d, e, f] = item.transform;
      const along = Math.hypot(a, b) || 1, size = Math.hypot(c, d) || along;
      const [ux, uy] = [a / along, b / along];
      for (const word of item.str.matchAll(/\S+/g)) {
        const middle = ((word.index + word[0].length / 2) / item.str.length) * item.width;
        yield { text: word[0], x: e + ux * middle - uy * size * 0.3, y: f + uy * middle + ux * size * 0.3, ux, uy, size };
      }
    }
  }
  const within = ({ x, y }, area) => x >= area.x0 && x <= area.x1 && y >= area.y0 && y <= area.y1;

  // What each marked area hid, line by line.
  async function hidden() {
    const found = new Set();
    for (const [number, areas] of marks) {
      const page = await (await saved()).getPage(number);
      for (const area of areas) {
        let line = "", last = null;
        const flush = () => {
          const text = words(line);
          if (text.replaceAll(" ", "").length >= 4) found.add(text);
          line = "";
        };
        for await (const word of wordsOf(page)) {
          if (!within(word, area)) continue;
          // Another line: too far across the direction of the text.
          if (last && Math.abs((word.x - last.x) * -word.uy + (word.y - last.y) * word.ux) > word.size * 0.5) flush();
          line += ` ${word.text}`;
          last = word;
        }
        flush();
      }
    }
    return [...found];
  }

  // What a page turned into a picture still shows: its text without the words blacked out.
  async function left(page, areas) {
    const text = [];
    for await (const word of wordsOf(page)) text.push(areas.some(area => within(word, area)) ? Between : word.text);
    return text.join(" ");
  }

  const texts = annotation => [annotation.contentsObj?.str, annotation.titleObj?.str, annotation.richText?.str, annotation.fieldValue, annotation.defaultFieldValue,
    annotation.fieldName, annotation.alternativeText, annotation.url, annotation.unsafeUrl].flat().filter(t => typeof t === "string");

  async function checkRequested(m) {
    const mine = (picture = { id: m.requestId });
    const answer = message => {
      if (picture === mine) post({ requestId: m.requestId, ...message });
    };
    const pages = new Set(m.pages);
    let ok = false, inName = false, task = null;
    try {
      const secrets = await hidden();
      inName = secrets.some(s => words(m.name).includes(s));
      task = open(m.url);
      const copy = await task.promise, before = await saved();
      ok = copy.numPages === before.numPages;
      for (let number = 1; ok && number <= copy.numPages; number++) {
        const page = await copy.getPage(number);
        const { items } = await page.getTextContent();
        const annotations = await page.getAnnotations();
        let says = "";
        if (pages.has(number)) {
          const original = await before.getPage(number), areas = marks.get(number) ?? [];
          ok = items.length === 0 && annotations.length === 0 && await black(copy, page, original, areas);
          if (secrets.length) says = words(await left(original, areas));
          original.cleanup();
        } else if (secrets.length) says = words([items.map(i => i.str + (i.hasEOL ? " " : "")).join(""), ...annotations.flatMap(texts)].join(` ${Between} `));
        if (secrets.some(s => says.includes(s))) answer({ type: "redactFound", page: number });
        page.cleanup();
      }
    } catch {
      ok = false;
    } finally {
      task?.destroy();
    }
    answer({ type: "redactChecked", ok, inName });
  }

  // The marked areas are black in the copy itself, which is as large as the page was.
  async function black(copy, page, original, areas) {
    const before = original.getViewport({ scale: 1 });
    const after = page.getViewport({ scale: 1 });
    if (Math.abs(before.width - after.width) > 1 || Math.abs(before.height - after.height) > 1) return false;
    if (!areas.length) return true;
    const { canvas, context } = await draw(copy, page, 1, []);
    try {
      for (const area of areas) {
        const [x0, y0, x1, y1] = boxOf(before, area);
        // The pixels wholly inside.
        const left = Math.max(0, Math.ceil(x0) + 1), top = Math.max(0, Math.ceil(y0) + 1);
        const width = Math.min(canvas.width, Math.floor(x1) - 1) - left, height = Math.min(canvas.height, Math.floor(y1) - 1) - top;
        if (width < 1 || height < 1) continue;
        const { data } = context.getImageData(left, top, width, height);
        for (let i = 0; i < data.length; i += 4)
          if (data[i] > 24 || data[i + 1] > 24 || data[i + 2] > 24) return false; // a JPEG is not exact
      }
      return true;
    } finally {
      canvas.width = canvas.height = 0;
    }
  }

  // ---- The host ----

  webview.addEventListener("message", e => {
    const m = e.data;
    if (!m || m.v !== 1) return;
    const request = Number.isInteger(m.requestId) && m.requestId >= 1;
    if (m.type === "redactMode" && typeof m.on === "boolean" && typeof m.label === "string") setMode(m);
    else if (m.type === "redactPage" && request && [m.page, m.maxSide, m.maxPixels].every(n => Number.isInteger(n) && n >= 1)) pageRequested(m);
    else if (m.type === "redactCheck" && request && typeof m.url === "string" && typeof m.name === "string" && Array.isArray(m.pages)) checkRequested(m);
    else if (m.type === "redactLock" && typeof m.on === "boolean") {
      locked = m.on;
      if (locked && drag) endDrag(false);
      if (!locked) picture = null;
      source?.destroy();
      source = null;
      showAll();
    }
  });
  webview.addEventListener("sharedbufferreceived", e => {
    const data = e.additionalData;
    if (data?.kind !== "redactPage") return;
    const buffer = e.getBuffer();
    const ok = picture?.bytes && data.requestId === picture.id && buffer.byteLength === picture.bytes.length;
    if (ok) new Uint8Array(buffer).set(picture.bytes);
    webview.releaseBuffer(buffer);
    picture = null;
    if (ok) post({ type: "redactPageWritten", requestId: data.requestId });
  });
})();
