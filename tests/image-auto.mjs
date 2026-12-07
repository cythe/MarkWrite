/**
 * 图片路径补全验证：在文末敲 `![`，看是否补成 `![]()` 并弹出带缩略图的候选列表。
 * 用法: node tests/image-auto.mjs <port> [query]
 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const query = process.argv[3] || '';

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
  return r.result?.result?.value;
};
const key = async (text) => {
  await call('Input.insertText', { text });
  await new Promise((r) => setTimeout(r, 90));
};

// 光标放到文末新起一段
await evalJs(`(() => {
  const v = window.MW.view();
  const end = v.state.doc.content.size;
  v.dispatch(v.state.tr.insertText('\\n\\n', end - 1));
  v.focus();
})()`);
await evalJs(`(() => { const v = window.MW.view(); v.dispatch(v.state.tr.setSelection(window.MW.schema.nodes.paragraph ? v.state.selection.constructor.near(v.state.doc.resolve(v.state.doc.content.size - 1)) : v.state.selection)); })()`);
await evalJs(`(() => { const v = window.MW.view(); const pos = v.state.doc.content.size - 1; v.dispatch(v.state.tr.setSelection(v.state.selection.constructor.near(v.state.doc.resolve(pos)))); v.focus(); })()`);
await new Promise((r) => setTimeout(r, 200));

// 真键盘：! 然后 [
await key('!');
await call('Input.dispatchKeyEvent', { type: 'keyDown', key: '[', text: '[', windowsVirtualKeyCode: 219 });
await call('Input.dispatchKeyEvent', { type: 'keyUp', key: '[', windowsVirtualKeyCode: 219 });
await new Promise((r) => setTimeout(r, 250));

const afterOpen = await evalJs(`JSON.stringify({
  md: window.MW.toMarkdown().slice(-40),
  panel: !!document.querySelector('.img-pop'),
  count: document.querySelector('.img-pop')?.dataset.count || '0',
  items: [...document.querySelectorAll('.img-pop .wiki-pop-name')].map(e => e.textContent),
  thumbs: document.querySelectorAll('.img-pop-thumb').length
})`);
console.log('敲 ![ 之后:', afterOpen);

if (query) {
  await key(query);
  await new Promise((r) => setTimeout(r, 250));
  console.log('输入查询 ' + query + ':', await evalJs(`JSON.stringify({
    count: document.querySelector('.img-pop')?.dataset.count || '0',
    items: [...document.querySelectorAll('.img-pop .wiki-pop-name')].map(e => e.textContent)
  })`));
}

// 回车选中第一个
await call('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Enter', windowsVirtualKeyCode: 13, text: '\r' });
await call('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Enter', windowsVirtualKeyCode: 13 });
await new Promise((r) => setTimeout(r, 250));

console.log('回车之后:', await evalJs(`JSON.stringify({
  md: window.MW.toMarkdown().slice(-60),
  panel: !!document.querySelector('.img-pop'),
  images: document.querySelectorAll('.md-image').length
})`));
ws.close();
