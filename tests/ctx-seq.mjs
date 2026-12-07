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

await ev(`(() => { const v = window.MW.view(); const S = v.state.schema;
  v.dispatch(v.state.tr.replaceWith(0, v.state.doc.content.size, S.nodes.paragraph.create()));
  const cell = (type, t) => type.create(null, S.nodes.paragraph.create(null, S.text(t)));
  const rows = [S.nodes.table_row.create(null, ['A','B','C'].map(t => cell(S.nodes.table_header, t)))];
  for (let r = 1; r <= 2; r++) rows.push(S.nodes.table_row.create(null, ['a','b','c'].map((_, i) => cell(S.nodes.table_cell, String(r) + (i + 1)))));
  v.dispatch(v.state.tr.insert(0, S.nodes.table.create({aligns: []}, rows))); return 1; })()`);
await sleep(200);

const out = await ev(`(async () => {
  const v = window.MW.view();
  const log = [];
  const open = (txt) => {
    const cells = [...document.querySelectorAll('#editor td, #editor th')].map(t => t.textContent);
    const td = [...document.querySelectorAll('#editor td, #editor th')].find(t => t.textContent === txt);
    log.push({ want: txt, cells, found: !!td, cmBefore: !!document.querySelector('.cm') });
    if (!td) return null;
    const r = td.getBoundingClientRect();
    td.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.left + 8, clientY: r.top + 8 }));
    log[log.length - 1].cmAfter = !!document.querySelector('.cm');
    return document.querySelector('.cm');
  };
  const click = (cm, label) => { const b = cm && [...cm.querySelectorAll('.cm-btn')].find(x => x.textContent === label); log.push({ click: label, hit: !!b }); if (b) b.click(); };
  let cm = open('22'); click(cm, '中');
  await new Promise(r => setTimeout(r, 250));
  log.push({ md: window.MW.toMarkdown() });
  cm = open('22');
  log.push({ secondOpen: !!cm });
  return log;
})()`);
console.log(JSON.stringify(out, null, 1));
ws.close();
