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

await send('Profiler.enable');
await send('Profiler.setSamplingInterval', { interval: 200 });
await send('Profiler.start');
// 模拟连续打字：40 次插入，中间留一点间隔让 change 管线也跑起来
for (let i = 0; i < 40; i++) {
  await ev(`(() => { const v = window.MW.view(); v.dispatch(v.state.tr.insertText("z", Math.min(5, v.state.doc.content.size - 1))); return 1; })()`);
  await sleep(60);
}
await sleep(600);
const { profile } = await send('Profiler.stop');
await send('Profiler.disable');

// 聚合 self time
const byId = new Map();
for (const n of profile.nodes) byId.set(n.id, n);
const self = new Map();
const dt = profile.timeDeltas || [];
for (let i = 0; i < profile.samples.length; i++) {
  const id = profile.samples[i];
  const d = dt[i] || 0;
  self.set(id, (self.get(id) || 0) + d);
}
const rows = [];
for (const [id, us] of self) {
  const n = byId.get(id);
  if (!n) continue;
  const cf = n.callFrame;
  const name = (cf.functionName || '(anonymous)') + ' @' + (cf.url || '').split('/').pop() + ':' + cf.lineNumber;
  rows.push([name, us / 1000]);
}
rows.sort((a, b) => b[1] - a[1]);
const total = rows.reduce((s, r) => s + r[1], 0);
console.log('总采样时间 ms:', Math.round(total));
for (const [name, ms] of rows.slice(0, 15)) console.log(ms.toFixed(1).padStart(8), name);
ws.close();
