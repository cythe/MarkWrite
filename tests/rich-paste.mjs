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
const key = async (k, vk, mod) => { await send('Input.dispatchKeyEvent', { type: 'keyDown', key: k, code: 'Key' + k.toUpperCase(), windowsVirtualKeyCode: vk, modifiers: mod }); await send('Input.dispatchKeyEvent', { type: 'keyUp', key: k, code: 'Key' + k.toUpperCase(), windowsVirtualKeyCode: vk, modifiers: mod }); };

// 1) 选中"第一行**粗体**内容"这一行
await ev(`(() => {
  const v = window.MW.view();
  const TS = window.MW.pm.TextSelection;
  let target = null;
  v.state.doc.descendants((n, pos) => { if (n.isTextblock && n.textContent.indexOf('粗体') >= 0 && target === null) { target = pos + 1; } });
  v.dispatch(v.state.tr.setSelection(TS.create(v.state.doc, target, target + 6)));
  v.focus();
  return v.state.doc.textBetween(target, target + 6);
})()`);
await sleep(200);
await key('c', 67, 2);
await sleep(500);
// 2) 在文末新起一段再粘贴
await ev(`(() => {
  const v = window.MW.view();
  const TS = window.MW.pm.TextSelection;
  const end = v.state.doc.content.size;
  v.dispatch(v.state.tr.setSelection(TS.near(v.state.doc.resolve(end - 1), -1)));
  v.focus();
  return 1;
})()`);
await sleep(150);
await key('v', 86, 2);
await sleep(700);
const res = await ev(`(() => {
  const v = window.MW.view();
  return { md: window.MW.toMarkdown().slice(-60), html: document.querySelector('#editor').innerHTML.slice(-200) };
})()`);
console.log('粘贴后 markdown 末尾:', JSON.stringify(res.md));
ws.close();
