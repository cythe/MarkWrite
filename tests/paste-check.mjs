/** 在真机上执行一次"粘贴一段列表"，把结果 doc / markdown 打出来 */
import { spawn, execSync } from 'node:child_process';
import WebSocket from 'ws';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9226;
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const PASTED = '1. 一\n    * 甲\n    * 乙\n2. 二\n';

try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch { /* 没在跑 */ }
await sleep(600);
const app = spawn(EXE, [], {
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
async function ev(expr) {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception));
  return r.result.value;
}

await send('Runtime.enable');
for (let i = 0; i < 40; i++) {
  if (await ev('!!(window.MW && window.MW.view)')) break;
  await sleep(250);
}

const expr = `(() => {
  const pasted = ${JSON.stringify(PASTED)};
  const v = window.MW.view();
  window.MW.loadText('正文一' + String.fromCharCode(10));
  const view2 = window.MW.view();
  const { TextSelection } = window.MW.pm;
  view2.dispatch(view2.state.tr.setSelection(TextSelection.atEnd(view2.state.doc)));
  const dt = new DataTransfer();
  dt.setData('text/plain', pasted);
  const target = view2.dom.querySelector('[contenteditable]') || view2.dom;
  target.dispatchEvent(new ClipboardEvent('paste', { clipboardData: dt, bubbles: true, cancelable: true }));
  return { doc: view2.state.doc.toString(), md: window.MW.toMarkdown() };
})()`;

const out = await ev(expr);
console.log('doc:', out.doc);
console.log('md :', JSON.stringify(out.md));
ws.close();
app.kill();
