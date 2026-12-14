/** 悬停某个双链后截图，人眼验预览面板。用法: node tests/wiki-preview-shot.mjs <port> <x> <y> <out.png> */
import WebSocket from 'ws';
import fs from 'node:fs';

const port = process.argv[2] || '9241';
const x = Number(process.argv[3] || 144);
const y = Number(process.argv[4] || 141);
const out = process.argv[5] || `${process.env.TEMP || '/tmp'}/wiki-prev.png`;

const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0;
const pending = new Map();
ws.on('message', (b) => {
  const m = JSON.parse(b.toString());
  if (m.id && pending.has(m.id)) {
    const p = pending.get(m.id);
    pending.delete(m.id);
    p.resolve(m.result);
  }
});
const send = (method, params = {}) => new Promise((res) => {
  const id = ++seq;
  pending.set(id, { resolve: res });
  ws.send(JSON.stringify({ id, method, params }));
});

await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, button: 'none' });
await new Promise((r) => setTimeout(r, 900));
const shot = await send('Page.captureScreenshot', { format: 'png' });
fs.writeFileSync(out, Buffer.from(shot.data, 'base64'));
console.log(out);
process.exit(0);
