/** 验证列宽拖拽：把第一列右边缘往右拖 80px，看宽度和 colwidth 是否变化。 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let id = 0; const pending = new Map();
ws.on('message', (b) => { const m = JSON.parse(b.toString()); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } });
const call = (method, params = {}) => new Promise((res) => { const my = ++id; pending.set(my, res); ws.send(JSON.stringify({ id: my, method, params })); });
const js = async (e) => (await call('Runtime.evaluate', { expression: e, returnByValue: true, awaitPromise: true })).result?.result?.value;

const before = await js(`(() => { const th=document.querySelector('th'); const r=th.getBoundingClientRect(); return {x:r.right, y:r.top+r.height/2, w:r.width}; })()`);
console.log('before', JSON.stringify(before));

const mouse = (type, x, y, buttons = 1) => call('Input.dispatchMouseEvent', { type, x, y, button: 'left', buttons, clickCount: type === 'mousePressed' ? 1 : 0 });
await mouse('mouseMoved', before.x - 3, before.y, 0);
await mouse('mouseMoved', before.x - 1, before.y, 0);
await mouse('mousePressed', before.x - 1, before.y);
await mouse('mouseMoved', before.x + 40, before.y);
await mouse('mouseMoved', before.x + 80, before.y);
await mouse('mouseReleased', before.x + 80, before.y, 0);
await new Promise((r) => setTimeout(r, 400));

const after = await js(`(() => {
  const th=document.querySelector('th'); const r=th.getBoundingClientRect();
  let cw=null;
  try { window.MW.view().state.doc.descendants(n=>{ if(cw==null && (n.type.name==='table_cell'||n.type.name==='table_header')) cw=n.attrs.colwidth; }); } catch {}
  return {w:r.width, colwidth:cw, handle: !!document.querySelector('.column-resize-handle')};
})()`);
console.log('after ', JSON.stringify(after));
process.exit(0);
