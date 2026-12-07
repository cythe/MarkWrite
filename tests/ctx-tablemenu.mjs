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

const setup = `(() => { const v = window.MW.view(); const S = v.state.schema;
  v.dispatch(v.state.tr.replaceWith(0, v.state.doc.content.size, S.nodes.paragraph.create()));
  const cell = (type, t) => type.create(null, S.nodes.paragraph.create(null, S.text(t)));
  const rows = [S.nodes.table_row.create(null, ['A','B','C'].map(t => cell(S.nodes.table_header, t)))];
  for (let r = 1; r <= 3; r++) rows.push(S.nodes.table_row.create(null, ['a','b','c'].map((_, i) => cell(S.nodes.table_cell, 'r' + r + 'c' + (i + 1)))));
  v.dispatch(v.state.tr.insert(0, S.nodes.table.create({aligns: []}, rows))); return 1; })()`;

let out = await ev(`(async () => {
  ${setup.replace(/^/, '')}
  await new Promise(r => setTimeout(r, 150));
  const v = window.MW.view();
  const wait = (ms) => new Promise(r => setTimeout(r, ms));
  const size = () => { let i = null; v.state.doc.descendants(n => { if (!i && n.type.name === 'table') i = { rows: n.childCount, cols: n.firstChild.childCount }; }); return i; };
  const md = () => window.MW.toMarkdown();
  const open = (txt) => {
    const td = [...document.querySelectorAll('#editor td, #editor th')].find(t => t.textContent === txt);
    if (!td) return null;
    const r = td.getBoundingClientRect();
    td.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.left + 8, clientY: r.top + 8 }));
    return document.querySelector('.cm');
  };
  const click = (cm, label) => { const b = cm && [...cm.querySelectorAll('.cm-btn')].find(x => x.textContent === label); if (!b) return 'MISS'; b.click(); return 'ok'; };
  const res = { start: size() };

  const cmHead = open('B');
  res.headLabels = cmHead ? [...cmHead.querySelectorAll('.cm-btn')].map(b => b.textContent) : null;
  res.headHasUp = res.headLabels ? res.headLabels.includes('↑行') : null;
  document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' })); await wait(100);

  const cmBody = open('r2c2');
  res.bodyLabels = cmBody ? [...cmBody.querySelectorAll('.cm-btn')].map(b => b.textContent) : null;
  res.bodyHasUp = res.bodyLabels ? res.bodyLabels.includes('↑行') : null;
  res.align = click(cmBody, '右'); await wait(200); res.alignedMd = md();

  let cm = open('r2c2'); res.addRowBelow = click(cm, '↓行'); await wait(200); res.afterAddRow = size();
  cm = open('r2c2'); res.addRowAbove = click(cm, '↑行'); await wait(200); res.afterAddRowAbove = size();
  cm = open('r2c2'); res.addCol = click(cm, '→列'); await wait(200); res.afterAddCol = size();
  res.mdAfterCol = md();
  cm = open('r2c2'); res.delCol = click(cm, '删列'); await wait(200); res.afterDelCol = size();
  cm = open('r2c2'); res.delRow = click(cm, '删行'); await wait(200); res.afterDelRow = size();
  res.mdAfterAll = md();
  res.leftoverMenus = document.querySelectorAll('.cm').length;
  return res;
})()`);
console.log(JSON.stringify(out, null, 1));
ws.close();
