import fs from 'node:fs';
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
  const rows = [S.nodes.table_row.create(null, ['长标题A','长标题B','长标题C'].map(t => cell(S.nodes.table_header, t)))];
  for (let r = 1; r <= 2; r++) rows.push(S.nodes.table_row.create(null, ['a','b','c'].map((_, i) => cell(S.nodes.table_cell, 'row' + r + 'col' + (i + 1)))));
  v.dispatch(v.state.tr.insert(0, S.nodes.table.create({aligns: []}, rows))); return 1; })()`);
await sleep(250);
const out = await ev(`(async () => {
  const v = window.MW.view();
  const wait = ms => new Promise(r => setTimeout(r, ms));
  const res = [];
  const clickAlign = async (cellText, label) => {
    const td = [...document.querySelectorAll('#editor td, #editor th')].find(t => t.textContent === cellText);
    const r = td.getBoundingClientRect();
    td.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.left + 8, clientY: r.top + 8 }));
    const cm = document.querySelector('.cm');
    [...cm.querySelectorAll('.cm-btn')].find(b => b.textContent === label).click();
    await wait(200);
  };
  const check = (cellText) => {
    const td = [...document.querySelectorAll('#editor td, #editor th')].find(t => t.textContent === cellText);
    const cs = getComputedStyle(td);
    return { cell: cellText, dataAlign: td.getAttribute('data-align'), textAlign: cs.textAlign };
  };
  res.push(check('长标题A'));
  await clickAlign('长标题A', '中'); res.push(check('长标题A'));
  await clickAlign('长标题B', '右'); res.push(check('长标题B'));
  await clickAlign('row1col3', '右'); res.push(check('row1col3'));
  return { res, md: window.MW.toMarkdown() };
})()`);
console.log(JSON.stringify(out, null, 1));
const shot = await send('Page.captureScreenshot', { format: 'png' });
fs.writeFileSync(`${process.env.TEMP || '/tmp'}/n-align.png`, Buffer.from(shot.data, 'base64'));
ws.close();
