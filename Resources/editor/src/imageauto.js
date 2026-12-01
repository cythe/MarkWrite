import { Plugin, PluginKey, TextSelection } from 'prosemirror-state';
import { schema } from './schema.js';

/**
 * 图片路径补全。
 *
 * 场景 1/2（粘贴、拖入）走宿主落盘 + insertImage，和这里无关；
 * 场景 3（引用已有的图）靠这里：敲 `![` 时直接补成 `![]()` 并把光标放进括号里，
 * 同时弹出候选（当前笔记目录、assets/、<笔记名>.assets/ 里的图片），
 * ↑↓ 选、Enter/Tab 插入、Esc 关掉。插入的是 image 节点，插完立刻是渲染态。
 *
 * 也接管手打完整语法：`![alt](path)` 收尾就转成图片节点，不用切换模式才渲染。
 */

const IMG_KEY = new PluginKey('imageauto');

let candidates = [];
let panel = null;
let rows = [];
let active = 0;
let trigger = null; // { from, to, query, start }

export function setImageCandidates(list) {
  candidates = Array.isArray(list) ? list.filter((x) => x && x.rel) : [];
}

function rank(query) {
  const q = query.trim().toLowerCase().replace(/\\/g, '/');
  const base = q.split('/').pop();
  const out = [];
  for (const c of candidates) {
    const rel = c.rel.toLowerCase();
    const name = (c.name || '').toLowerCase();
    if (!q) out.push(c);
    else if (rel.startsWith(q)) out.push(c);
    else if (name.startsWith(base)) out.push(c);
    else if (rel.includes(q)) out.push(c);
  }
  out.sort((a, b) => {
    // 同名前缀优先，其次短路径（越是常用越短）
    const sa = a.rel.toLowerCase().startsWith(q) ? 0 : 1;
    const sb = b.rel.toLowerCase().startsWith(q) ? 0 : 1;
    if (sa !== sb) return sa - sb;
    return a.rel.length - b.rel.length || a.rel.localeCompare(b.rel);
  });
  return out.slice(0, 8);
}

function destroyPanel() {
  if (panel) panel.remove();
  panel = null;
  rows = [];
  active = 0;
  trigger = null;
}

/** 光标是不是在 `![alt](路径` 的路径部分 */
function detectTrigger(state) {
  const { $from, empty } = state.selection;
  if (!empty) return null;
  const parent = $from.parent;
  if (!parent.isTextblock) return null;
  const before = parent.textBetween(0, $from.parentOffset, undefined, '\ufffc');
  const m = /!\[([^\]\n]*)\]\(([^)\n]*)$/.exec(before);
  if (!m) return null;
  const start = before.length - m[0].length;
  return {
    start: $from.pos - before.length + start,   // `![` 的位置
    from: $from.pos - m[2].length,              // 路径片段的起点
    to: $from.pos,
    query: m[2],
    alt: m[1],
  };
}

function render(view, pos) {
  if (!panel) {
    panel = document.createElement('div');
    panel.className = 'wiki-pop img-pop';
    document.body.appendChild(panel);
  }
  panel.innerHTML = '';
  rows = [];
  const list = rank(trigger.query);
  if (!list.length) {
    const empty = document.createElement('div');
    empty.className = 'wiki-pop-empty';
    empty.textContent = candidates.length ? '没有匹配的图片' : '这个目录里还没有图片';
    panel.appendChild(empty);
  } else {
    active = Math.min(active, list.length - 1);
    list.forEach((c, i) => {
      const row = document.createElement('div');
      row.className = 'wiki-pop-item img-pop-item' + (i === active ? ' active' : '');
      const thumb = document.createElement('img');
      thumb.className = 'img-pop-thumb';
      thumb.src = c.url || '';
      thumb.loading = 'lazy';
      row.appendChild(thumb);
      const name = document.createElement('span');
      name.className = 'wiki-pop-name';
      name.textContent = c.rel;
      row.appendChild(name);
      if (c.size) {
        const size = document.createElement('span');
        size.className = 'wiki-pop-dir';
        size.textContent = c.size;
        row.appendChild(size);
      }
      row.addEventListener('mousedown', (e) => {
        e.preventDefault();
        e.stopPropagation();
        insert(view, c.rel);
      });
      panel.appendChild(row);
      rows.push({ el: row, cast: c });
    });
    panel.dataset.count = String(list.length);
  }

  let coords = null;
  try { coords = view.coordsAtPos(pos); } catch (e) { coords = null; }
  const r = panel.getBoundingClientRect();
  const x = coords ? coords.left : 40;
  const y = coords ? coords.bottom + 4 : 80;
  panel.style.left = Math.max(8, Math.min(x, window.innerWidth - r.width - 8)) + 'px';
  panel.style.top = Math.max(8, Math.min(y, window.innerHeight - r.height - 8)) + 'px';
}

/** 用图片节点替换整段 `![alt](路径` */
function insert(view, rel) {
  if (!trigger) return;
  const { start, to, alt } = trigger;
  let src = rel.replace(/\\/g, '/');
  if (alt) src = src; // 路径里不带空格转义，交给序列化
  const node = schema.nodes.image.create({ src, alt: alt || '', title: null });
  // 敲 ![ 时补出来的 `![]()` 里还有个右括号在光标后面，一起吃掉，
  // 否则插完会多出一个 `)`（序列化出来就是 ![](a.png))）
  var end = to;
  try {
    if (view.state.doc.textBetween(to, to + 1, '\n', '\ufffc') === ')') end = to + 1;
  } catch (e) { end = to; }
  destroyPanel();
  const tr = view.state.tr.replaceWith(start, end, node);
  view.dispatch(tr.scrollIntoView());
  view.focus();
}

function sync(view) {
  const t = detectTrigger(view.state);
  if (!t) { destroyPanel(); return; }
  const changed = !trigger || trigger.query !== t.query || trigger.start !== t.start;
  trigger = t;
  if (changed) active = 0;
  render(view, t.from);
}

export function installImageAutocomplete() {
  const plugin = new Plugin({
    key: IMG_KEY,
    props: {
      /** 敲 `![` 的第二个字符时补成 `![]()`，光标放进括号里等路径 */
      handleKeyDown(v, e) {
        if (panel && trigger) {
          if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            if (!rows.length) return true;
            active = (active + (e.key === 'ArrowDown' ? 1 : rows.length - 1)) % rows.length;
            rows.forEach((r, i) => r.el.classList.toggle('active', i === active));
            return true;
          }
          if (e.key === 'Enter' || e.key === 'Tab') {
            if (!rows.length) return false;
            e.preventDefault();
            insert(v, rows[active].cast.rel);
            return true;
          }
          if (e.key === 'Escape') { destroyPanel(); return true; }
        }
        if (e.key === '[' && !e.ctrlKey && !e.metaKey && !e.altKey) {
          const { $from, empty } = v.state.selection;
          if (!empty || !$from.parent.isTextblock) return false;
          const before = $from.parent.textBetween(0, $from.parentOffset, undefined, '\ufffc');
          if (!before.endsWith('!')) return false;
          e.preventDefault();
          const tr = v.state.tr.insertText('[]()', $from.pos);
          tr.setSelection(TextSelection.create(tr.doc, $from.pos + 3));
          v.dispatch(tr);
          return true;
        }
        return false;
      },
    },
    view: () => ({
      update(v, prev) {
        if (v.state.doc === prev.doc && v.state.selection.eq(prev.selection)) return;
        sync(v);
      },
      destroy: () => destroyPanel(),
    }),
  });
  return plugin;
}
