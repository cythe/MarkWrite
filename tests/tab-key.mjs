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

// 光标放到正文段落末尾
await ev(`(() => { const v = window.MW.view(); const TS = window.MW.pm.TextSelection; const p = document.querySelectorAll('#editor p')[0]; const tn = p.firstChild; const pos = v.posAtDOM(tn, tn.nodeValue.length); v.dispatch(v.state.tr.setSelection(TS.create(v.state.doc, pos))); v.focus(); return pos; })()`);
await sleep(200);
const before = await ev('window.MW.view().state.doc.textContent.length');
await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Tab', code: 'Tab', windowsVirtualKeyCode: 9 });
await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Tab', code: 'Tab', windowsVirtualKeyCode: 9 });
await sleep(400);
const after = await ev('({ len: window.MW.view().state.doc.textContent.length, active: document.activeElement && document.activeElement.className })');
console.log('长度', before, '->', after.len);
console.log('焦点还在编辑器:', String(after.active).indexOf('ProseMirror') >= 0);

ws.close();
