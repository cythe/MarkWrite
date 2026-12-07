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

// 光标放到文末
await ev(`(() => { const v = window.MW.view(); const TS = window.MW.pm.TextSelection; const end = v.state.doc.content.size; v.dispatch(v.state.tr.setSelection(TS.near(v.state.doc.resolve(end - 1), -1))); v.focus(); return 1; })()`);
await sleep(200);
await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'v', code: 'KeyV', windowsVirtualKeyCode: 86, modifiers: 2 });
await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'v', code: 'KeyV', windowsVirtualKeyCode: 86, modifiers: 2 });
await sleep(700);
const res = await ev(`(() => {
  const v = window.MW.view();
  const kinds = [];
  v.state.doc.forEach((n, off) => kinds.push(n.type.name));
  return { kinds, md: window.MW.toMarkdown() };
})()`);
console.log('顶层节点:', res.kinds.join(','));
console.log('markdown:', JSON.stringify(res.md));
ws.close();
