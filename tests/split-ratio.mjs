/**
 * 分屏比例拖动验证：用 CDP 真鼠标事件拖 #side-gutter，读 #side 宽度和设置里的比例。
 * 用法: node tests/split-ratio.mjs <port> [targetRatio]
 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const target = Number(process.argv[3] || 0.35);

const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));

let id = 0;
const pending = new Map();
ws.on('message', (b) => {
  const m = JSON.parse(b.toString());
  if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
});
const call = (method, params = {}) => new Promise((res) => {
  const my = ++id;
  pending.set(my, res);
  ws.send(JSON.stringify({ id: my, method, params }));
});
const evalJs = async (expr) => {
  const r = await call('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  return r.result?.result?.value;
};

const geom = await evalJs(`(() => {
  const g = document.getElementById('side-gutter');
  const s = document.getElementById('side');
  if (!g || !s) return null;
  const r = g.getBoundingClientRect();
  return { gx: r.left + r.width / 2, gy: 300, sideW: s.getBoundingClientRect().width, winW: window.innerWidth };
})()`);

if (!geom) { console.log('NOT_IN_SPLIT'); process.exit(2); }

const toX = Math.round(geom.winW * (1 - target));
console.log('split on, gutter x=' + Math.round(geom.gx) + ' winW=' + geom.winW + ' → target x=' + toX);

const mouse = (type, x, y, buttons = 1) =>
  call('Input.dispatchMouseEvent', { type, x, y, button: 'left', buttons, clickCount: type === 'mousePressed' ? 1 : 0 });

await mouse('mouseMoved', geom.gx, geom.gy, 0);
await mouse('mousePressed', geom.gx, geom.gy);
await mouse('mouseMoved', (geom.gx + toX) / 2, geom.gy);
await mouse('mouseMoved', toX, geom.gy);
await mouse('mouseReleased', toX, geom.gy, 0);
await new Promise((r) => setTimeout(r, 400));

const after = await evalJs(`(() => ({
  sideW: document.getElementById('side')?.getBoundingClientRect().width,
  pageW: document.getElementById('page')?.getBoundingClientRect().width,
  winW: window.innerWidth,
  dragging: document.body.classList.contains('split-drag')
}))()`);
console.log(JSON.stringify(after));
process.exit(0);
