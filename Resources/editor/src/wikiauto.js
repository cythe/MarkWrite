import { Plugin, PluginKey } from 'prosemirror-state';
import { schema } from './schema.js';

/**
 * [[ 自动补全。
 *
 * 用户敲到 `[[` 之后（光标前是 `[[` + 不含括号/换行的查询串）就弹候选列表，
 * 数据来自宿主（当前目录里所有 .md 的名字），↑↓ 选、Enter/Tab 插入、Esc 关掉。
 *
 * 插入的是 schema 里的 wikilink 节点，所以插完立刻就是渲染态、序列化也是 `[[名字]]`；
 * 不要插纯文本 `[[名字]]` —— 那样得等切一次模式才被解析成节点（和宿主菜单插入那次的坑同源）。
 */

const WIKI_KEY = new PluginKey('wikiauto');

let candidates = [];
let panel = null;
let rows = [];
let active = 0;
let trigger = null; // { from, to, query }

/** 宿主发来候选（[{ name, dir }]，name 不含扩展名） */
export function setWikiCandidates(list) {
  candidates = Array.isArray(list) ? list.filter((x) => x && x.name) : [];
}

function rank(query) {
  const q = query.trim().toLowerCase();
  const out = [];
  for (const c of candidates) {
    const n = c.name.toLowerCase();
    if (!q) { out.push(c); continue; }
    if (n.startsWith(q)) out.push(c);
    else if (n.includes(q)) out.push(c);
  }
  out.sort((a, b) => a.name.localeCompare(b.name));
  return out.slice(0, 8);
}

function destroyPanel() {
  if (panel) panel.remove();
  panel = null;
  rows = [];
  active = 0;
  trigger = null;
}

/** 光标前面是不是 `[[查询` */
function detectTrigger(state) {
  const { $from, empty } = state.selection;
  if (!empty) return null;
  const parent = $from.parent;
  if (!parent.isTextblock) return null;
  const before = parent.textBetween(0, $from.parentOffset, undefined, '\ufffc');
  const m = /\[\[([^\[\]\n]*)$/.exec(before);
  if (!m) return null;
  // 反斜杠转义过的 [[ 不触发
  const idx = before.lastIndexOf('[[');
  if (idx > 0 && before[idx - 1] === '\\') return null;
  const from = $from.pos - (before.length - idx);
  return { from, to: $from.pos, query: m[1] };
}

function renderPanel(view, pos) {
  if (!panel) {
    panel = document.createElement('div');
    panel.className = 'wiki-pop';
    document.body.appendChild(panel);
  }
  panel.innerHTML = '';
  rows = [];
  const list = rank(trigger.query);
  if (!list.length) {
    const empty = document.createElement('div');
    empty.className = 'wiki-pop-empty';
    empty.textContent = '没有匹配的笔记';
    panel.appendChild(empty);
  } else {
    active = Math.min(active, list.length - 1);
    list.forEach((c, i) => {
      const row = document.createElement('div');
      row.className = 'wiki-pop-item' + (i === active ? ' active' : '');
      const name = document.createElement('span');
      name.className = 'wiki-pop-name';
      name.textContent = c.name;
      row.appendChild(name);
      if (c.dir) {
        const dir = document.createElement('span');
        dir.className = 'wiki-pop-dir';
        dir.textContent = c.dir;
        row.appendChild(dir);
      }
      row.addEventListener('mousedown', (e) => {
        e.preventDefault();
        e.stopPropagation();
        insert(view, c.name);
      });
      panel.appendChild(row);
      rows.push({ el: row, cast: c });
    });
    panel.dataset.count = String(list.length);
  }

  // 定位：优先贴光标，其次贴行首；越界夹住
  let coords = null;
  try { coords = view.coordsAtPos(pos); } catch (e) { coords = null; }
  const r = panel.getBoundingClientRect();
  const x = coords ? coords.left : 40;
  const y = coords ? coords.bottom + 4 : 80;
  panel.style.left = Math.max(8, Math.min(x, window.innerWidth - r.width - 8)) + 'px';
  panel.style.top = Math.max(8, Math.min(y, window.innerHeight - r.height - 8)) + 'px';
}

function insert(view, name) {
  if (!trigger) return;
  const { from, to } = trigger;
  const node = schema.nodes.wikilink.create({ target: name, alias: null, anchor: null });
  const tr = view.state.tr.replaceWith(from, to, node);
  destroyPanel();
  view.dispatch(tr.scrollIntoView());
  view.focus();
}

function sync(view) {
  const t = detectTrigger(view.state);
  if (!t) { destroyPanel(); return; }
  const changed = !trigger || trigger.from !== t.from || trigger.query !== t.query;
  trigger = t;
  if (changed) active = 0;
  renderPanel(view, t.from);
}

export function installWikiAutocomplete() {
  const plugin = new Plugin({
    key: WIKI_KEY,
    props: {
      handleKeyDown(v, e) {
        if (!panel || !trigger) return false;
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
          if (!rows.length) return true;
          active = (active + (e.key === 'ArrowDown' ? 1 : rows.length - 1)) % rows.length;
          rows.forEach((r, i) => r.el.classList.toggle('active', i === active));
          return true;
        }
        if (e.key === 'Enter' || e.key === 'Tab') {
          if (!rows.length) return false; // 没有候选就正常回车
          e.preventDefault();
          insert(v, rows[active].cast.name);
          return true;
        }
        if (e.key === 'Escape') { destroyPanel(); return true; }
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
