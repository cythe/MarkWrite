/** 模拟中文输入法：先 composition 打拼音，再上屏汉字，检查多光标不会出现「women我们」 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const DOC = ['# ime', '', 'alpha', '', 'beta', '', 'gamma', ''].join('\n');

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
const send = (method, params = {}) => new Promise((res, rej) => {
  const id = ++seq;
  pending.set(id, { resolve: res, reject: rej });
  ws.send(JSON.stringify({ id, method, params }));
});
const ev = async (expr) => {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception));
  return r.result.value;
};
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

await ev(`window.MW.loadText(${JSON.stringify(DOC)})`);
await sleep(500);
await ev(`(() => { const v = window.MW.view(); v.focus(); v.dispatch(v.state.tr.setSelection(window.MW.pm.TextSelection.create(v.state.doc, 9))); return 1; })()`);
await ev('window.MW.multicursor.add(16)');
await ev('window.MW.multicursor.add(22)');

// 输入法：composition 过程（拼音 women）+ 上屏
await send('Input.imeSetComposition', { text: 'women', selectionStart: 5, selectionEnd: 5 });
await sleep(300);
const duringComposition = await ev('window.MW.toMarkdown()');
await send('Input.insertText', { text: '我们' });
await sleep(500);

const after = await ev('window.MW.toMarkdown()');
console.log(JSON.stringify({ duringComposition, after, ranges: await ev('window.MW.multicursor.ranges()') }, null, 1));
process.exit(0);
