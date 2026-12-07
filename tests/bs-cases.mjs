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
const bs = async () => {
  await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8, nativeVirtualKeyCode: 8 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8, nativeVirtualKeyCode: 8 });
  await sleep(300);
};
const setup = async (md) => { await ev(`(() => { window.MW.loadText(${JSON.stringify(md)}); return 1; })()`); await sleep(300); };
const caretAt = async (needle, delta = 0) => ev(`(() => { const v = window.MW.view(); const TS = window.MW.pm.TextSelection;
  let pos = null;
  v.state.doc.descendants((n, off) => { if (pos === null && n.isTextblock && n.textContent.indexOf(${JSON.stringify(needle)}) >= 0) pos = off + 1 + n.textContent.indexOf(${JSON.stringify(needle)}) + ${delta}; });
  v.dispatch(v.state.tr.setSelection(TS.create(v.state.doc, pos))); v.focus(); return pos; })()`);

await setup('段落\n\n**整段粗体**\n'); await caretAt('整段粗体'); await bs();
console.log('行首整段粗体 →', JSON.stringify(await ev('window.MW.toMarkdown()')));

await setup('- 项目一\n- **项目二**\n'); await caretAt('项目二'); await bs();
console.log('列表项行首 →', JSON.stringify(await ev('window.MW.toMarkdown()')));

await setup('这是**加粗**的\n'); await caretAt('加粗'); await bs();
console.log('行中标记边界 →', JSON.stringify(await ev('window.MW.toMarkdown()')));

await setup('`代码`后面\n'); await caretAt('代码'); await bs();
console.log('行首行内代码 →', JSON.stringify(await ev('window.MW.toMarkdown()')));

await setup('普通第一行\n\n普通第二行\n'); await caretAt('普通第二行'); await bs();
console.log('无格式行首（应合并） →', JSON.stringify(await ev('window.MW.toMarkdown()')));
ws.close();
