/**
 * 真机往返：把 sample/*.md 逐个送进编辑器（WebView2 里真跑），
 * 再取回 markdown 与原文逐字节比对。
 * 用法：node tests/roundtrip-in-app.mjs [目录]
 */
import { spawn, execSync } from 'node:child_process';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';
import WebSocket from 'ws';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9224;
const dir = process.argv[2] || path.join(ROOT, 'sample');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const alive = async () => { try { await fetch('http://127.0.0.1:' + PORT + '/json/version'); return true; } catch { return false; } };
if (await alive()) {
  try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch {}
  for (let i = 0; i < 40 && (await alive()); i++) await sleep(250);
}

const app = spawn(EXE, [], {
  env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: '--remote-debugging-port=' + PORT },
  stdio: 'ignore',
});

async function findPage() {
  for (let i = 0; i < 80; i++) {
    try {
      const list = await (await fetch('http://127.0.0.1:' + PORT + '/json/list')).json();
      const page = (list || []).find((t) => t.type === 'page' && /mw\.localhost/.test(t.url || ''));
      if (page) return page;
    } catch {}
    await sleep(250);
  }
  throw new Error('没等到编辑器页面');
}

const page = await findPage();
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
let seq = 0;
const pending = new Map();
ws.on('message', (buf) => {
  const m = JSON.parse(buf.toString());
  if (m.id && pending.has(m.id)) {
    const p = pending.get(m.id); pending.delete(m.id);
    m.error ? p.reject(new Error(JSON.stringify(m.error))) : p.resolve(m.result);
  }
});
const send = (method, params = {}) => new Promise((res, rej) => {
  const id = ++seq; pending.set(id, { resolve: res, reject: rej });
  ws.send(JSON.stringify({ id, method, params }));
});
const evaluate = async (expr) => {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails.exception));
  return r.result.value;
};

await send('Runtime.enable');
for (let i = 0; i < 40; i++) {
  const ok = await evaluate('!!(window.MW && window.MW.toMarkdown)');
  if (ok) break;
  await sleep(250);
}

const files = fs.readdirSync(dir).filter((f) => f.endsWith('.md'));
let bad = 0;
for (const f of files) {
  const src = fs.readFileSync(path.join(dir, f), 'utf8');
  const out = await evaluate(`(() => { window.MW.loadText(${JSON.stringify(src)}); return window.MW.toMarkdown(); })()`);
  if (out === src) { console.log('ok   ' + f); continue; }
  bad++;
  console.log('DIFF ' + f);
  const a = src.split('\n'); const b = String(out).split('\n');
  let shown = 0;
  for (let i = 0; i < Math.max(a.length, b.length) && shown < 8; i++) {
    if (a[i] !== b[i]) {
      console.log(`   ${i + 1} 原 ${JSON.stringify(a[i])}`);
      console.log(`   ${i + 1} 新 ${JSON.stringify(b[i])}`);
      shown++;
    }
  }
}
console.log(bad ? `\n${bad}/${files.length} 个文件有差异` : `\n${files.length} 个文件逐字节一致（真机）`);
ws.close();
app.kill();
process.exit(bad ? 1 : 0);
