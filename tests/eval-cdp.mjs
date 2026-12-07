/** 连到已经开着的调试端口，执行一段表达式。用法: node tools/eval-cdp.mjs <port> <expr> */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const expr = process.argv[3] || 'document.title';
const list = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || '')) || (list || [])[0];
if (!page) throw new Error('没有可用的页面');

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
const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
if (r.exceptionDetails) console.error('EXC', JSON.stringify(r.exceptionDetails.exception));
else console.log(JSON.stringify(r.result.value));
ws.close();
