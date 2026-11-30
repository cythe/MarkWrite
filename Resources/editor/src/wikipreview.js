/*
 * 双链悬停预览：鼠标停在 [[x]] / [[x#y]] 上 250ms，浮出目标笔记的开头几行；
 * 带锚点时显示那个标题下面的内容（宿主负责找文件和摘正文，页面只负责显示）。
 */

let seq = 0;
let hoverTimer = null;
let hideTimer = null;
let current = null;      // { id, el, target, anchor }
let panel = null;        // 显示中的面板
let pending = new Map(); // id -> 请求信息

function post(msg) {
  try { window.chrome.webview.postMessage(msg); } catch { }
}

function ensurePanel() {
  if (panel) return panel;
  panel = document.createElement('div');
  panel.className = 'wiki-prev';
  panel.addEventListener('mouseenter', () => clearTimeout(hideTimer));
  panel.addEventListener('mouseleave', () => scheduleHide());
  document.body.appendChild(panel);
  return panel;
}

function hide(immediate = false) {
  clearTimeout(hoverTimer);
  const p = panel;
  if (!p) return;
  if (immediate) {
    p.classList.remove('show');
    p.textContent = '';
    return;
  }
  scheduleHide();
}

function scheduleHide() {
  clearTimeout(hideTimer);
  hideTimer = setTimeout(() => {
    if (!panel) return;
    panel.classList.remove('show');
    setTimeout(() => { if (panel && !panel.classList.contains('show')) panel.textContent = ''; }, 120);
  }, 220);
}

function place(el) {
  const p = ensurePanel();
  const r = el.getBoundingClientRect();
  p.style.visibility = 'hidden';
  p.classList.add('show');
  // 先放上去量高度，再决定往下方还是上方弹
  const pr = p.getBoundingClientRect();
  const gap = 8;
  let top = r.bottom + gap;
  if (top + pr.height > window.innerHeight - 8) top = Math.max(8, r.top - gap - pr.height);
  let left = Math.min(r.left, window.innerWidth - pr.width - 12);
  left = Math.max(12, left);
  p.style.top = Math.round(top) + 'px';
  p.style.left = Math.round(left) + 'px';
  p.style.visibility = 'visible';
}

function render(el, msg) {
  const p = ensurePanel();
  p.textContent = '';

  const head = document.createElement('div');
  head.className = 'wiki-prev-head';
  head.textContent = msg.title + (msg.anchor ? '#' + msg.anchor : '');
  p.appendChild(head);

  const body = document.createElement('div');
  body.className = 'wiki-prev-body';
  if (msg.missing) {
    body.classList.add('muted');
    body.textContent = '还没有这篇笔记（点一下可以新建）';
  } else if (!msg.body || !msg.body.trim()) {
    body.classList.add('muted');
    body.textContent = msg.anchor ? '这个标题下面还没有内容' : '这篇笔记还是空的';
  } else {
    body.textContent = msg.body;
  }
  p.appendChild(body);
  place(el);
}

const WIKI_SEL = '.wikilink';

function startHover(el) {
  const target = el.dataset.target || '';
  if (!target) return;
  const id = ++seq;
  current = { id, el, target, anchor: el.dataset.anchor || '' };
  pending.set(id, current);
  clearTimeout(hoverTimer);
  hoverTimer = setTimeout(() => {
    post({ type: 'wikiHover', id, target, anchor: current.anchor });
  }, 250);
}

document.addEventListener('mouseover', (e) => {
  const el = e.target && e.target.closest ? e.target.closest(WIKI_SEL) : null;
  if (!el) return;
  clearTimeout(hideTimer);
  if (current && current.el === el) return;
  startHover(el);
}, true);

document.addEventListener('mouseout', (e) => {
  const el = e.target && e.target.closest ? e.target.closest(WIKI_SEL) : null;
  if (!el) return;
  const to = e.relatedTarget;
  if (to && to.closest && to.closest('.wiki-prev')) return;   // 移到面板上：不关
  current = null;
  hide();
}, true);

// 滚动、按键、点击、切文档都收起来
window.addEventListener('scroll', () => hide(true), true);
window.addEventListener('keydown', (e) => { if (e.key === 'Escape') hide(true); }, true);
document.addEventListener('mousedown', () => hide(true), true);

const host = window.chrome && window.chrome.webview;
if (host && host.addEventListener) host.addEventListener('message', (e) => {
  const msg = typeof e.data === 'string' ? JSON.parse(e.data) : e.data;
  if (!msg || msg.type !== 'wikiPreview') return;
  const req = pending.get(msg.id);
  if (!req) return;
  pending.delete(msg.id);
  // 回来的太晚（鼠标已经移开）就别弹了
  if (!current || current.id !== msg.id) return;
  render(req.el, msg);
});

export function hideWikiPreview() { hide(true); }
