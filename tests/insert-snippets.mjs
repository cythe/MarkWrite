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

const cases = [
  ['# 标题', 'heading'],
  ['## 小标题', 'heading'],
  ['> 引用', 'blockquote'],
  ['- 项目', 'bullet_list'],
  ['1. 项目', 'ordered_list'],
  ['- [ ] 待办', 'bullet_list'],
  ['```\n\n```', 'code_block'],
  ['$$ \nE=mc^2\n$$', 'math_block'],
  ['---', 'horizontal_rule'],
];
for (const [text, want] of cases) {
  const out = await ev(`(() => {
    const post = (d) => window.chrome.webview.dispatchEvent(new MessageEvent('message', {data: d}));
    window.MW.loadText('');
    const v = window.MW.view();
    post({cmd:'insert', text: ${JSON.stringify(text)}});
    const kinds = []; v.state.doc.forEach(n => kinds.push(n.type.name));
    return { kinds, md: window.MW.toMarkdown() };
  })()`);
  const ok = out.kinds.includes(want);
  console.log((ok ? 'OK  ' : 'FAIL'), JSON.stringify(text), '->', out.kinds.join(','), '|', JSON.stringify(out.md.slice(0, 40)));
}
// 非空段落里插入：应该插在当前块之后，不吞掉原有内容
const out2 = await ev(`(() => {
  const post = (d) => window.chrome.webview.dispatchEvent(new MessageEvent('message', {data: d}));
  window.MW.loadText('原有内容' + String.fromCharCode(10));
  post({cmd:'insert', text:'## 后插标题'});
  const kinds = []; window.MW.view().state.doc.forEach(n => kinds.push(n.type.name));
  return { kinds, md: window.MW.toMarkdown() };
})()`);
console.log('非空段落插入 ->', out2.kinds.join(','), '|', JSON.stringify(out2.md));
// insertTable 弹出选择面板
const out3 = await ev(`(() => {
  const post = (d) => window.chrome.webview.dispatchEvent(new MessageEvent('message', {data: d}));
  post({cmd:'insertTable'});
  const p = document.querySelector('.cm-table-picker');
  const cells = p ? p.querySelectorAll('.cm-table-cell').length : 0;
  return { hasPanel: !!p, cells };
})()`);
await sleep(200);
console.log('insertTable ->', JSON.stringify(out3));
ws.close();
