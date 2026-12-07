/**
 * 审计“完全在页面里处理”的快捷键（不发消息给宿主的那种）：按真键看效果。
 * 用法: node tests/shortcut-audit-inpage.mjs <port>
 */
import WebSocket from 'ws';

const port = process.argv[2] || '9241';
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
const NL = String.fromCharCode(10);

const key = async (name, code, vk, mods = 0) => {
  await send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: name, code, windowsVirtualKeyCode: vk, nativeVirtualKeyCode: vk, modifiers: mods });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: name, code, windowsVirtualKeyCode: vk, nativeVirtualKeyCode: vk, modifiers: mods });
  await sleep(220);
};

const reset = async (md) => {
  // 先回到渲染模式（上一轮可能停在源码态，按键会打进 textarea）
  const mode = await ev(`document.documentElement.getAttribute('data-mode') || 'wysiwyg'`);
  if (mode === 'source') { await ev('window.MW.toggleSource()'); await sleep(400); }
  await ev(`window.MW.loadText(${JSON.stringify(md)})`);
  await sleep(500);
};

const selectAll = async () => {
  await ev(`(() => { const v = window.MW.view(); v.focus(); const d=v.state.doc; v.dispatch(v.state.tr.setSelection(window.MW.pm.TextSelection.create(d, 1, d.content.size-1))); return 1; })()`);
  await sleep(150);
};

const md = async () => ev('window.MW.toMarkdown()');

const out = [];

// Ctrl+B / Ctrl+Shift+X / Ctrl+E：把整段套上标记
for (const [label, keyName, keyCode, vk, mods, expect] of [
  ['Ctrl+B 加粗', 'b', 'KeyB', 66, 2, '**选中**'],
  ['Ctrl+I 斜体', 'i', 'KeyI', 73, 2, '*选中*'],
  ['Ctrl+Shift+X 删除线', 'X', 'KeyX', 88, 10, '~~选中~~'],
  ['Ctrl+E 行内代码', 'e', 'KeyE', 69, 2, '`选中`'],
]) {
  await reset('# t\n\n选中\n');
  await selectAll();
  await key(keyName, keyCode, vk, mods);
  const got = await md();
  out.push({ label, ok: got.includes(expect), got: got.trim() });
}

// Ctrl+Z / Ctrl+Y
await reset('# t\n\naaa\n');
await ev(`(() => { const v = window.MW.view(); v.focus(); v.dispatch(v.state.tr.insertText('ZZ', v.state.doc.content.size - 1)); return 1; })()`);
await sleep(200);
const beforeUndo = await md();
await key('z', 'KeyZ', 90, 2);
const afterUndo = await md();
await key('y', 'KeyY', 89, 2);
const afterRedo = await md();
out.push({ label: 'Ctrl+Z 撤销 / Ctrl+Y 重做', ok: beforeUndo.includes('ZZ') && !afterUndo.includes('ZZ') && afterRedo.includes('ZZ'), got: `${beforeUndo.trim()} → ${afterUndo.trim()} → ${afterRedo.trim()}` });

// Ctrl+F / Ctrl+H：查找面板
await reset('# t\n\nhello world\n');
await key('f', 'KeyF', 70, 2);
const findOpen = await ev(`(() => { const i = document.querySelector('#find-input'); return !!i && i.offsetParent !== null; })()`);
await key('Escape', 'Escape', 27, 0);
await sleep(200);
await key('h', 'KeyH', 72, 2);
const replOpen = await ev(`(() => { const b = document.querySelector('#find-input'); if (!b) return false; const bar = b.closest('.find-bar, .findbar, div'); return !!bar && bar.classList.contains('with-replace'); })()`);
out.push({ label: 'Ctrl+F 查找面板', ok: findOpen === true, got: String(findOpen) });
out.push({ label: 'Ctrl+H 替换输入', ok: replOpen === true, got: String(replOpen) });

// Ctrl+A 全选
await reset('# t\n\nabc\n');
await selectAll();
const selText = await ev(`(() => { const s = window.MW.view().state.selection; return window.MW.view().state.doc.textBetween(s.from, s.to, ' '); })()`);
out.push({ label: 'Ctrl+A 全选', ok: selText.includes('abc'), got: selText });

// Ctrl+/ 源码切换
const before = await ev(`document.documentElement.getAttribute('data-mode') || 'wysiwyg'`);
await key('/', 'Slash', 191, 2);
await sleep(400);
const after = await ev(`document.documentElement.getAttribute('data-mode') || 'wysiwyg'`);
out.push({ label: 'Ctrl+/ 源码切换', ok: after !== before, got: `${before} → ${after}` });

// Tab / Shift+Tab 缩进
await reset('# t' + NL + NL + 'abc' + NL);
await ev(`(() => { const v = window.MW.view(); v.focus(); const p = v.state.doc.resolve(5); v.dispatch(v.state.tr.setSelection(window.MW.pm.TextSelection.create(v.state.doc, p.pos + 1))); return 1; })()`);
await key('Tab', 'Tab', 9, 0);
const tabbed = await md();
await key('Tab', 'Tab', 9, 8);
const unTabbed = await md();
out.push({ label: 'Tab 缩进 / Shift+Tab 减少', ok: tabbed !== unTabbed, got: tabbed.trim() + ' -> ' + unTabbed.trim() });

// 表格里 Enter 下一格
await reset('# t' + NL + NL + '| a | b |' + NL + '| --- | --- |' + NL + '| c | d |' + NL);
await ev(`(() => { const v = window.MW.view(); v.focus(); let at = -1; v.state.doc.descendants((n, pos) => { if (at < 0 && n.isText && n.text === 'a') at = pos + 1; return true; }); v.dispatch(v.state.tr.setSelection(window.MW.pm.TextSelection.create(v.state.doc, at))); return at; })()`);
await key('Enter', 'Enter', 13, 0);
const cellMoved = await ev(`(() => { const s = window.MW.view().state.selection.$from; return s.parent.textContent; })()`);
out.push({ label: '表格里 Enter 下移一格（同列）', ok: cellMoved === 'c', got: 'now in cell: ' + cellMoved });

console.log(JSON.stringify(out, null, 1));
process.exit(0);
