import WebSocket from 'ws';
const port = process.argv[2] || '9241';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const list = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0; const pending = new Map();
ws.on('message', (b) => { const m = JSON.parse(b.toString()); if (m.id && pending.has(m.id)) { const p = pending.get(m.id); pending.delete(m.id); m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result); } });
const send = (method, params = {}) => new Promise((resolve, reject) => { const id = ++seq; pending.set(id, { resolve, reject }); ws.send(JSON.stringify({ id, method, params })); });
const ev = async (expr) => { const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true }); if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception)); return r.result.value; };
const box = await ev(`(() => { const el = document.querySelector('#editor .wikilink'); if (!el) return null; el.scrollIntoView({block:'center'}); const r = el.getBoundingClientRect(); return { x: r.left + 8, y: r.top + r.height / 2 }; })()`);
if (!box) { console.log('没有双链'); process.exit(0); }
await sleep(200);
const box2 = await ev(`(() => { const el = document.querySelector('#editor .wikilink'); const r = el.getBoundingClientRect(); return { x: r.left + 8, y: r.top + r.height / 2 }; })()`);
for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased']) {
  await send('Input.dispatchMouseEvent', { type, x: box2.x, y: box2.y, button: type === 'mouseMoved' ? 'none' : 'left', buttons: type === 'mousePressed' ? 1 : 0, clickCount: 1, pointerType: 'mouse' });
  await sleep(60);
}
await sleep(2500);
console.log('点完之后的文档:', JSON.stringify(await ev('window.MW.toMarkdown().slice(0, 30)')));
ws.close();
