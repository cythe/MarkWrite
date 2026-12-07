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

const out = await ev(`(async () => {
  const v = window.MW.view();
  const TS = window.MW.pm.TextSelection;
  v.dispatch(v.state.tr.setSelection(TS.near(v.state.doc.resolve(3))));
  v.focus();
  const openInsert = async () => {
    const p = document.querySelectorAll('#editor p')[0];
    const r = p.getBoundingClientRect();
    p.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.left + 20, clientY: r.top + 8 }));
    const cm = document.querySelector('.cm');
    const it = [...cm.querySelectorAll('.cm-item')].find(x => x.textContent.indexOf('插入') >= 0);
    it.dispatchEvent(new MouseEvent('mouseenter', { bubbles: true }));
    await new Promise(r2 => setTimeout(r2, 80));
    return [...document.querySelectorAll('.cm-sub-item')].map(x => x.textContent);
  };
  const items = await openInsert();
  [...document.querySelectorAll('.cm-sub-item')].find(x => x.textContent === '表格').click();
  await new Promise(r2 => setTimeout(r2, 200));
  const kinds = [];
  v.state.doc.forEach((n) => kinds.push(n.type.name));
  const afterTable = { kinds, md: window.MW.toMarkdown().split(String.fromCharCode(10)).slice(0, 9).join(' / ') };

  // 任务列表
  const p2 = document.querySelectorAll('#editor p')[0];
  v.dispatch(v.state.tr.setSelection(TS.near(v.state.doc.resolve(3))));
  await openInsert();
  const cm2 = document.querySelector('.cm');
  const row3 = cm2.querySelectorAll('.cm-row')[2];
  row3.children[3].click();   // 任务列表
  await new Promise(r2 => setTimeout(r2, 200));
  const afterTask = window.MW.toMarkdown().split(String.fromCharCode(10)).filter(l => l.indexOf('- [') >= 0 || l.indexOf('任务') >= 0).slice(0, 3);
  return { items, afterTable, afterTask };
})()`);
console.log('插入子菜单:', JSON.stringify(out.items));
console.log('插表格后节点:', out.afterTable.kinds.join(','));
console.log('表格 md:', JSON.stringify(out.afterTable.md));
console.log('任务列表相关行:', JSON.stringify(out.afterTask));
ws.close();
