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

const result = await ev(`(async () => {
  const v = window.MW.view();
  const TS = window.MW.pm.TextSelection;
  // 选中第二段里的"粗体"
  let target = null;
  v.state.doc.descendants((n, pos) => { if (n.isTextblock && n.textContent.indexOf('粗体') >= 0 && target === null) target = pos + 1; });
  v.dispatch(v.state.tr.setSelection(TS.create(v.state.doc, target, target + 2)));
  v.focus();

  const openMenu = () => {
    const p = document.querySelectorAll('#editor p')[1];
    const r = p.getBoundingClientRect();
    p.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.left + 20, clientY: r.top + 8 }));
  };
  openMenu();
  const cm = document.querySelector('.cm');
  const buttons = [...cm.querySelectorAll('.cm-btn')];
  // 第2行第1个 = 加粗
  buttons[4].click();
  await new Promise(r => setTimeout(r, 150));
  const afterBold = window.MW.toMarkdown().split(String.fromCharCode(10)).filter(l => l.indexOf('粗体') >= 0)[0];

  // 再开菜单 → 当前标题级别 → 二级标题
  openMenu();
  const cm2 = document.querySelector('.cm');
  const headItem = [...cm2.querySelectorAll('.cm-item')].find(x => x.textContent.indexOf('标题') >= 0);
  headItem.dispatchEvent(new MouseEvent('mouseenter', { bubbles: true }));
  await new Promise(r => setTimeout(r, 80));
  const sub = document.querySelector('.cm-sub');
  const subItems = sub ? [...sub.querySelectorAll('.cm-sub-item')].map(x => x.textContent) : [];
  const h2 = sub ? [...sub.querySelectorAll('.cm-sub-item')].find(x => x.textContent.indexOf('二级') >= 0) : null;
  if (h2) h2.click();
  await new Promise(r => setTimeout(r, 150));
  const afterH2 = window.MW.toMarkdown().split(String.fromCharCode(10)).filter(l => l.indexOf('粗体') >= 0)[0];
  return { afterBold, subItems, afterH2, menuClosed: !document.querySelector('.cm') };
})()`);
console.log('加粗后:', JSON.stringify(result.afterBold));
console.log('标题子菜单:', JSON.stringify(result.subItems));
console.log('设成二级后:', JSON.stringify(result.afterH2));
console.log('点完菜单关闭:', result.menuClosed);
ws.close();
