import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const DOC = ['# mc', '', 'alpha', '', 'beta', '', 'gamma', ''].join('\n');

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

await ev(`window.MW.loadText(${JSON.stringify(DOC)})`);
await sleep(500);
await ev('window.MW.multicursor.clear()');

// 三段文字的屏幕坐标（取文本节点中间）
const pts = await ev(`(() => {
  const out = [];
  const ps = document.querySelectorAll('#editor p');
  ps.forEach((p) => {
    const r = p.getBoundingClientRect();
    if (p.textContent.trim()) out.push({ x: Math.round(r.left + 4), y: Math.round(r.top + r.height / 2) });
  });
  return out;
})()`);

const click = async (x, y, ctrl) => {
  const modifiers = ctrl ? 2 : 0;
  await send('Input.dispatchMouseEvent', { type: 'mousePressed', x, y, button: 'left', clickCount: 1, modifiers });
  await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x, y, button: 'left', clickCount: 1, modifiers });
  await sleep(200);
};

// 先普通点击第一段，再 Ctrl+点击第二、三段
await click(pts[0].x, pts[0].y, false);
await click(pts[1].x, pts[1].y, true);
await click(pts[2].x, pts[2].y, true);

const ranges = await ev('window.MW.multicursor.ranges()');
const carets = await ev(`document.querySelectorAll('#editor .mc-caret').length`);

console.log(JSON.stringify({ pts, ranges, carets }, null, 1));
process.exit(0);
