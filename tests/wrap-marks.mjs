/**
 * 先写内容、再回头在两端补 ** 的流程（离开段落/单元格时才补标记）。
 * 用法: node tests/wrap-marks.mjs <md> [单元格文字] [内容] [标记]
 *   node tests/wrap-marks.mjs /tmp/celltype.md x1 粗 **
 */
import { spawn, execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import WebSocket from 'ws';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9237;
const mdFile = process.argv[2];
const cellText = process.argv[3] || 'x1';
const content = process.argv[4] || '粗';
const marker = process.argv[5] || '**';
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
const key = async (k, code, vk) => {
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: k, code, windowsVirtualKeyCode: vk });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: k, code, windowsVirtualKeyCode: vk });
  await sleep(60);
};

await send('Runtime.enable');
await sleep(2200);
for (let i = 0; i < 40; i++) {
  if (await evaluate('!!(window.MW && window.MW.view)')) break;
  await sleep(250);
}

// 点进单元格末尾
const place = async (cell) => {
  const p = await evaluate(`(() => {
    const el = [...document.querySelectorAll('#editor td')].find((c) => c.textContent.trim() === ${JSON.stringify(cell)});
    if (!el) return null;
    el.scrollIntoView({ block: 'center' });
    const r = el.getBoundingClientRect();
    return { x: r.left + 6, y: r.top + r.height / 2 };
  })()`);
  if (!p) throw new Error('找不到单元格 ' + cell);
  await sleep(120);
  for (const type of ['mousePressed', 'mouseReleased']) {
    await send('Input.dispatchMouseEvent', { type, x: p.x, y: p.y, button: 'left', buttons: type === 'mousePressed' ? 1 : 0, clickCount: 1, pointerType: 'mouse' });
  }
  await sleep(150);
};

await place(cellText);
await key('End', 'End', 35);
await send('Input.insertText', { text: content });
await sleep(150);
if (process.env.ORDER === 'openlast') {
  // 先在末尾补收尾标记，再回头在开头补
  await key('End', 'End', 35);
  await send('Input.insertText', { text: marker });
  await sleep(150);
  await key('Home', 'Home', 36);
  await send('Input.insertText', { text: marker });
} else {
  await key('Home', 'Home', 36);
  await send('Input.insertText', { text: marker });
  await sleep(150);
  await key('End', 'End', 35);
  await send('Input.insertText', { text: marker });
}
await sleep(200);

const beforeLeave = await evaluate(`(() => {
  const td = [...document.querySelectorAll('#editor td')].find((c) => c.textContent.indexOf(${JSON.stringify(content)}) >= 0);
  return { html: td ? td.innerHTML : 'no td', md: window.MW.toMarkdown().split(String.fromCharCode(10)).filter((l) => l.indexOf(${JSON.stringify(content)}) >= 0)[0] };
})()`);

// 点到另一格，触发"离开这个块"
const other = cellText === 'x1' ? 'y1' : 'x1';
await place(other);
await sleep(400);

const after = await evaluate(`(() => {
  const td = [...document.querySelectorAll('#editor td')].find((c) => c.textContent.indexOf(${JSON.stringify(content)}) >= 0);
  return { html: td ? td.innerHTML : 'no td', md: window.MW.toMarkdown().split(String.fromCharCode(10)).filter((l) => l.indexOf(${JSON.stringify(content)}) >= 0)[0] };
})()`);

console.log('离开前:', beforeLeave);
console.log('离开后:', after);
ws.close();
try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 已关 */ }
