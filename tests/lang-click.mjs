/**
 * 真鼠标点代码块右下角的语言标记：看输入框和候选框有没有出来、能不能改成功。
 * 用法: node tests/lang-click.mjs <md> [语言 badge 文字，默认 js]
 */
import { spawn, execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import WebSocket from 'ws';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9235;
const mdFile = process.argv[2];
const want = process.argv[3] || 'js';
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
  const b = [...document.querySelectorAll('#editor .code-lang')].find((x) => x.textContent === ${JSON.stringify(want)});
  if (!b) return null;
  b.scrollIntoView({ block: 'center' });
  const r = b.getBoundingClientRect();
  return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
})()`);
if (!box) throw new Error('找不到语言标记: ' + want);
await sleep(200);
const box2 = await evaluate(`(() => {
  const b = [...document.querySelectorAll('#editor .code-lang')].find((x) => x.textContent === ${JSON.stringify(want)});
  const r = b.getBoundingClientRect();
  return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
})()`);

await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: box2.x, y: box2.y, button: 'none', buttons: 0, pointerType: 'mouse' });
await evaluate(`(() => { const b = [...document.querySelectorAll('#editor .code-lang')].find((x) => x.textContent === ${JSON.stringify(want)}); if (b) b.dataset.mk = '1'; return 1; })()`);
await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: box2.x, y: box2.y, button: 'left', buttons: 1, clickCount: 1, pointerType: 'mouse' });
await sleep(200);
const afterDown = await evaluate(`(() => ({
  survived: !!([...document.querySelectorAll('#editor .code-lang')].find((x) => x.textContent === ${JSON.stringify(want)}) || {}).dataset?.mk,
  input: !!document.querySelector('#editor .code-lang-input'),
  pop: !!document.querySelector('#editor .code-lang-pop'),
  active: document.activeElement ? document.activeElement.className : null,
}))()`);
console.log('按下后:', afterDown);
await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: box2.x, y: box2.y, button: 'left', buttons: 0, clickCount: 1, pointerType: 'mouse' });
await sleep(350);

const opened = await evaluate(`(() => {
  const i = document.querySelector('#editor .code-lang-input');
  const pop = document.querySelector('#editor .code-lang-pop');
  const b2 = [...document.querySelectorAll('#editor .code-lang')].find((x) => x.textContent === ${JSON.stringify(want)});
  return {
    badgeSurvived: !!(b2 && b2.dataset.mk),
    activeNow: document.activeElement ? document.activeElement.className : null,
    input: !!i,
    value: i ? i.value : null,
    focused: i ? document.activeElement === i : false,
    pop: !!pop,
    popItems: pop ? pop.querySelectorAll('.code-lang-item').length : 0,
  };
})()`);

if (opened.input) {
  await send('Input.insertText', { text: 'py' });
  await sleep(250);
  const filtered = await evaluate(`[...document.querySelectorAll('#editor .code-lang-item')].map((r) => r.textContent)`);
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13 });
  await sleep(300);
  const after = await evaluate(`(() => {
    const md = window.MW.toMarkdown();
    const i = md.indexOf('\`\`\`', md.indexOf('\`\`\`') + 3);
    return { badges: [...document.querySelectorAll('#editor .code-lang')].map((x) => x.textContent), fence: md.slice(0, 40) };
  })()`);
  console.log('打开后:', opened);
  console.log('过滤 "py":', filtered);
  console.log('确认后:', after);
} else {
  console.log('打开后:', opened);
}
ws.close();
try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 已关 */ }
