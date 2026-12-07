/**
 * 真机输入流：光标放到文末段落 → 打 ``` → 回车 → 打 hello，
 * 看新建的代码块有没有把字显示出来（高亮层/编辑层各是什么）。
 * 用法: node tests/type-code.mjs <md>
 */
import { spawn, execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import WebSocket from 'ws';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9231;
const mdFile = process.argv[2];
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
for (let i = 0; i < 40; i++) {
  if (await evaluate('!!(window.MW && window.MW.view)')) break;
  await sleep(250);
}

// 光标放到最后一行的末尾
const box = await evaluate(`(() => {
  const ps = [...document.querySelectorAll('#editor p')];
  const p = ps[ps.length - 1];
  p.scrollIntoView({ block: 'center' });
  const r = p.getBoundingClientRect();
  return { x: r.right - 4, y: r.top + r.height / 2 };
})()`);
await sleep(200);
const box2 = await evaluate(`(() => {
  const ps = [...document.querySelectorAll('#editor p')];
  const p = ps[ps.length - 1];
  const r = p.getBoundingClientRect();
  return { x: r.right - 4, y: r.top + r.height / 2 };
})()`);
for (const type of ['mousePressed', 'mouseReleased']) {
  await send('Input.dispatchMouseEvent', { type, x: box2.x, y: box2.y, button: 'left', buttons: type === 'mousePressed' ? 1 : 0, clickCount: 1, pointerType: 'mouse' });
}
await sleep(200);

const key = async (k, code, vk) => {
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: k, code, windowsVirtualKeyCode: vk });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: k, code, windowsVirtualKeyCode: vk });
  await sleep(80);
};

// 先在空段落上打 ``` → 回车 → hello
await key('Enter', 'Enter', 13);
await sleep(120);
await send('Input.insertText', { text: '```' });
await sleep(150);
await key('Enter', 'Enter', 13);
await sleep(150);
await send('Input.insertText', { text: 'hello' });
await sleep(300);

const state = await evaluate(`(() => {
  const blocks = [...document.querySelectorAll('#editor .code-block')];
  const last = blocks[blocks.length - 1] || null;
  const v = window.MW.view();
  const kinds = [];
  v.state.doc.forEach((n) => kinds.push(n.type.name));
  return {
    blocks: blocks.length,
    hl: last ? last.querySelector('.code-hl').textContent : null,
    edit: last ? last.querySelector('.code-edit').textContent : null,
    hlHtml: last ? last.querySelector('.code-hl').innerHTML.slice(0, 80) : null,
    visible: last ? getComputedStyle(last.querySelector('.code-edit')).color : null,
    docKinds: kinds,
    mdTail: window.MW.toMarkdown().slice(-40),
  };
})()`);
console.log(JSON.stringify(state, null, 2));
ws.close();
try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 已关 */ }
