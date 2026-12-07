import WebSocket from 'ws';

const port = process.argv[2] || '9241';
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
    m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result);
  }
});
const send = (method, params = {}) => new Promise((res, rej) => {
  const id = ++seq;
  pending.set(id, { resolve: res, reject: rej });
  ws.send(JSON.stringify({ id, method, params }));
});
const ev = async (expr) => {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception));
  return r.result.value;
};
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const rects = await ev(`[...document.querySelectorAll('.wikilink')].map(e => { const r = e.getBoundingClientRect(); return { x: Math.round(r.left + r.width/2), y: Math.round(r.top + r.height/2), a: e.dataset.anchor }; })`);

const move = async (x, y) => {
  await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, button: 'none' });
};
const read = async () => ev(`(() => { const p = document.querySelector('.wiki-prev'); if (!p) return null; return { show: p.classList.contains('show'), head: (p.querySelector('.wiki-prev-head')||{}).textContent, body: (p.querySelector('.wiki-prev-body')||{}).textContent }; })()`);

const out = { rects };

// 1) 悬停 [[x]]：应显示开头几行
await move(rects[0].x, rects[0].y);
await sleep(900);
out.plain = await read();

// 移开 → 面板应消失
await move(700, 40);
await sleep(700);
out.afterLeave = await read();

// 2) 悬停 [[x#小节一]]：应显示小节一的内容，而不是开头
await move(rects[1].x, rects[1].y);
await sleep(900);
out.anchored = await read();

console.log(JSON.stringify(out, null, 1));
process.exit(0);
