/**
 * 验证「把图片拖进文档」：在页面里合成一个真实的 File 并派发 dragover/drop。
 * 用法: node tests/drop-image.mjs <port> [name]
 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const name = process.argv[3] || 'drop-test.png';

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
  if (r.result?.exceptionDetails) console.log('EXC', JSON.stringify(r.result.exceptionDetails).slice(0, 300));
  return r.result?.result?.value;
};

// 一张 2x2 的 PNG（不必好看，只要能被 FileReader 读出来、宿主能落盘）
const b64 = 'iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFklEQVR4nGP8z4DxnwEIGBmQAQMDAG3zAxv1l0mhAAAAAElFTkSuQmCC';

const out = await evalJs(`(async () => {
  const bin = atob('${b64}');
  const arr = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) arr[i] = bin.charCodeAt(i);
  const file = new File([arr], ${JSON.stringify(name)}, { type: 'image/png' });
  const dt = new DataTransfer();
  dt.items.add(file);
  const mk = (type) => new DragEvent(type, { bubbles: true, cancelable: true, dataTransfer: dt });
  window.dispatchEvent(mk('dragover'));
  window.dispatchEvent(mk('drop'));
  await new Promise((r) => setTimeout(r, 900));
  return window.MW.toMarkdown();
})()`);

console.log('markdown →', JSON.stringify(out));
process.exit(0);
