/** 抓页面里某段 DOM 结构和计算样式，排查渲染问题。用法: node tests/dom-probe.mjs <md> "<包含的文字>" */
import { spawn, execSync } from 'node:child_process';
import WebSocket from 'ws';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9228;
const mdFile = process.argv[2];
const needle = process.argv[3] || '';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 没在跑 */ }
await sleep(600);
const app = spawn(EXE, [mdFile], {
  env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: '--remote-debugging-port=' + PORT },
  stdio: 'ignore',
});

const page = await (async () => {
  for (let i = 0; i < 80; i++) {
    try {
      const l = await (await fetch('http://127.0.0.1:' + PORT + '/json/list')).json();
      const p = (l || []).find((t) => /mw\.localhost/.test(t.url || ''));
      if (p) return p;
    } catch { /* 还没起来 */ }
    await sleep(250);
  }
  throw new Error('no page');
})();

const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0;
const pend = new Map();
ws.on('message', (b) => {
  const m = JSON.parse(b.toString());
  if (m.id && pend.has(m.id)) {
    const p = pend.get(m.id);
    pend.delete(m.id);
    if (m.error) p.reject(new Error(JSON.stringify(m.error)));
    else p.resolve(m.result);
  }
});
const send = (method, params = {}) => new Promise((res, rej) => {
  const id = ++seq;
  pend.set(id, { resolve: res, reject: rej });
  ws.send(JSON.stringify({ id, method, params }));
});
const ev = async (expr) => {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception));
  return r.result.value;
};

await send('Runtime.enable');
for (let i = 0; i < 40; i++) {
  if (await ev('!!(window.MW && window.MW.view)')) break;
  await sleep(250);
}
await sleep(600);
if (process.env.PRE_EVAL) {
  const r = await ev(process.env.PRE_EVAL);
  console.log('PRE_EVAL →', JSON.stringify(r));
  await sleep(200);
}
if (process.env.PRE_EVAL) {
  const r = await ev(process.env.PRE_EVAL);
  console.log('PRE_EVAL →', JSON.stringify(r));
  await sleep(200);
}

const out = await ev(`(() => {
  const needle = ${JSON.stringify(needle)};
  const sel = ${JSON.stringify(process.env.PROBE_SEL || '')};
  if (sel === '__docjson') {
    const v = window.MW.view();
    const out = [];
    v.state.doc.forEach((n, off) => out.push({ t: n.type.name, off, txt: n.textContent.slice(0, 14), attrs: Object.keys(n.attrs) }));
    return out;
  }
  if (sel === '__edge2') {
    const v = window.MW.view();
    const { $head } = v.state.selection;
    const pStart = $head.start($head.depth);
    const dom = v.nodeDOM(pStart - 1);
    return {
      edges: window.MW.debugEdges2(),
      domTag: dom && dom.tagName, domClass: dom && dom.className,
      rect: dom && dom.getBoundingClientRect ? (() => { const r = dom.getBoundingClientRect(); return [Math.round(r.top), Math.round(r.height)]; })() : null,
      caret: (() => { const c = v.coordsAtPos($head.pos); return [Math.round(c.top), Math.round(c.bottom)]; })(),
      lh: dom ? getComputedStyle(dom).lineHeight : null,
      pos: $head.pos, pStart, pEnd: $head.end($head.depth),
    };
  }
  if (sel === '__edge') {
    return window.MW.debugEdge();
  }
  if (sel === '__press') {
    const v = window.MW.view();
    const key = window.__k;
    const ev = new KeyboardEvent('keydown', { key, code: key, bubbles: true, cancelable: true });
    v.dom.dispatchEvent(ev);
    const s2 = v.state.selection;
    const $f = s2.$from;
    const path = [];
    for (let d = 1; d <= $f.depth; d++) path.push($f.node(d).type.name);
    return { key, from: s2.from, path, text: $f.parent.textContent, internal: ev.defaultPrevented };
  }
  if (sel === '__quotecall') {
    const v = window.MW.view();
    const walk = document.createTreeWalker(v.dom, 4, null, false);
    let n;
    while ((n = walk.nextNode())) {
      if (n.nodeValue === '第一行') {
        const pos = v.posAtDOM(n, 0);
        const { TextSelection } = window.MW.pm;
        v.dispatch(v.state.tr.setSelection(TextSelection.create(v.state.doc, pos)));
        const ok = window.MW.debugQuoteBackspace();
        return { ok, md: window.MW.toMarkdown() };
      }
    }
    return 'nf';
  }
  if (sel === '__quotecheck') {
    const v = window.MW.view();
    const walk = document.createTreeWalker(v.dom, 4, null, false);
    let n;
    while ((n = walk.nextNode())) {
      if (n.nodeValue === '第一行') {
        const pos = v.posAtDOM(n, 0);
        const { TextSelection } = window.MW.pm;
        v.dispatch(v.state.tr.setSelection(TextSelection.create(v.state.doc, pos)));
        const sel = v.state.selection;
        const $f = sel.$from;
        let depth = -1;
        for (let d = $f.depth; d > 0; d--) if ($f.node(d).type.name === 'blockquote') { depth = d; break; }
        const para = $f.parent;
        const kids = [];
        para.forEach((c) => kids.push(c.type.name));
        return {
          empty: sel.empty, parentOffset: $f.parentOffset, parentType: para.type.name,
          depth, indexInQuote: depth > 0 ? $f.index(depth) : -1,
          children: kids, pos,
        };
      }
    }
    return 'nf';
  }
  if (sel === '__bundle') {
    return fetch('app.bundle.js').then((r) => r.text()).then((t) => ({
      hasQuoteBackspace: t.includes('quoteBackspace'),
      hasCellClick: t.includes('cellClick'),
      len: t.length,
    }));
  }
  if (sel === '__md') {
    return window.MW.toMarkdown();
  }
  if (sel === '__inside') {
    const v = window.MW.view();
    const td = [...document.querySelectorAll('#editor td')].find((c) => c.textContent === 'KaTeX');
    td.scrollIntoView({ block: 'center' });
    const r = td.getBoundingClientRect();
    const x = r.left + 10;
    const y = r.top + r.height / 2;
    const pac = v.posAtCoords({ left: x, top: y });
    const info = (pos) => {
      const $p = v.state.doc.resolve(pos);
      const path = [];
      for (let d = 1; d <= $p.depth; d++) path.push($p.node(d).type.name);
      return { pos, path, parent: $p.parent.textContent.slice(0, 10) };
    };
    return { pac, atPos: info(pac.pos), atInside: pac.inside >= 0 ? info(pac.inside) : null };
  }
  if (sel === '__mapcell') {
    const v = window.MW.view();
    const td = [...document.querySelectorAll('#editor td')].find((c) => c.textContent === 'KaTeX');
    const tn = td.querySelector('p') ? td.querySelector('p').firstChild : td.firstChild;
    const pos = v.posAtDOM(tn, Math.min(2, (tn.nodeValue || '').length));
    const $p = v.state.doc.resolve(pos);
    const path = [];
    for (let d = 1; d <= $p.depth; d++) path.push($p.node(d).type.name);
    return { nodeValue: (tn.nodeValue || '').slice(0, 10), pos, path, parent: $p.parent.textContent.slice(0, 12) };
  }
  if (sel === '__clickseq') {
    const v = window.MW.view();
    const describe = () => {
      const s2 = v.state.selection;
      const $f = s2.$from;
      const path = [];
      for (let d = 1; d <= $f.depth; d++) path.push($f.node(d).type.name);
      return { from: s2.from, path, text: $f.parent.textContent.slice(0, 12) };
    };
    const before = describe();
    const targets = [];
    const td = [...document.querySelectorAll('#editor td')].find((c) => c.textContent === 'KaTeX');
    td.scrollIntoView({ block: 'center' });
    const fire = (el, offsetY = 0) => {
      const r = el.getBoundingClientRect();
      const x = r.left + 10;
      const y = r.top + r.height / 2 + offsetY;
      for (const type of ['mousedown', 'mouseup', 'click']) {
        el.dispatchEvent(new MouseEvent(type, { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 0 }));
      }
      targets.push({ el: el.tagName, at: [Math.round(x), Math.round(y)], res: describe() });
    };
    fire(td);
    const afterCell = describe();
    const p2 = [...document.querySelectorAll('#editor p')].find((p) => p.textContent.indexOf('表格现在可以直接改') === 0);
    fire(p2);
    return { before, afterCell, targets };
  }
  if (sel === '__clickcell') {
    const v = window.MW.view();
    const td = [...document.querySelectorAll('#editor td')].find((c) => c.textContent === 'KaTeX');
    const r = td.getBoundingClientRect();
    const x = r.left + 12;
    const y = r.top + r.height / 2;
    td.scrollIntoView({ block: 'center' });
    const r2 = td.getBoundingClientRect();
    const x2 = r2.left + 12;
    const y2 = r2.top + r2.height / 2;
    const fire = (type) => {
      const ev = new MouseEvent(type, { bubbles: true, cancelable: true, clientX: x2, clientY: y2, button: 0, buttons: type === 'mousedown' ? 1 : 0 });
      td.dispatchEvent(ev);
    };
    fire('mousedown');
    fire('mouseup');
    fire('click');
    const sel = v.state.selection;
    const $f = sel.$from;
    const path = [];
    for (let d = 1; d <= $f.depth; d++) path.push($f.node(d).type.name);
    const under = document.elementFromPoint(x2, y2);
    let pac = null;
    try { pac = v.posAtCoords({ left: x2, top: y2 }); } catch (e) { pac = e.message; }
    return { cellRect: [Math.round(r2.left), Math.round(r2.top), Math.round(r2.width), Math.round(r2.height)],
      point: [Math.round(x2), Math.round(y2)],
      under: under ? under.tagName + '.' + under.className : 'null',
      posAtCoords: pac,
      path, text: $f.parent.textContent };
  }
  if (sel === '__caret') {
    const td = [...document.querySelectorAll('#editor td')].find((c) => c.textContent === 'KaTeX');
    const r = td.getBoundingClientRect();
    const x = r.left + 12;
    const y = r.top + r.height / 2;
    const cr = document.caretRangeFromPoint(x, y);
    const v = window.MW.view();
    let pos = null, inCell = false;
    try { pos = v.posAtCoords({ left: x, top: y }); } catch (e) { pos = String(e.message); }
    if (pos && pos.pos != null) {
      const $p = v.state.doc.resolve(pos.pos);
      for (let d = $p.depth; d > 0; d--) if ($p.node(d).type.name === 'table_cell' || $p.node(d).type.name === 'table_header') inCell = true;
    }
    return { point: [Math.round(x), Math.round(y)],
      caretFromPoint: cr ? cr.startContainer.nodeName + ':' + String(cr.startContainer.nodeValue || '').slice(0, 12) : 'null',
      posAtCoords: pos, inCell };
  }
  if (sel === '__heading') {
    const el = document.querySelector('#editor .caret[data-hx]');
    return el ? { tag: el.tagName, hx: el.getAttribute('data-hx'), text: el.textContent.slice(0, 12) } : 'no badge';
  }
  if (sel === '__keytab') {
    const v = window.MW.view();
    const before = v.state.selection.from;
    const ev2 = new KeyboardEvent('keydown', { key: 'Tab', code: 'Tab', keyCode: 9, which: 9, bubbles: true, cancelable: true });
    const notCancelled = v.dom.dispatchEvent(ev2);
    return { before, after: v.state.selection.from, defaultPrevented: !notCancelled };
  }
  if (sel === '__nextcell') {
    const v = window.MW.view();
    const before = v.state.selection.from;
    const ok = window.MW.nextCell(1);
    return { ok, before, after: v.state.selection.from, inTable: !!document.querySelector('#editor table') };
  }
  if (sel === '__cells') {
    return [...document.querySelectorAll('#editor td, #editor th')].map((c) => {
      const r = c.getBoundingClientRect();
      return c.tagName + ' ' + JSON.stringify(c.textContent) + ' @' + Math.round(r.left) + ',' + Math.round(r.top + window.scrollY) + ' ' + Math.round(r.width) + 'x' + Math.round(r.height);
    });
  }
  if (sel) {
    const el = document.querySelector(sel);
    if (!el) return 'selector not found: ' + sel;
    const cs = getComputedStyle(el);
    const r = el.getBoundingClientRect();
    return { tag: el.tagName, cls: el.className, rect: { left: Math.round(r.left), top: Math.round(r.top), width: Math.round(r.width), height: Math.round(r.height) },
      paddingLeft: cs.paddingLeft, margin: cs.margin,
      border: cs.borderWidth + ' ' + cs.borderStyle + ' ' + cs.borderColor,
      outline: cs.outlineWidth + ' ' + cs.outlineStyle + ' ' + cs.outlineColor + ' offset=' + cs.outlineOffset,
      focused: document.activeElement === el,
      activeEl: document.activeElement && (document.activeElement.className || document.activeElement.tagName),
      scrollX: window.scrollX, innerWidth: window.innerWidth };
  }
  const all = [...document.querySelectorAll('#editor *')];
  const hit = all.find((e) => e.children.length === 0 && e.textContent.includes(needle)) || all.find((e) => e.textContent.includes(needle));
  if (!hit) return 'not found';
  const blk = hit.closest('p, li, blockquote, h1, h2, h3, pre, div') || hit;
  const cs = getComputedStyle(blk);
  const inner = [...blk.querySelectorAll('strong, em, del, code, a, s')].map((e) => e.tagName + ':' + e.textContent);
  return {
    blockTag: blk.tagName,
    blockHTML: blk.outerHTML.slice(0, 400),
    marksInBlock: inner,
    borderLeft: cs.borderLeftWidth + ' ' + cs.borderLeftColor,
    fontFamily: cs.fontFamily,
    bodyFont: getComputedStyle(document.body).fontFamily,
    hasCss: !!getComputedStyle(document.body).getPropertyValue('--page-width').trim(),
  };
})()`);
console.log(JSON.stringify(out, null, 2));

ws.close();
app.kill();
