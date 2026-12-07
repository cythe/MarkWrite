/**
 * 实机点击复现器：用 WebView2 的远程调试端口，真的用鼠标事件点一下编辑器，
 * 把"按下 / 松开"两个时刻的光标位置打出来。
 *
 * 为什么需要它：光标类问题（点完跑位、按方向键失焦、光标闪跳）几乎都是 WebView2
 * 的真实布局和 DOM 选区语义造成的，jsdom 里全是绿的、真机上必现。这个脚本能拿到
 * 真机现场，不用靠猜。
 *
 * 用法（在 tests/ 下执行，和 jsdom 测试放一起，共用 node_modules）：
 *   node cdp-click-repro.mjs <md 文件> [目标文字] [横向偏移列表]
 *   例：node cdp-click-repro.mjs "C:/tmp/a.md" task1 0,20,60
 *
 *   FIRST=item2 node cdp-click-repro.mjs a.md task1 20
 *     —— 先点一下 item2 让它成为当前单元，再点 task1（换项路径才暴露问题）
 *
 * 依赖：npm i ws
 * 注意：会真的把 MarkWrite 窗口开起来（用户桌面上能看到），跑完自动关闭。
 */
import { spawn, execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import fs from 'node:fs';
import WebSocket from 'ws';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');
const EXE = process.env.MW_EXE || path.join(ROOT, 'bin', 'Release', 'net10.0-windows', 'MarkWrite.exe');
const PORT = 9223;

const mdFile = process.argv[2];
const target = process.argv[3] || 'task1';
const dxs = (process.argv[4] || '0').split(',').map(Number);
if (!mdFile) {
  console.error('用法: node tools/cdp-click-repro.mjs <md 文件> [目标文字] [dx1,dx2]');
  process.exit(2);
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function findPage() {
  let last = null;
  for (let i = 0; i < 60; i++) {
    try {
      const r = await fetch('http://127.0.0.1:' + PORT + '/json/list');
      const list = await r.json();
      last = list;
      const page = (list || []).find((t) => t.type === 'page' && /mw\.localhost/.test(t.url || ''));
      if (page) return page;
    } catch (e) { /* 端口还没起来 */ }
    await sleep(250);
  }
  throw new Error('没等到编辑器页面: ' + JSON.stringify(last));
}

// 端口被上一次跑残留的进程占着时会连到旧页面，先清干净再起
async function portAlive() {
  try { await fetch('http://127.0.0.1:' + PORT + '/json/version'); return true; } catch (e) { return false; }
}
if (await portAlive()) {
  try { execSync('taskkill /IM MarkWrite.exe /F', { stdio: 'ignore' }); } catch (e) { /* ignore */ }
  for (let i = 0; i < 40 && (await portAlive()); i++) await sleep(250);
}

const app = spawn(EXE, [mdFile], {
  env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: '--remote-debugging-port=' + PORT },
  stdio: 'ignore',
});

let ws = null;
let seq = 0;
const pending = new Map();
const logs = [];

function send(method, params = {}) {
  return new Promise((resolve, reject) => {
    const mid = ++seq;
    pending.set(mid, { resolve, reject });
    ws.send(JSON.stringify({ id: mid, method, params }));
  });
}

async function evaluate(expr) {
  const r = await send('Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
  if (r.exceptionDetails) return { __error: JSON.stringify(r.exceptionDetails.exception) };
  return r.result.value;
}

async function mouseAt(x, y) {
  for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased']) {
    await send('Input.dispatchMouseEvent', {
      type, x, y, button: 'left',
      buttons: type === 'mousePressed' ? 1 : 0,
      clickCount: 1, pointerType: 'mouse',
    });
    if (type === 'mousePressed') await sleep(120);
  }
  await sleep(260);
}

const WHERE = `(() => {
  const sel = getSelection();
  const a = sel.anchorNode;
  const el = a && (a.nodeType === 1 ? a : a.parentElement);
  const li = el && el.closest ? el.closest('li') : null;
  return {
    li: li ? li.textContent.replace(/\\u200b/g, '').trim() : null,
    anchor: a ? (a.nodeType === 3 ? JSON.stringify(a.nodeValue) : a.nodeName) : 'none',
    off: sel.anchorOffset,
    unitSrc: [...document.querySelectorAll('#editor .unit-src')].map((e) => e.textContent.replace(/\\u200b/g, '').trim()),
    render: document.querySelectorAll('#editor [data-render="1"]').length
  };
})()`;

// 目标可以是一个 li，也可以是块里的正文（段落 / 标题）
const BOX = (want) => `(() => {
  const norm = (t) => String(t || '').replace(/\\u200b/g, '').trim();
  const want = ${JSON.stringify(want)};
  // 段落/标题的正文可能是直接挂在 .blk 下的文本节点，元素选择器匹配不到，退回按块匹配
  const cands = [...document.querySelectorAll('#editor li, #editor p, #editor h1, #editor h2, #editor h3, #editor td, #editor th, #editor .blk > *')];
  let el = cands.find((e) => norm(e.textContent) === want);
  // 找不到精确匹配时按前缀找（多行项的第一行，比如 "b" / "b<br>zhengwen"），
  // 这时光标放在第一个文本节点的末尾，也就是第一行行尾
  let prefix = false;
  if (!el) {
    el = cands.find((e) => norm(e.textContent).indexOf(want) === 0);
    prefix = !!el;
  }
  if (!el) el = [...document.querySelectorAll('#editor > .blk, #editor .ProseMirror > *')].find((b) => norm(b.textContent) === want);
  if (!el) return null;
  let last = null, n;
  const walk = document.createTreeWalker(el, 4, null, false);
  while ((n = walk.nextNode())) { if (prefix) { last = n; break; } last = n; }
  const r = document.createRange();
  if (last) r.setStart(last, last.nodeValue.length); else r.setStart(el, el.childNodes.length);
  r.collapse(true);
  const rc = r.getBoundingClientRect();
  const lr = el.getBoundingClientRect();
  return { x: rc.left, y: rc.top + rc.height / 2, right: lr.right, html: el.outerHTML };
})()`;

/* ------------------------------------------------------------------ 断点追踪
 * TRACE=caretAt,enterUnit 时，在页面脚本里按函数名下断点：每次命中就打印调用链再继续。
 * 不用改文件、也不受 WebView2 资源缓存影响（改部署目录的 js 有时会被缓存住，别信）。
 */
async function traceFunctions(names) {
  const scripts = [];
  wsInvoke = true;
  ws.on('message', (buf) => {
    const msg = JSON.parse(buf.toString());
    if (msg.method === 'Debugger.scriptParsed') scripts.push(msg.params);
    if (msg.method === 'Debugger.paused') {
      const frames = msg.params.callFrames || [];
      const head = frames[0] && frames[0].functionName ? frames[0].functionName : '(anon)';
      const chain = frames.slice(1, 4).map((f) => (f.functionName || '(anon)') + '@' + (f.location.lineNumber + 1)).join(' <- ');
      console.log('  [trace] ' + head + '  <-  ' + chain);
      send('Debugger.resume').catch(() => {});
    }
  });
  await send('Debugger.enable');
  await sleep(300);
  for (const name of names) {
    const sc = scripts.find((x) => /editor\.js/.test(x.url));
    if (!sc) continue;
    const src = await send('Debugger.getScriptSource', { scriptId: sc.scriptId });
    const lines = src.scriptSource.split(String.fromCharCode(10));
    const idx = lines.findIndex((l) => l.indexOf('function ' + name + '(') >= 0);
    if (idx < 0) { console.log('  [trace] 找不到函数 ' + name); continue; }
    await send('Debugger.setBreakpointByUrl', {
      url: sc.url, lineNumber: idx, columnNumber: 0,
      condition: process.env.TRACE_COND || undefined,
    });
    console.log('  [trace] 已下断点 ' + name + ' @' + (idx + 1));
  }
}
let wsInvoke = false;

(async () => {
  const page = await findPage();
  ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
  await new Promise((r) => ws.on('open', r));
  ws.on('message', (buf) => {
    const msg = JSON.parse(buf.toString());
    if (msg.id && pending.has(msg.id)) {
      const p = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) p.reject(new Error(JSON.stringify(msg.error)));
      else p.resolve(msg.result);
      return;
    }
    if (msg.method === 'Runtime.exceptionThrown' || msg.method === 'Runtime.consoleAPICalled') {
      const d = msg.params;
      const line = msg.method === 'Runtime.exceptionThrown'
        ? 'EXC ' + JSON.stringify(d.exceptionDetails.exception && d.exceptionDetails.exception.description)
        : String(d.type).toUpperCase() + ' ' + d.args.map((a) => (a.value !== undefined ? a.value : a.description)).join(' ');
      logs.push(line);
      if (process.env.SHOWLOG) console.log('  [page] ' + line);
    }
  });
  await send('Runtime.enable');
  await sleep(900);
  if (process.env.TRACE) await traceFunctions(process.env.TRACE.split(',').map((x) => x.trim()));

  const lis = await evaluate(`[...document.querySelectorAll('#editor li')].map((l) => l.textContent.replace(/\\u200b/g, '').trim())`);
  console.log('li:', [].concat(lis).join(' | '));

  // CARET_TEXT=<文字> 直接把 PM 光标放到"文本等于它"的那个节点末尾（不靠坐标点击）
  if (process.env.CARET_TEXT) {
    const done = await evaluate(`(() => {
      const want = ${JSON.stringify(process.env.CARET_TEXT)};
      const v = window.MW.view();
      const root = v.dom;
      const walk = document.createTreeWalker(root, 4, null, false);
      let n;
      while ((n = walk.nextNode())) {
        if (n.nodeValue === want) {
          const pos = v.posAtDOM(n, n.nodeValue.length);
          const { TextSelection } = window.MW.pm;
          v.dispatch(v.state.tr.setSelection(TextSelection.create(v.state.doc, pos)));
          v.focus();
          return true;
        }
      }
      return false;
    })()`);
    console.log('  CARET_TEXT ' + process.env.CARET_TEXT + ' → ' + done);
    await sleep(150);
  }

  // SCROLL=<px> 先把页面滚过去（目标在可视区外时，按坐标点击会落空）
  if (process.env.SCROLL) {
    await evaluate(`window.scrollTo(0, ${+process.env.SCROLL})`);
    await sleep(400);
  }

  // FIRST 支持点一串（逗号分隔），按顺序点，模拟"点了几处之后再来点目标"
  if (process.env.FIRST) {
    for (const name of process.env.FIRST.split(',').map((x) => x.trim()).filter(Boolean)) {
      const fb = await evaluate(BOX(name));
      if (!fb) { console.log('先点 ' + name + ' → 找不到'); continue; }
      await mouseAt(fb.x + 2, fb.y);
      console.log('先点 ' + name + ' →', JSON.stringify(await evaluate(WHERE)));
    }
  }

  const box = process.env.NOCLICK ? null : await evaluate(BOX(target));
  if (process.env.DEBUG_BOX) {
    console.log('BOX 原始返回:', JSON.stringify(box));
    console.log('块文本:', JSON.stringify(await evaluate(`[...document.querySelectorAll('#editor > .blk')].map((b) => b.textContent)`)));
  }
  if (!box && !process.env.NOCLICK) {
    const dump = await evaluate(`[...document.querySelectorAll('#editor > .blk')].map((b) => (b.dataset.type || '?') + ' :: ' + b.innerHTML.replace(/\u200b/g, '·').slice(0, 160))`);
    console.log('块结构:');
    for (const line of [].concat(dump || [])) console.log('  ' + line);
    throw new Error('找不到点击目标: ' + target);
  }
  if (box) console.log('目标文字末尾 x=' + Math.round(box.x) + ' y=' + Math.round(box.y) + '  li 右边界=' + Math.round(box.right));
  if (box) console.log('目标 li:', box.html);

  for (const dx of (process.env.NOCLICK ? [] : dxs)) {
    const x = box.x + dx;
    const yy = box.y + (Number(process.env.DY) || 0);
    if (process.env.CLICK_DEBUG) {
      const under = await evaluate(`(() => { const el = document.elementFromPoint(${Math.round(x)}, ${Math.round(yy)}); return el ? el.tagName + '.' + el.className + ':' + String(el.textContent).slice(0, 14) : 'null'; })()`);
      console.log('  坐标下元素: ' + under + '  (x=' + Math.round(x) + ' y=' + Math.round(box.y) + ')');
    }
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y: yy, button: 'none', buttons: 0, pointerType: 'mouse' });
    await send('Input.dispatchMouseEvent', { type: 'mousePressed', x, y: yy, button: 'left', buttons: 1, clickCount: 1, pointerType: 'mouse' });
    await sleep(120);
    const down = await evaluate(WHERE);
    await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x, y: yy, button: 'left', buttons: 0, clickCount: 1, pointerType: 'mouse' });
    await sleep(260);
    const up = await evaluate(WHERE);
    console.log('dx=' + String(dx).padStart(3) + ' x=' + Math.round(x)
      + '\n   按下 ' + JSON.stringify(down)
      + '\n   松开 ' + JSON.stringify(up));
  }

  // CLICK_SEL=<css 选择器> 直接点某个元素的中心（点勾选框、点按钮用）
  if (process.env.CLICK_SEL) {
    const rc = await evaluate(`(() => {
      const el = document.querySelector(${JSON.stringify(process.env.CLICK_SEL)});
      if (!el) return null;
      const r = el.getBoundingClientRect();
      return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
    })()`);
    if (rc) {
      for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased']) {
        await send('Input.dispatchMouseEvent', {
          type, x: rc.x, y: rc.y, button: 'left',
          buttons: type === 'mousePressed' ? 1 : 0, clickCount: 1, pointerType: 'mouse',
        });
      }
      await sleep(250);
      console.log('  点了 ' + process.env.CLICK_SEL + ' → ' + JSON.stringify(await evaluate(WHERE)));
    } else {
      console.log('  (找不到 ' + process.env.CLICK_SEL + ')');
    }
  }

  // KEYS=Enter,Tab,... 点完之后按键；text:xxx 插入文字
  if (process.env.KEYS) {
    const KEYMAP = { Enter: 13, Tab: 9, Backspace: 8, Escape: 27, ArrowDown: 40, ArrowUp: 38, ArrowRight: 39, ArrowLeft: 37 };
    for (const k of process.env.KEYS.split(',').map((x) => x.trim()).filter(Boolean)) {
      if (k.startsWith('text:')) {
        await send('Input.insertText', { text: k.slice(5) });
      } else {
        // 支持 Ctrl-/Shift- 前缀，例如 Ctrl-a、Ctrl-b、Shift-Tab
        const parts = k.split('-');
        let mods = 0;
        let key = k;
        if (parts.length > 1) {
          const mod = parts.slice(0, -1).map((x) => x.toLowerCase());
          key = parts[parts.length - 1];
          if (mod.includes('ctrl')) mods |= 2;
          if (mod.includes('shift')) mods |= 8;
          if (mod.includes('alt')) mods |= 1;
        }
        const code = KEYMAP[key] || (key.length === 1 ? key.toUpperCase().charCodeAt(0) : 0);
        for (const type of ['keyDown', 'keyUp']) {
          await send('Input.dispatchKeyEvent', {
            type, key: mods & 2 ? key : key, code: 'Key' + key.toUpperCase(),
            windowsVirtualKeyCode: code, nativeVirtualKeyCode: code,
            modifiers: mods, text: mods ? undefined : (key.length === 1 ? key : undefined),
          });
        }
      }
      await sleep(240);
      const st = await evaluate(`[...document.querySelectorAll('#editor > .blk')].map((b) => (b.dataset.type || '?') + ':' + b.textContent.slice(0, 22))`);
      console.log('  [' + k + '] ' + JSON.stringify([].concat(st)));
      console.log('        光标 ' + JSON.stringify(await evaluate(WHERE)));
    }
  }

  // PASTE=<文件> 在当前光标处派发一次粘贴（内容取自文件），并分几个时间点看渲染
  if (process.env.PASTE) {
    const text = fs.readFileSync(process.env.PASTE, 'utf8');
    const t0 = Date.now();
    const snap = () => evaluate(`[...document.querySelectorAll('#editor > .blk')].map((b) => (b.dataset.type || '?') + '|' + b.dataset.state + '|' + b.innerHTML.slice(0, 60))`);
    await evaluate(`(() => {
      const dt = new DataTransfer();
      dt.setData('text/plain', ${JSON.stringify(text)});
      const ev = new ClipboardEvent('paste', { clipboardData: dt, bubbles: true, cancelable: true });
      // ProseMirror 的 contenteditable 在挂载点里面那一层，粘贴要派发到它上面
      const root = document.getElementById('editor');
      const target = root.querySelector('[contenteditable]') || root;
      target.dispatchEvent(ev);
      return true;
    })()`);
    for (const wait of [0, 60, 200, 600]) {
      if (wait) await sleep(wait);
      console.log('  +' + (Date.now() - t0) + 'ms 块=' + JSON.stringify([].concat(await snap())));
    }
  }

  // DUMP=1 打印每个块的 HTML 片段和列表的内联缩进
  if (process.env.DUMP) {
    const d = await evaluate(`[...document.querySelectorAll('#editor > .blk')].map((b) => {
      const lists = [...b.querySelectorAll('ul, ol')].map((l) => l.tagName + ':' + (l.style.paddingLeft || '-'));
      return (b.dataset.type || '?') + ' blkPad=' + (b.style.paddingLeft || '-') + ' [' + lists.join(',') + '] ' + b.innerHTML.slice(0, 120);
    })`);
    for (const line of [].concat(d || [])) console.log('  ' + line);
  }

  // MEASURE=文字1,文字2 打印这几处元素的左边界（比对缩进是否一致）
  if (process.env.MEASURE) {
    const want = process.env.MEASURE.split(',').map((x) => x.trim()).filter(Boolean);
    const rects = await evaluate(`(() => {
      const norm = (t) => String(t || '').replace(/\\u200b/g, '').trim();
      const out = {};
      for (const w of ${JSON.stringify(want)}) {
        const el = [...document.querySelectorAll('#editor li, #editor p, #editor td, #editor th, #editor > .blk')].find((e) => norm(e.textContent) === w);
        if (!el) { out[w] = null; continue; }
        const li = el.closest('li') || el;
        const r = li.getBoundingClientRect();
        out[w] = Math.round(r.left * 100) / 100;
      }
      return out;
    })()`);
    console.log('左边界(px):', JSON.stringify(rects));
  }

  console.log('markdown:\n' + (await evaluate('window.MW.toMarkdown()')));
  if (logs.length) console.log('页面日志:\n' + logs.slice(0, 20).join('\n'));

  ws.close();
  app.kill();
  await sleep(300);
})().catch(async (e) => {
  console.error('失败:', e.message);
  try { ws && ws.close(); } catch (_) {}
  try { app.kill(); } catch (_) {}
  process.exit(1);
});
