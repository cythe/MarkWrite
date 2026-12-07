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

await ev(`(async () => {
  const badge = document.querySelector('.code-lang');
  badge.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }));
  await new Promise(r => setTimeout(r, 100));
  const input = document.querySelector('.code-lang-input');
  if (!input) return 'no-input';
  input.value = 'python';
  input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
  return 'sent';
})()`);
await sleep(400);
const out = await ev(`(() => {
  const v = window.MW.view();
  const kinds = []; v.state.doc.forEach(n => kinds.push(n.type.name));
  const $h = v.state.selection.$from;
  return {
    kinds,
    md: window.MW.toMarkdown(),
    caretIn: $h.parent.type.name,
    caretAtEnd: $h.parentOffset === $h.parent.content.size,
  };
})()`);
console.log(JSON.stringify(out, null, 1));

// Ctrl+Tab 是否被页面转成宿主 shortcut
const keys = await ev(`(() => {
  const seen = [];
  const orig = window.chrome.webview.postMessage.bind(window.chrome.webview);
  window.chrome.webview.postMessage = (m) => { if (m && m.type === 'shortcut') seen.push(m.key); return orig(m); };
  const target = window.MW.view().dom;
  const ev1 = new KeyboardEvent('keydown', { key: 'Tab', code: 'Tab', ctrlKey: true, bubbles: true, cancelable: true });
  target.dispatchEvent(ev1);
  const ev2 = new KeyboardEvent('keydown', { key: 'Tab', code: 'Tab', ctrlKey: true, shiftKey: true, bubbles: true, cancelable: true });
  target.dispatchEvent(ev2);
  window.chrome.webview.postMessage = orig;
  return { seen, prevented1: ev1.defaultPrevented, prevented2: ev2.defaultPrevented };
})()`);
console.log('Ctrl+Tab 转发:', JSON.stringify(keys));
ws.close();
