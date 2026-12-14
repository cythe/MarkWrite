import fs from 'node:fs';
import WebSocket from 'ws';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const list = await (await fetch('http://127.0.0.1:9241/json/list')).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0; const pending = new Map();
ws.on('message', (b) => { const m = JSON.parse(b.toString()); if (m.id && pending.has(m.id)) { const p = pending.get(m.id); pending.delete(m.id); m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result); } });
const send = (method, params = {}) => new Promise((resolve, reject) => { const id = ++seq; pending.set(id, { resolve, reject }); ws.send(JSON.stringify({ id, method, params })); });
const ev = async (expr) => { const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true }); if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception)); return r.result.value; };
// 临时把表格拉宽，看对齐是否有视觉差别（只改 style，不动文档）
await ev(`(() => { const t = document.querySelector('#editor table'); if (t) { t.style.width = '100%'; } return !!t; })()`);
await sleep(200);
const out = await ev(`(() => {
  const cells = [...document.querySelectorAll('#editor td, #editor th')].slice(0, 3).map(td => {
    const p = td.querySelector('p'); const pr = p.getBoundingClientRect(); const tr = td.getBoundingClientRect();
    return { text: td.textContent, align: getComputedStyle(td).textAlign, leftGap: Math.round(pr.left - tr.left), rightGap: Math.round(tr.right - pr.right) };
  });
  return cells;
})()`);
console.log(JSON.stringify(out, null, 1));
const shot = await send('Page.captureScreenshot', { format: 'png' });
fs.writeFileSync(`${process.env.TEMP || '/tmp'}/n-align2.png`, Buffer.from(shot.data, 'base64'));
ws.close();
