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
  const p = document.querySelectorAll('#editor p')[0];
  const r = p.getBoundingClientRect();
  p.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.left + 20, clientY: r.top + 8 }));
  const cm = document.querySelector('.cm');
  const it = [...cm.querySelectorAll('.cm-item')].find(x => x.textContent.indexOf('插入') >= 0);
  it.dispatchEvent(new MouseEvent('mouseenter', { bubbles: true }));
  await new Promise(r2 => setTimeout(r2, 80));
  const tableItem = [...document.querySelectorAll('.cm-sub-item')].find(x => x.textContent === '表格');
  tableItem.click();
  await new Promise(r2 => setTimeout(r2, 150));
  const picker = document.querySelector('.cm-table-picker');
  const cells = picker ? [...picker.querySelectorAll('.cm-table-cell')] : [];
  // 悬停到 3 行 4 列
  const target = cells.find(c => c.dataset.r === '3' && c.dataset.c === '4');
  target.dispatchEvent(new MouseEvent('mouseenter', { bubbles: true }));
  await new Promise(r2 => setTimeout(r2, 60));
  const onCount = cells.filter(c => c.classList.contains('on')).length;
  const hint = picker.querySelector('.cm-table-hint').textContent;
  target.click();
  await new Promise(r2 => setTimeout(r2, 250));
  const kinds = [];
  v.state.doc.forEach(n => kinds.push(n.type.name));
  const t = v.state.doc.child(v.state.doc.childCount - 1);
  return {
    hasPicker: !!picker,
    hint,
    onCount,
    kinds,
    tableRows: t.type.name === 'table' ? t.childCount : -1,
    tableCols: t.type.name === 'table' ? t.firstChild.childCount : -1,
    closed: !document.querySelector('.cm') && !document.querySelector('.cm-table-picker'),
  };
})()`);
console.log(JSON.stringify(out));
ws.close();
