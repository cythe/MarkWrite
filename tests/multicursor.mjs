import WebSocket from 'ws';

const port = process.argv[2] || '9241';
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
const typeChar = async (ch) => {
  await send('Input.dispatchKeyEvent', { type: 'char', text: ch, key: ch, unmodifiedText: ch });
  await sleep(120);
};
const key = async (k, code, vk, mods = 0) => {
  await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: k, code, windowsVirtualKeyCode: vk, nativeVirtualKeyCode: vk, modifiers: mods });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: k, code, windowsVirtualKeyCode: vk, nativeVirtualKeyCode: vk, modifiers: mods });
  await sleep(180);
};

await ev(`window.MW.loadText("# mc\\n\\nalpha\\n\\nbeta\\n\\ngamma\\n")`);
await sleep(600);

const out = {};
out.before = await ev('window.MW.toMarkdown()');

// 三个段落各放一个光标：主光标在第一段，另外两个用 Ctrl+点击 的等价调用加进去
const starts = await ev(`(() => {
  const v = window.MW.view(); const res = [];
  v.state.doc.descendants((n, p) => { if (n.type.name === 'paragraph') res.push(p + 1); return true; });
  return res;
})()`);
out.starts = starts;
await ev(`(() => {
  const v = window.MW.view();
  v.focus();
  v.dispatch(v.state.tr.setSelection(window.MW.pm.TextSelection.create(v.state.doc, ${starts[0]})));
  return 1;
})()`);
for (const s of starts.slice(1)) await ev(`window.MW.multicursor.add(${s})`);
out.ranges = await ev('window.MW.multicursor.ranges()');

// 真键打字：一次输入要落到三个光标上
await typeChar('X');
await sleep(300);
out.afterType = await ev('window.MW.toMarkdown()');

// 退格：三处都删掉
await key('Backspace', 'Backspace', 8);
await sleep(200);
out.afterBackspace = await ev('window.MW.toMarkdown()');

// 再打一个字，然后 Ctrl+Z 一次性撤销
await typeChar('Y');
await sleep(200);
out.afterY = await ev('window.MW.toMarkdown()');
await key('z', 'KeyZ', 90, 2);
await sleep(300);
out.afterUndo = await ev('window.MW.toMarkdown()');

// Esc 清掉额外光标
await ev('window.MW.multicursor.clear()');
out.rangesAfterClear = await ev('window.MW.multicursor.ranges()');

console.log(JSON.stringify(out, null, 1));
process.exit(0);
