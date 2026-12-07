/** 打开一个 md 并截图，人眼验渲染用。用法: node tests/shot.mjs <md> [输出.png] */
import { spawn, execSync } from 'node:child_process';
import WebSocket from 'ws';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9227;
const mdFile = process.argv[2];
const outFile = process.argv[3] || path.join(ROOT, 'tests', 'shot.png');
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

await send('Page.enable');
await sleep(1200);
if (process.env.SHOT_EVAL) {
  const r = await send('Runtime.evaluate', { expression: process.env.SHOT_EVAL, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) console.log('SHOT_EVAL 出错:', JSON.stringify(r.exceptionDetails.exception));
  else console.log('SHOT_EVAL 结果:', JSON.stringify(r.result.value));
  await sleep(500);
}
if (process.env.SHOT_SCROLL) {
  await send('Runtime.evaluate', { expression: `window.scrollTo(0, ${+process.env.SHOT_SCROLL})` });
  await sleep(400);
}
const shot = await send('Page.captureScreenshot', { format: 'png' });
fs.writeFileSync(outFile, Buffer.from(shot.data, 'base64'));
console.log('saved', outFile);
ws.close();
app.kill();
