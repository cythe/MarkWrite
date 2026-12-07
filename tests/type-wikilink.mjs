import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const text = process.argv[3] || '[[note-zzz]]';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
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
const send = (method, params = {}) =>
  new Promise((resolve, reject) => {
    const id = ++seq;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params }));
  });
const ev = async (expr) => {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception));
  return r.result.value;
};

// 清空文档并把光标放到第一段
await ev(`(() => { window.MW.loadText("# t\\n\\n"); return 1; })()`);
await sleep(700);
await ev(`(() => { const v = window.MW.view(); v.focus(); const end = v.state.doc.content.size - 1; v.dispatch(v.state.tr.setSelection(window.MW.pm.TextSelection.create(v.state.doc, end))); return v.state.selection.from; })()`);
await sleep(200);

// 真键事件逐字敲（InputRule 只在真实输入路径上触发）
for (const ch of text) {
  await send('Input.dispatchKeyEvent', { type: 'char', text: ch, unmodifiedText: ch });
  await sleep(40);
}
await sleep(300);

const out = await ev(`(() => {
  const v = window.MW.view();
  const links = [];
  v.state.doc.descendants((n) => { if (n.type.name === 'wikilink') links.push(n.attrs.target); });
  return { links, md: window.MW.toMarkdown() };
})()`);
console.log(JSON.stringify(out));
ws.close();
