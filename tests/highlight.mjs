import fs from 'node:fs';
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
const typeText = async (text) => {
  for (const ch of text) {
    await send('Input.dispatchKeyEvent', { type: 'char', text: ch });
    await sleep(20);
  }
};
// 清空文档，输入 ==高亮==
await ev(`(() => { const v = window.MW.view(); const S = v.state.schema; v.dispatch(v.state.tr.replaceWith(0, v.state.doc.content.size, S.nodes.paragraph.create())); v.focus(); return 1; })()`);
await sleep(150);
await typeText('这是 ==高亮文字== 和 **粗体**');
await sleep(400);
const out = await ev(`(() => {
  const mk = document.querySelector('#editor mark.hl');
  const cs = mk ? getComputedStyle(mk) : null;
  return {
    hasMark: !!mk,
    markText: mk && mk.textContent,
    bg: cs && cs.backgroundColor,
    md: window.MW.toMarkdown(),
    html: document.querySelector('#editor .ProseMirror').innerHTML.slice(0, 300),
  };
})()`);
console.log(JSON.stringify(out, null, 1));
// 再用菜单命令 高亮 作用到选中文字上
const out2 = await ev(`(() => {
  const v = window.MW.view(); const TS = window.MW.pm.TextSelection;
  const text = v.state.doc.textContent;
  const i = text.indexOf('和');
  v.dispatch(v.state.tr.setSelection(TS.create(v.state.doc, 6, 6 + 2)));  // 选中"和 "附近
  window.chrome.webview.postMessage({ type: 'format', mark: '==' });
  return { sel: text.slice(6, 8) };
})()`);
await sleep(300);
console.log('菜单命令后 md:', JSON.stringify(await ev('window.MW.toMarkdown()')));
const shot = await send('Page.captureScreenshot', { format: 'png' });
fs.writeFileSync(`${process.env.TEMP || '/tmp'}/n-hl.png`, Buffer.from(shot.data, 'base64'));
ws.close();
