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
const setup = `(() => {
  const v = window.MW.view(); const S = v.state.schema; const TS = window.MW.pm.TextSelection;
  const cell = (type, t) => type.create(null, S.nodes.paragraph.create(null, t ? S.text(t) : null));
  const rows = [S.nodes.table_row.create(null, [1,2,3].map(i => cell(S.nodes.table_header, 'H'+i)))];
  for (let r = 0; r < 2; r++) rows.push(S.nodes.table_row.create(null, [1,2,3].map(i => cell(S.nodes.table_cell, 'c'+r+i))));
  v.dispatch(v.state.tr.insert(3, S.nodes.table.create({aligns: []}, rows)));
  return 1;
})()`;
await ev(setup);
await sleep(150);
const out = await ev(`(async () => {
  const v = window.MW.view();
  const td = [...document.querySelectorAll('#editor td')].find(t => t.textContent === 'c11');
  const r = td.getBoundingClientRect();
  td.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.left + 8, clientY: r.top + 8 }));
  const { findTable, TableMap } = window.MW.tables;
  const $h = v.state.selection.$head;
  let cellStart = -1;
  for (let d = $h.depth; d > 0; d--) { const nm = $h.node(d).type.name; if (nm === 'table_cell' || nm === 'table_header') { cellStart = $h.before(d); break; } }
  const found = findTable($h);
  const map = TableMap.get(found.node);
  const rect = map.findCell(cellStart - found.start);
  return { cellText: $h.parent.textContent, cellStart, foundStart: found.start, rel: cellStart - found.start, rect, width: map.width };
})()`);
console.log(JSON.stringify(out));
ws.close();
