/**
 * 快捷键映射审计：拦截页面 → 宿主的 postMessage，逐个派发真实按键，
 * 看每个「声明过的快捷键」到底有没有发出对应消息。
 * 用法: node tests/shortcut-audit.mjs <port>
 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const page = (list || []).find((t) => /app\.local/.test(t.url || ''));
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

// 把 postMessage 换成只记录、不真的发给宿主（否则 Ctrl+P 会弹保存对话框）
await ev(`(() => {
  window.__sent = [];
  window.chrome.webview.postMessage = (m) => { window.__sent.push(typeof m === 'string' ? m : JSON.stringify(m)); };
  return 1;
})()`);

const VK = { n: 78, o: 79, s: 83, p: 80, w: 87, f: 70, h: 72, a: 65, b: 66, i: 73, e: 69, x: 88, z: 90, y: 89, slash: 191, tab: 9, f1: 112 };

async function combo(keys, mods = 2) {
  // mods: 2 = Ctrl, 10 = Ctrl+Shift(2+8)
  for (const k of keys) {
    await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: k.name, code: k.code, windowsVirtualKeyCode: k.vk, nativeVirtualKeyCode: k.vk, modifiers: mods });
    await send('Input.dispatchKeyEvent', { type: 'keyUp', key: k.name, code: k.code, windowsVirtualKeyCode: k.vk, nativeVirtualKeyCode: k.vk, modifiers: mods });
    await sleep(150);
  }
}

const cases = [
  { label: 'Ctrl+N 新建文档', seq: [['n', 'KeyN', VK.n]], mods: 2, expect: 'n' },
  { label: 'Ctrl+O 打开文件', seq: [['o', 'KeyO', VK.o]], mods: 2, expect: 'o' },
  { label: 'Ctrl+S 保存', seq: [['s', 'KeyS', VK.s]], mods: 2, expect: 's' },
  { label: 'Ctrl+Shift+S 另存为', seq: [['S', 'KeyS', VK.s]], mods: 10, expect: 'shift+s' },
  { label: 'Ctrl+P 导出 PDF', seq: [['p', 'KeyP', VK.p]], mods: 2, expect: 'p' },
  { label: 'Ctrl+W 关闭标签', seq: [['w', 'KeyW', VK.w]], mods: 2, expect: 'w' },
  { label: 'Ctrl+Shift+F 目录搜索', seq: [['F', 'KeyF', VK.f]], mods: 10, expect: 'shift+f' },
  { label: 'Ctrl+Shift+T 待办', seq: [['T', 'KeyT', 84]], mods: 10, expect: 'shift+t' },
  { label: 'Ctrl+Tab 下一标签', seq: [['Tab', 'Tab', VK.tab]], mods: 2, expect: 'tabNext' },
  { label: 'Ctrl+Shift+Tab 上一标签', seq: [['Tab', 'Tab', VK.tab]], mods: 10, expect: 'tabPrev' },
  { label: 'F1 快捷键', seq: [['F1', 'F1', VK.f1]], mods: 0, expect: 'f1' },
];

const results = [];
for (const c of cases) {
  await ev('window.__sent = []');
  for (const [name, code, vk] of c.seq) {
    await combo([{ name, code, vk }], c.mods);
  }
  await sleep(200);
  const sent = await ev('window.__sent.slice()');
  const hit = (sent || []).find((s) => {
    try { const m = JSON.parse(s); return m.type === 'shortcut' && m.key === c.expect; } catch { return false; }
  });
  results.push({ label: c.label, ok: !!hit, sent });
}

console.log(JSON.stringify(results, null, 1));
process.exit(0);
