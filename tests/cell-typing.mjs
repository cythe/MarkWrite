/**
 * 在表格单元格里打 **粗** / *斜*，看输入规则有没有转成 mark。
 * 用法: node tests/cell-typing.mjs <md> [单元格文字] [要输入的串]
 */
import { spawn, execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import WebSocket from 'ws';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9233;
const mdFile = process.argv[2];
const cellText = process.argv[3] || 'x1';
const SEL = process.env.SEL || 'td';   // td | p
const typed = process.argv[4] || '**粗**';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function portAlive() {
  try { await fetch('http://127.0.0.1:' + PORT + '/json/version'); return true; } catch { return false; }
}
if (await portAlive()) {
  try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 没在跑 */ }
  for (let i = 0; i < 40 && (await portAlive()); i++) await sleep(250);
}
spawn(EXE, [mdFile], {
  env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: '--remote-debugging-port=' + PORT },
  stdio: 'ignore',
});

let page = null;
for (let i = 0; i < 80; i++) {
  try {
    const list = await (await fetch('http://127.0.0.1:' + PORT + '/json/list')).json();
    page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
    if (page) break;
  } catch { /* 还没起来 */ }
  await sleep(250);
}
if (!page) throw new Error('没等到编辑器页面');

const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0;
const pending = new Map();
ws.on('message', (b) => {
  const m = JSON.parse(b.toString());
  if (m.id && pending.has(m.id)) {
    const { resolve, reject } = pending.get(m.id);
    pending.delete(m.id);
    if (m.error) reject(new Error(JSON.stringify(m.error)));
    else resolve(m.result);
  }
});
const send = (method, params = {}) => new Promise((resolve, reject) => {
  const id = ++seq;
  pending.set(id, { resolve, reject });
  ws.send(JSON.stringify({ id, method, params }));
});
const evaluate = async (expr) => {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception));
  return r.result.value;
};

await send('Runtime.enable');
await sleep(2200);
for (let i = 0; i < 40; i++) {
  if (await evaluate('!!(window.MW && window.MW.view)')) break;
  await sleep(250);
}

const box = await evaluate(`(() => {
  const el = [...document.querySelectorAll('#editor ' + ${JSON.stringify(SEL)})].find((c) => c.textContent.trim() === ${JSON.stringify(cellText)});
  if (!el) return null;
  el.scrollIntoView({ block: 'center' });
  const r = el.getBoundingClientRect();
  return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
})()`);
if (!box) throw new Error('找不到单元格: ' + cellText);
await sleep(150);
const box2 = await evaluate(`(() => {
  const el = [...document.querySelectorAll('#editor ' + ${JSON.stringify(SEL)})].find((c) => c.textContent.trim() === ${JSON.stringify(cellText)});
  const r = el.getBoundingClientRect();
  return { x: r.left + ${Number(process.env.DX || 6)}, y: r.top + r.height / 2 };
})()`);
if (process.env.END) {
  await evaluate(`(() => {
    const v = window.MW.view();
    const el = [...document.querySelectorAll('#editor ' + ${JSON.stringify(SEL)})].find((c) => c.textContent.trim() === ${JSON.stringify(cellText)});
    const tn = el.querySelector('p') ? el.querySelector('p').lastChild : el.lastChild;
    const pos = v.posAtDOM(tn, (tn.nodeValue || '').length);
    const TS = window.MW.pm.TextSelection;
    v.dispatch(v.state.tr.setSelection(TS.create(v.state.doc, pos)));
    v.focus();
    return pos;
  })()`);
  await sleep(200);
} else {
  for (const type of ['mousePressed', 'mouseReleased']) {
    await send('Input.dispatchMouseEvent', { type, x: box2.x, y: box2.y, button: 'left', buttons: type === 'mousePressed' ? 1 : 0, clickCount: 1, pointerType: 'mouse' });
  }
  await sleep(200);
}
if (process.env.CHARMODE) {
  for (const ch of typed) {
    await send('Input.insertText', { text: ch });
    await sleep(40);
  }
} else {
  await send('Input.insertText', { text: typed });
}
await sleep(400);

const out = await evaluate(`(() => {
  const v = window.MW.view();
  const td = [...document.querySelectorAll('#editor ' + ${JSON.stringify(SEL)})].find((c) => c.textContent.indexOf(${JSON.stringify(cellText)}) >= 0);
  return {
    html: td ? td.innerHTML : 'no td',
    md: window.MW.toMarkdown().split(String.fromCharCode(10)).filter((l) => l.indexOf(${JSON.stringify(cellText)}) >= 0)[0],
  };
})()`);
console.log('输入:', JSON.stringify(typed));
console.log('DOM :', out.html);
console.log('md  :', out.md);
ws.close();
try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 已关 */ }
