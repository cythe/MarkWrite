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
      const p = (l || []).find((t) => /app\.local/.test(t.url || ''));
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
