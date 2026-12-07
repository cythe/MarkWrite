import WebSocket from 'ws';
const port = '9241';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const list = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0; const pending = new Map();
ws.on('message', (b) => { const m = JSON.parse(b.toString()); if (m.id && pending.has(m.id)) { const p = pending.get(m.id); pending.delete(m.id); m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result); } });
const send = (method, params = {}) => new Promise((resolve, reject) => { const id = ++seq; pending.set(id, { resolve, reject }); ws.send(JSON.stringify({ id, method, params })); });
const ev = async (expr) => { const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true }); if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception)); return r.result.value; };

const inserted = await ev(`(() => {
  const v = window.MW.view();
  const TS = window.MW.pm.TextSelection;
  const NL = String.fromCharCode(10);
  const end = v.state.doc.content.size;
  v.dispatch(v.state.tr.setSelection(TS.near(v.state.doc.resolve(Math.max(1, end - 1)), -1)));
  v.focus();
  v.dispatch(v.state.tr.insertText(NL + NL + '存盘快捷键测试行'));
  return v.state.doc.textContent.indexOf('存盘快捷键测试行') >= 0;
})()`);
await sleep(400);
await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 's', code: 'KeyS', windowsVirtualKeyCode: 83, modifiers: 2 });
await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 's', code: 'KeyS', windowsVirtualKeyCode: 83, modifiers: 2 });
await sleep(1800);
console.log('编辑器里有新行:', inserted);
ws.close();
