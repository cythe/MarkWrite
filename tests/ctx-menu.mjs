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

// 在正文第一段里右键
const box = await ev(`(() => { const p = document.querySelectorAll('#editor p')[0]; const r = p.getBoundingClientRect(); return { x: Math.round(r.left + 20), y: Math.round(r.top + 8) }; })()`);
for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased']) {
  await send('Input.dispatchMouseEvent', { type, x: box.x, y: box.y, button: type === 'mouseMoved' ? 'none' : 'right', buttons: type === 'mousePressed' ? 2 : 0, clickCount: 1, pointerType: 'mouse' });
  await sleep(60);
}
await sleep(400);
const menu = await ev(`(() => { const cm = document.querySelector('.cm'); if (!cm) return null; const rows = [...cm.querySelectorAll('.cm-row')].map(r => [...r.children].map(b => b.title || b.textContent)); return { rows, items: [...cm.querySelectorAll('.cm-item')].map(x => x.textContent) }; })()`);
console.log('菜单行:', JSON.stringify(menu && menu.rows));
console.log('级联项:', JSON.stringify(menu && menu.items));
ws.close();
