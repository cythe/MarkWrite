/**
 * MarkWrite 编辑器入口（ProseMirror 版）
 *
 * 分工：
 *   - 文档模型 = ProseMirror doc，DOM 只是它的投影，光标/选区/撤销/输入法全交给库
 *   - markdown 进出全在 ./md.js（解析 markdown-it，序列化自己写，保证 4 空格缩进与原文一致）
 *   - 和宿主（C#）的协议保持不变：post({type:...}) / chrome.webview message
 */
import { EditorState, Plugin, TextSelection, AllSelection, NodeSelection } from 'prosemirror-state';
import { Slice, Fragment } from 'prosemirror-model';
import { Decoration, DecorationSet } from 'prosemirror-view';
import { tableEditing, goToNextCell, addRowAfter, addColumnAfter, deleteTable } from 'prosemirror-tables';
import { EditorView } from 'prosemirror-view';
import { keymap } from 'prosemirror-keymap';
import {
  baseKeymap, toggleMark, setBlockType, chainCommands, exitCode,
} from 'prosemirror-commands';
import { splitListItem, liftListItem, sinkListItem } from 'prosemirror-schema-list';
import { history, undo, redo } from 'prosemirror-history';
import { inputRules, wrappingInputRule, textblockTypeInputRule } from 'prosemirror-inputrules';
import { schema, isTask } from './schema.js';
import { parseMarkdown, serializeMarkdown, renderTableHTML, IND } from './md.js';

const editorEl = document.getElementById('editor');
const S = {
  docDir: '',
  trailingNewline: true,
  lastSent: '',
  theme: 'light',
};

/* ---------------- 和宿主通信 ---------------- */

const host = window.chrome && window.chrome.webview;
function post(msg) {
  if (host && host.postMessage) host.postMessage(msg);
}

/* ---------------- 视图 ---------------- */

function statsOf(doc) {
  const text = doc.textBetween(0, doc.content.size, '\n', '\n');
  const chars = text.replace(/\s/g, '').length;
  const lines = text.split('\n').length;
  // 中文按字算，英文按词算
  const words = (text.match(/[A-Za-z0-9_]+|[\u4e00-\u9fa5]/g) || []).length;
  return { chars, words, lines };
}

function outlineOf(doc) {
  const out = [];
  doc.forEach((node, offset) => {
    if (node.type.name === 'heading') {
      out.push({ level: node.attrs.level, text: node.textContent, pos: offset });
    }
  });
  return out;
}

/* 引用里按退格：只在"当前这一行"上去掉引用，不要把整个引用块都拆了。
   默认行为是 lift 整个 blockquote —— 第一行删掉后第二行也跟着没引用了。
   做法：在行首按退格时，把引用第一段按第一个硬换行切开，前半段变成引用外面的
   普通段落，后半段留在引用里。 */
function quoteBackspace(state, dispatch) {
  const { $from, empty } = state.selection;
  if (!empty || $from.parentOffset !== 0) return false;
  if ($from.parent.type.name !== 'paragraph') return false;
  let depth = -1;
  for (let d = $from.depth; d > 0; d--) {
    if ($from.node(d).type.name === 'blockquote') { depth = d; break; }
  }
  if (depth < 0 || $from.index(depth) !== 0) return false;

  const para = $from.parent;
  let brIndex = -1;
  for (let i = 0; i < para.childCount; i++) {
    if (para.child(i).type.name === 'hard_break') { brIndex = i; break; }
  }
  if (brIndex < 0) return false;         // 单行引用：交给默认（整体退出引用）

  if (dispatch) {
    // Fragment 没有 slice，用 cut；顺便把换行节点的起止偏移算出来
    let brFrom = 0, brTo = 0;
    para.forEach((child, offset, idx) => {
      if (idx === brIndex) { brFrom = offset; brTo = offset + child.nodeSize; }
    });
    const header = para.content.cut(0, brFrom);
    const bodyRest = para.content.cut(brTo);
    const quote = $from.node(depth);
    const pos = $from.before(depth);
    const rest = [];
    quote.forEach((child, _off, idx) => { if (idx > 0) rest.push(child); });
    const keptQuote = quote.type.create(quote.attrs,
      [schema.nodes.paragraph.create(null, bodyRest)].concat(rest));
    const nodes = [];
    if (header.size > 0) nodes.push(schema.nodes.paragraph.create(null, header));
    nodes.push(keptQuote);
    const tr = state.tr.replaceWith(pos, pos + quote.nodeSize, Fragment.fromArray(nodes));
    const inside = pos + (header.size > 0 ? header.size + 2 : 1);
    tr.setSelection(TextSelection.near(tr.doc.resolve(inside)));
    dispatch(tr.scrollIntoView());
  }
  return true;
};

function buildPlugins() {
  const listItem = schema.nodes.list_item;

  /* 项末尾回车：新建兄弟项，插在"这一项整棵子树之后"。
     prosemirror-schema-list 的 splitListItem 会把这一项后面的块（子列表）挪进新项，
     用户看到的就是"新建一项，下面的子列表被吞了"。光标不在末尾时交给 splitListItem。 */
  const newSiblingIfAtEnd = (state, dispatch) => {
    const { $from } = state.selection;
    let depth = -1;
    for (let d = $from.depth; d > 0; d--) {
      if ($from.node(d).type === listItem) { depth = d; break; }
    }
    if (depth < 0) return false;
    const item = $from.node(depth);
    if ($from.parent.type.name !== 'paragraph') return false;
    if ($from.parent.content.size === 0) return false;                    // 空项：交给 splitListItem 逐层外退
    if ($from.parentOffset !== $from.parent.content.size) return false;   // 不在段落末尾：正常拆分
    // 这一项后面还有别的块时，只有"全是子列表"才允许插到子树之后；
    // 如果后面还有段落（多段项），回车应该在光标处拆开，不能跳到项尾
    const idx = $from.index(depth);
    let onlySublists = true;
    for (let i = idx + 1; i < item.childCount; i++) {
      const t = item.child(i).type.name;
      if (t !== 'bullet_list' && t !== 'ordered_list' && t !== 'task_list') { onlySublists = false; break; }
    }
    if (!onlySublists) return false;
    if (dispatch) {
      const after = $from.after(depth);
      const fresh = listItem.create(
        { checked: item.attrs.checked == null ? null : false },
        schema.nodes.paragraph.create(),
      );
      const tr = state.tr.insert(after, fresh);
      tr.setSelection(TextSelection.near(tr.doc.resolve(after + 1)));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };

  /* 任务项里回车：接着来一个未勾选的任务项（Typora 同款） */
  const enterTask = (state, dispatch) => {
    const { $from } = state.selection;
    for (let d = $from.depth; d > 0; d--) {
      const node = $from.node(d);
      if (node.type === listItem && node.attrs.checked != null) {
        const atEnd = $from.parentOffset === $from.parent.content.size;
        if (atEnd) {
          const tr = state.tr;
          splitListItem(listItem)(state, (t) => { tr.step(t.steps[0]); });
          if (dispatch) {
            // 新项默认未勾选
            const $pos = tr.selection.$from;
            let itemPos = null;
            for (let dd = $pos.depth; dd > 0; dd--) {
              if ($pos.node(dd).type === listItem) { itemPos = $pos.before(dd); break; }
            }
            if (itemPos != null) tr.setNodeMarkup(itemPos, null, { checked: false });
            dispatch(tr.scrollIntoView());
          }
          return true;
        }
      }
    }
    return false;
  };


  const keys = {
    Enter: chainCommands(newSiblingIfAtEnd, enterTask, splitListItem(listItem), baseKeymap.Enter),
    'Shift-Enter': (state, dispatch) => {
      if (dispatch) dispatch(state.tr.replaceSelectionWith(schema.nodes.hard_break.create()).scrollIntoView());
      return true;
    },
    // 表格里 Tab 走下一个单元格（prosemirror-tables），列表里才是缩进
    Backspace: chainCommands(quoteBackspace, baseKeymap.Backspace),
    Tab: (state, dispatch) => {
      if (goToNextCell(1)(state, dispatch)) return true;
      return sinkListItem(listItem)(state, dispatch);
    },
    'Shift-Tab': (state, dispatch) => {
      if (goToNextCell(-1)(state, dispatch)) return true;
      return liftListItem(listItem)(state, dispatch);
    },
    'Mod-b': toggleMark(schema.marks.strong),
    'Mod-i': toggleMark(schema.marks.em),
    'Mod-Shift-x': toggleMark(schema.marks.strike),
    'Mod-e': toggleMark(schema.marks.code),
    'Mod-z': undo,
    'Mod-y': redo,
    'Mod-Shift-z': redo,
    'Mod-/': () => { toggleSource(); return true; },
    'Mod-a': (state, dispatch) => {
      // 用 AllSelection：直接 TextSelection.create(doc, 0, size) 的两个端点不在行内内容上，
      // 会报 "endpoint not pointing into a node with inline content"
      if (dispatch) dispatch(state.tr.setSelection(new AllSelection(state.doc)));
      return true;
    },
  };

  /* 输入规则：# 空格 → 标题、- 空格 → 列表（保持在 markdown 里手写的手感） */
  const rules = inputRules({
    rules: [
      textblockTypeInputRule(/^(#{1,6})\s$/, schema.nodes.heading, (m) => ({ level: m[1].length })),
      textblockTypeInputRule(/^```$/, schema.nodes.code_block),
      wrappingInputRule(/^\s*([-+*])\s$/, schema.nodes.bullet_list),
      wrappingInputRule(/^(\d+)\.\s$/, schema.nodes.ordered_list, (m) => ({ order: +m[1] })),
      wrappingInputRule(/^\s*>\s$/, schema.nodes.blockquote),
    ],
  });

  /* 点任务框：翻转 checked（不靠 DOM 结构判断，直接改属性） */
  const taskClick = new Plugin({
    props: {
      handleClick(view, pos, event) {
        const t = event.target;
        if (!t || t.tagName !== 'INPUT' || t.type !== 'checkbox') return false;
        const $pos = view.state.doc.resolve(pos);
        for (let d = $pos.depth; d > 0; d--) {
          const node = $pos.node(d);
          if (node.type === listItem && node.attrs.checked != null) {
            const itemPos = $pos.before(d);
            view.dispatch(view.state.tr.setNodeMarkup(itemPos, null, { checked: !node.attrs.checked }));
            return true;
          }
        }
        return false;
      },
    },
  });

  /* 标题左侧层级提示（H1..H6）：只在光标所在的那个标题上显示。
     旧版是靠给块加 .caret[data-hx] 做的，这里用 decoration 加同样的类名和属性 */
  const headingBadge = new Plugin({
    props: {
      decorations(state) {
        const { $from } = state.selection;
        for (let d = $from.depth; d > 0; d--) {
          const node = $from.node(d);
          if (node.type.name === 'heading') {
            const pos = $from.before(d);
            return DecorationSet.create(state.doc, [
              Decoration.node(pos, pos + node.nodeSize, {
                class: 'caret',
                'data-hx': 'H' + node.attrs.level,
              }),
            ]);
          }
        }
        return DecorationSet.empty;
      },
    },
  });

  /* 表格单元格点击：PM 的 posAtCoords 在单元格内边距上会返回
     {pos: 单元格内, inside: 行}，而 mousedown 用的是 inside，光标就跑到表格外面去了
     （现象：表格"点不进去/改不了"）。这里按"点击处的文本节点"重新算一次位置。 */
  const cellClick = new Plugin({
    props: {
      handleDOMEvents: {
        mousedown(view, event) {
          if (event.button !== 0 || event.shiftKey) return false;
          const t = event.target;
          if (!t || !t.closest) return false;
          const cell = t.closest('td, th');
          if (!cell || !view.dom.contains(cell)) return false;
          const r = document.caretRangeFromPoint
            ? document.caretRangeFromPoint(event.clientX, event.clientY)
            : null;
          let pos = null;
          try {
            if (r && cell.contains(r.startContainer)) pos = view.posAtDOM(r.startContainer, r.startOffset);
          } catch (e) { pos = null; }
          if (pos == null) pos = view.posAtCoords({ left: event.clientX, top: event.clientY })?.pos ?? null;
          if (pos == null) return false;
          const $pos = view.state.doc.resolve(pos);
          // 只有真的落在单元格里才接管，别抢别的地方的点击
          let inCell = false;
          for (let d = $pos.depth; d > 0; d--) {
            const n = $pos.node(d).type.name;
            if (n === 'table_cell' || n === 'table_header') { inCell = true; break; }
          }
          if (!inCell) return false;
          view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, pos)));
          view.focus();
          event.preventDefault();
          return true;
        },
      },
    },
  });

  return [rules, keymap(keys), keymap(baseKeymap), history(), taskClick, headingBadge, cellClick, tableEditing()];
}

/* ---------------- 代码块高亮（node view） ---------------- */

function codeView(node) {
  const pre = document.createElement('pre');
  const code = document.createElement('code');
  const lang = (node.attrs.params || '').trim().split(/\s+/)[0];
  if (lang) code.className = 'language-' + lang;
  code.textContent = node.textContent;
  pre.appendChild(code);
  const hl = window.hljs;
  if (hl && lang && hl.getLanguage && hl.getLanguage(lang)) {
    try { code.innerHTML = hl.highlight(node.textContent, { language: lang, ignoreIllegals: true }).value; } catch (e) { /* 高亮失败就纯文本 */ }
  }
  return { dom: pre };
}

/* 表格：节点里存的是 GFM 原文，这里渲染成真表格（只读，保证往返一字不改） */
function tableView(node) {
  const wrap = document.createElement('div');
  wrap.className = 'table-render';
  wrap.setAttribute('data-table-raw', '1');
  wrap.innerHTML = renderTableHTML(node.attrs.raw);
  return { dom: wrap };
}

const view = new EditorView(editorEl, {
  state: EditorState.create({
    doc: parseMarkdown(''),
    plugins: buildPlugins(),
  }),
  nodeViews: {
    code_block: (node) => codeView(node),
    // table_raw 只在"表格原文解析不出来"时兜底显示
    table_raw: (node) => tableView(node),
  },
  // 纯文本粘贴按 markdown 解析成块。这里不用 clipboardTextParser + replaceSelection：
  // PM 的 Fitter 会把"闭合切片"拆开，第一块的内容被并进当前段落（文本混进正文里）。
  // 自己按块边界插入，顺序和层级才不会被揉。
  handlePaste(view, event) {
    const cd = event.clipboardData;
    if (!cd) return false;
    const text = cd.getData('text/plain');
    if (!text) return false;
    if (cd.getData('text/html')) return false;      // 有 HTML 的粘贴交给默认逻辑
    const pasted = parseMarkdown(text);
    if (pasted.childCount === 0) return true;

    const first = pasted.firstChild;
    const inlineOnly = pasted.childCount === 1 && first.isTextblock && text.trim().indexOf(String.fromCharCode(10)) < 0;
    const { state } = view;
    const tr = state.tr;
    const { $from } = state.selection;

    if (inlineOnly) {
      tr.replaceSelection(new Slice(pasted.content, 1, 1));
    } else {
      // 光标不在段落边界上时先切开，让粘贴的块能落在整块的位置
      let pos = $from.pos;
      const atStart = $from.parentOffset === 0;
      const atEnd = $from.parentOffset === $from.parent.content.size;
      if (!atStart && !atEnd) {
        tr.split(pos);
        pos = tr.mapping.map(pos);
      }
      const nodes = [];
      pasted.forEach((n) => nodes.push(n));
      tr.insert(pos, nodes);
      tr.setSelection(TextSelection.near(tr.doc.resolve(pos + pasted.content.size)));
    }
    view.dispatch(tr.scrollIntoView());
    return true;
  },
  dispatchTransaction(tr) {
    const next = view.state.apply(tr);
    view.updateState(next);
    if (tr.docChanged || tr.selectionSet) scheduleSync();
  },
  handleClickOn(_, __, node) {
    if (node.type.name === 'table_raw') {
      post({ type: 'toast', text: '表格目前是只读的（下一步接可编辑表格）' });
    }
    return false;
  },
});

/* ---------------- 同步给宿主 ---------------- */

let syncTimer = null;
function scheduleSync() {
  if (syncTimer) return;
  syncTimer = setTimeout(() => {
    syncTimer = null;
    const md = currentMarkdown();
    if (md !== S.lastSent) {
      S.lastSent = md;
      post({ type: 'change', md, dirty: true });
    }
    post({ type: 'stats', stats: statsOf(view.state.doc) });
  }, 120);
}

function currentMarkdown() {
  return serializeMarkdown(view.state.doc, { trailingNewline: S.trailingNewline });
}

function setDoc(md) {
  S.trailingNewline = !md || md.endsWith('\n');
  const doc = parseMarkdown(md || '');
  const state = EditorState.create({ doc, plugins: buildPlugins() });
  view.updateState(state);
  S.lastSent = currentMarkdown();
  post({ type: 'stats', stats: statsOf(doc) });
  post({ type: 'outlineNow', outline: outlineOf(doc) });
  requestAnimationFrame(() => view.focus());
}

/* ---------------- 主题 / 字号 / 页宽 ---------------- */

function applyPrefs(m) {
  const root = document.documentElement;
  const theme = (m.theme || S.theme || 'github').toLowerCase();
  S.theme = theme;
  root.setAttribute('data-theme', theme);
  root.classList.toggle('dark', theme === 'night');
  if (m.fontSize) root.style.setProperty('--font-size', m.fontSize + 'px');
  if (m.pageWidth) root.style.setProperty('--page-width', m.pageWidth + 'px');
  if (m.bookFont) root.style.setProperty('--font-body', `"${m.bookFont}", "Microsoft YaHei", sans-serif`);
  if (m.codeFont) root.style.setProperty('--font-mono', `"${m.codeFont}", Consolas, monospace`);
}

/* ---------------- 源码视图 ----------------
   所见即所得和源码之间切换：进源码时把当前 markdown 灌进 textarea，
   切回来时重新解析。两边都以"文本"为交接点，不需要两套模型。 */

let sourceEl = null;
function ensureSourceEl() {
  if (sourceEl) return sourceEl;
  sourceEl = document.createElement('textarea');
  sourceEl.id = 'source';
  sourceEl.spellcheck = false;
  sourceEl.addEventListener('keydown', (e) => {
    if (e.key === 'Tab') {
      e.preventDefault();
      const el = sourceEl;
      const p0 = el.selectionStart;
      el.setRangeText('    ', p0, el.selectionEnd, 'end');
    } else if (e.key === 'Escape' || ((e.ctrlKey || e.metaKey) && e.key === '/')) {
      e.preventDefault();
      toggleSource();
    }
  });
  document.body.appendChild(sourceEl);
  return sourceEl;
}

function inSourceMode() {
  return document.documentElement.getAttribute('data-mode') === 'source';
}

/* 切换时保住阅读位置：按"滚动比例"换算，两边的排版差异不会让人迷路 */
function scrollRatioOf(el) {
  const max = Math.max(1, el.scrollHeight - el.clientHeight);
  return el.scrollTop / max;
}
function applyScrollRatio(el, ratio) {
  const max = Math.max(0, el.scrollHeight - el.clientHeight);
  el.scrollTop = max * ratio;
}

function toggleSource() {
  const root = document.documentElement;
  if (!inSourceMode()) {
    const ratio = scrollRatioOf(document.scrollingElement || document.documentElement);
    ensureSourceEl().value = currentMarkdown();
    root.setAttribute('data-mode', 'source');
    sourceEl.focus();
    sourceEl.scrollTop = 0;
    applyScrollRatio(sourceEl, ratio);
    post({ type: 'mode', mode: 'source' });
  } else {
    const ratio = scrollRatioOf(sourceEl);
    const text = sourceEl.value;
    root.setAttribute('data-mode', 'wysiwyg');
    setDoc(text);
    applyScrollRatio(document.scrollingElement || document.documentElement, ratio);
    post({ type: 'mode', mode: 'wysiwyg' });
    post({ type: 'change', md: currentMarkdown(), dirty: true });
  }
}

/* ---------------- 宿主 → 页面 ---------------- */

function onHost(msg) {
  const m = typeof msg === 'string' ? JSON.parse(msg) : msg;
  if (!m || !m.cmd) return;
  switch (m.cmd) {
    case 'load':
      S.docDir = m.docDir || '';
      setDoc(m.md || '');
      break;
    case 'getContent':
      post({ type: 'content', md: currentMarkdown() });
      break;
    case 'exec':
      if (m.op === 'undo') undo(view.state, view.dispatch);
      else if (m.op === 'redo') redo(view.state, view.dispatch);
      else if (m.op === 'selectAll') {
        view.dispatch(view.state.tr.setSelection(new AllSelection(view.state.doc)));
      }
      break;
    case 'format': {
      const map = { '**': 'strong', '*': 'em', '~~': 'strike', '`': 'code' };
      const mark = schema.marks[map[m.mark]];
      if (mark) toggleMark(mark)(view.state, view.dispatch);
      break;
    }
    case 'insert':
      if (m.text) {
        view.dispatch(view.state.tr.insertText(m.text));
        view.focus();
      }
      break;
    case 'insertImage': {
      const src = m.path ? (m.path.startsWith('http') || m.path.startsWith('data:') ? m.path : m.path) : '';
      if (src) {
        const node = schema.nodes.image.create({ src, alt: '', title: null });
        view.dispatch(view.state.tr.replaceSelectionWith(node));
        view.focus();
      }
      break;
    }
    case 'setPrefs':
    case 'setTheme': {
      applyPrefs(m);
      break;
    }
    case 'toggleSource':
      toggleSource();
      break;
    case 'printMode':
      document.body.classList.toggle('print', !!m.on);
      break;
    case 'gotoBlock':
      break;
    default:
      break;
  }
}

if (host && host.addEventListener) host.addEventListener('message', (e) => onHost(e.data));

/* ---------------- 滚动比例（多标签恢复位置用） ---------------- */

const scroller = document.scrollingElement || document.documentElement;
let scrollTimer = null;
window.addEventListener('scroll', () => {
  if (scrollTimer) return;
  scrollTimer = setTimeout(() => {
    scrollTimer = null;
    const max = Math.max(1, scroller.scrollHeight - window.innerHeight);
    post({ type: 'scroll', ratio: scroller.scrollTop / max });
  }, 150);
});

/* 调试/测试入口 */
window.MW = {
  nextCell: (dir) => goToNextCell(dir)(view.state, view.dispatch),
  debugQuoteBackspace: () => quoteBackspace(view.state, view.dispatch),
  prefs: (m) => applyPrefs(m),
  toggleSource: () => toggleSource(),
  toMarkdown: () => currentMarkdown(),
  pm: { TextSelection },
  loadText: (md) => setDoc(md),
  view: () => view,
  schema,
};

post({ type: 'ready' });
