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
const out = await ev(`(() => {
  const v = window.MW.view(); const S = v.state.schema; const TS = window.MW.pm.TextSelection;
  // 清空文档，只留一个 3x2 表
  v.dispatch(v.state.tr.replaceWith(0, v.state.doc.content.size, S.nodes.paragraph.create()));
  const cell = (type, t) => type.create(null, S.nodes.paragraph.create(null, S.text(t)));
  const rows = [S.nodes.table_row.create(null, ['A','B','C'].map(t => cell(S.nodes.table_header, t)))];
  rows.push(S.nodes.table_row.create(null, ['a1','b1','c1'].map(t => cell(S.nodes.table_cell, t))));
  const table = S.nodes.table.create({aligns: []}, rows);
  v.dispatch(v.state.tr.insert(0, table));
  // 光标放进 B 单元格
  let p = null; v.state.doc.descendants((n, pos) => { if (p === null && n.isTextblock && n.textContent === 'B') p = pos + 1; });
  v.dispatch(v.state.tr.setSelection(TS.create(v.state.doc, p)));
  const { findTable, TableMap } = window.MW.tables;
  const $h = v.state.selection.$head;
  let cellStart = -1;
  for (let d = $h.depth; d > 0; d--) { const nm = $h.node(d).type.name; if (nm === 'table_cell' || nm === 'table_header') { cellStart = $h.before(d); break; } }
  const found = findTable($h); const map = TableMap.get(found.node);
  const rect = map.findCell(cellStart - found.start);
  const log = [];
  let tr = v.state.tr;
  for (let row = 0; row < map.height; row++) {
    const abs = found.start + map.map[row * map.width + rect.left];
    const node = v.state.doc.nodeAt(abs);
    log.push({ abs, type: node && node.type.name, text: node && node.textContent });
    tr = tr.setNodeMarkup(abs, null, { ...node.attrs, alignment: 'center' });
  }
  v.dispatch(tr);
  return { rect, log, md: window.MW.toMarkdown() };
})()`);
console.log(JSON.stringify(out, null, 1));
ws.close();
