import fs from 'node:fs';
import WebSocket from 'ws';
const list = await (await fetch('http://127.0.0.1:9241/json/list')).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0; const pending = new Map();
ws.on('message', (b) => { const m = JSON.parse(b.toString()); if (m.id && pending.has(m.id)) { const p = pending.get(m.id); pending.delete(m.id); m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result); } });
const send = (method, params = {}) => new Promise((resolve, reject) => { const id = ++seq; pending.set(id, { resolve, reject }); ws.send(JSON.stringify({ id, method, params })); });
const ev = async (expr) => { const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true }); if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception)); return r.result.value; };
const out = await ev(`(() => ({
  marks: [...document.querySelectorAll('#editor mark.hl')].map(m => m.textContent),
  bg: (() => { const m = document.querySelector('#editor mark.hl'); return m ? getComputedStyle(m).backgroundColor : null; })(),
  md: window.MW.toMarkdown(),
}))()`);
console.log(JSON.stringify(out, null, 1));
const shot = await send('Page.captureScreenshot', { format: 'png' });
fs.writeFileSync(`${process.env.TEMP || '/tmp'}/n-hl2.png`, Buffer.from(shot.data, 'base64'));
ws.close();
