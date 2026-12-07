/**
 * 代码块内粘贴验证：
 *  1) 多行文本粘进代码框，内容必须留在代码框里、换行不丢
 *  2) 代码框外的普通段落粘贴仍然按块插入
 * 用法: node tests/code-paste.mjs <port>
 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
if (!page) { console.log('NO_PAGE'); process.exit(2); }
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));

let id = 0;
const pending = new Map();
ws.on('message', (b) => {
  const m = JSON.parse(b.toString());
  if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
});
const call = (method, params = {}) => new Promise((res) => {
  const my = ++id;
  pending.set(my, res);
  ws.send(JSON.stringify({ id: my, method, params }));
});
const evalJs = async (expr) => {
  const r = await call('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.result?.exceptionDetails) return { error: r.result.exceptionDetails.text };
  return r.result?.result?.value;
};

const md = `# 粘贴测试

\`\`\`js
const a = 1;
\`\`\`

正文段落。
`;
await evalJs(`window.MW.loadText(${JSON.stringify(md)})`);
await new Promise((r) => setTimeout(r, 400));

// 把光标放进代码块第一行末尾
const where = await evalJs(`(() => {
  const v = window.MW.view();
  let codeStart = -1, codeEnd = -1;
  v.state.doc.forEach((n, off) => {
    if (n.type.name === 'code_block') { codeStart = off + 1; codeEnd = off + 1 + n.content.size; }
  });
  if (codeStart < 0) return 'NO_CODE';
  v.dispatch(v.state.tr.setSelection(window.MW.schema.nodes.paragraph
    ? v.state.selection.constructor.near(v.state.doc.resolve(codeEnd))
    : v.state.selection));
  return codeStart + ',' + codeEnd;
})()`);
console.log('代码块位置:', where);

// 直接调用 handlePaste，模拟「从外部复制、带换行」的纯文本
const pastedText = 'line1 = 1\n  line2 = 2\n\tline3 = 3';
const r1 = await evalJs(`(() => {
  const v = window.MW.view();
  const ev = { clipboardData: { files: [], getData: (t) => (t === 'text/plain' ? ${JSON.stringify(pastedText)} : '') } };
  let handled = false;
  v.someProp('handlePaste', (f) => { handled = !!f(v, ev, null); return handled; });
  return JSON.stringify({ handled, md: window.MW.toMarkdown() });
})()`);
const j1 = JSON.parse(r1);
const block = (j1.md.match(/```js[\s\S]*?```/) || [''])[0];
const inBlock = ['line1 = 1', '  line2 = 2', '	line3 = 3'].every((l) => block.indexOf(l) >= 0)
  && block.split('\n').length >= 4;
console.log('代码块内粘贴 handled=' + j1.handled + '  内容留在块内=' + inBlock);
if (!inBlock) console.log('---- 实际结果 ----\n' + j1.md);

// 段落里粘贴（多行）应该插成块、不混进原段落
const r2 = await evalJs(`(() => {
  const v = window.MW.view();
  let paraPos = -1;
  v.state.doc.forEach((n, off) => { if (n.type.name === 'paragraph' && n.textContent.indexOf('正文') === 0) paraPos = off + 1 + n.content.size; });
  v.dispatch(v.state.tr.setSelection(v.state.selection.constructor.near(v.state.doc.resolve(paraPos))));
  const ev = { clipboardData: { files: [], getData: (t) => (t === 'text/plain' ? '新第一行\\n新第二行' : '') } };
  let handled = false;
  v.someProp('handlePaste', (f) => { handled = !!f(v, ev, null); return handled; });
  return JSON.stringify({ handled, md: window.MW.toMarkdown() });
})()`);
const j2 = JSON.parse(r2);
console.log('段落内多行粘贴 handled=' + j2.handled + '  含两行=' + (j2.md.indexOf('新第一行') >= 0 && j2.md.indexOf('新第二行') >= 0));

ws.close();
