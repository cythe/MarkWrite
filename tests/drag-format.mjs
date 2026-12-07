/**
 * 真机拖拽选词 → 宿主菜单格式化 → 看 DOM 有没有立刻变。
 * 用法: node tests/drag-format.mjs <md> [目标文字] [mark]
 *   node tests/drag-format.mjs sample/try-now.md KaTeX **
 * 会临时起一个 MarkWrite 窗口，跑完自动关。
 */
import { spawn, execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import WebSocket from 'ws';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9229;

const mdFile = process.argv[2];
const target = process.argv[3] || 'KaTeX';
const mark = process.argv[4] || '**';
if (!mdFile) {
  console.error('用法: node tests/drag-format.mjs <md> [目标文字] [mark]');
  process.exit(2);
}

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
await sleep(2500);

// 等编辑器就绪
for (let i = 0; i < 40; i++) {
  const ok = await evaluate('!!(window.MW && window.MW.view)');
  if (ok) break;
  await sleep(250);
}

const box = await evaluate(`(() => {
  const el = [...document.querySelectorAll('#editor td, #editor p')].find((x) => x.textContent.trim() === ${JSON.stringify(target)});
  if (!el) return null;
  el.scrollIntoView({ block: 'center' });
  const r = el.getBoundingClientRect();
  return { x: r.left, y: r.top + r.height / 2, w: r.width };
})()`);
if (!box) throw new Error('找不到目标: ' + target);
await sleep(200);
const box2 = await evaluate(`(() => {
  const el = [...document.querySelectorAll('#editor td, #editor p')].find((x) => x.textContent.trim() === ${JSON.stringify(target)});
  const r = el.getBoundingClientRect();
  return { x: r.left, y: r.top + r.height / 2, w: r.width };
})()`);

const x1 = box2.x + 2;
const x2 = box2.x + box2.w - 2;
const y = box2.y;
await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: x1, y, button: 'none', buttons: 0, pointerType: 'mouse' });
await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: x1, y, button: 'left', buttons: 1, clickCount: 1, pointerType: 'mouse' });
for (let i = 1; i <= 6; i++) {
  const x = x1 + ((x2 - x1) * i) / 6;
  await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, button: 'left', buttons: 1, pointerType: 'mouse' });
  await sleep(15);
}
await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: x2, y, button: 'left', buttons: 0, clickCount: 1, pointerType: 'mouse' });
await sleep(300);

const before = await evaluate(`(() => {
  const v = window.MW.view();
  return { from: v.state.selection.from, to: v.state.selection.to, text: v.state.doc.textBetween(v.state.selection.from, v.state.selection.to) };
})()`);

// 走宿主菜单那条路
await evaluate(`window.chrome.webview.dispatchEvent(new MessageEvent('message', { data: { cmd: 'format', mark: ${JSON.stringify(mark)} } })), 1`);
await sleep(300);

const after = await evaluate(`(() => {
  const v = window.MW.view();
  const cell = [...document.querySelectorAll('#editor td')].find((c) => c.textContent.indexOf(${JSON.stringify(target)}) >= 0);
  return {
    sel: v.state.doc.textBetween(v.state.selection.from, v.state.selection.to),
    html: cell ? cell.innerHTML : 'no cell',
    md: window.MW.toMarkdown().split(String.fromCharCode(10)).filter((l) => l.indexOf(${JSON.stringify(target)}) >= 0)[0],
  };
})()`);

console.log('拖拽选中的内容:', JSON.stringify(before));
console.log('格式化后 DOM  :', after.html);
console.log('格式化后 md   :', after.md);
ws.close();
try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 已关 */ }
