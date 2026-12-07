import WebSocket from 'ws';

const port = process.argv[2] || '9241';
const find = process.argv[3] || 'alpha';
const repl = process.argv[4] || 'BETA';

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

const before = await ev('window.MW.toMarkdown()');
const n = await ev(`window.MW.replaceInDoc(${JSON.stringify(find)}, ${JSON.stringify(repl)})`);
const after = await ev('window.MW.toMarkdown()');

// 真键 Ctrl+Z：合成事件不触发 PM 的 undo，必须走 CDP Input
const key = async (type, k, code, mods = 2) => {
  await send('Input.dispatchKeyEvent', {
    type,
    modifiers: mods,
    key: k,
    code,
    windowsVirtualKeyCode: k === 'z' ? 90 : 0,
    nativeVirtualKeyCode: k === 'z' ? 90 : 0,
  });
};
await key('rawKeyDown', 'z', 'KeyZ');
await key('keyUp', 'z', 'KeyZ');
await new Promise((r) => setTimeout(r, 400));

const undone = await ev('window.MW.toMarkdown()');

console.log(JSON.stringify({ n, before, after, undone }, null, 1));
process.exit(0);
