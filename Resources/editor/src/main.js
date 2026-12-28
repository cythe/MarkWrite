/**
 * MarkWrite 编辑器入口（ProseMirror 版）
 *
 * 分工：
 *   - 文档模型 = ProseMirror doc，DOM 只是它的投影，光标/选区/撤销/输入法全交给库
 *   - markdown 进出全在 ./md.js（解析 markdown-it，序列化自己写，保证 4 空格缩进与原文一致）
 *   - 和宿主（C#）的协议保持不变：post({type:...}) / chrome.webview message
 */
import { EditorState, Plugin, TextSelection, AllSelection, NodeSelection, Selection as PMSelection } from 'prosemirror-state';
import { Slice, Fragment } from 'prosemirror-model';
import { Decoration, DecorationSet } from 'prosemirror-view';
import { tableEditing, columnResizing, goToNextCell, isInTable, findTable, TableMap, addRowAfter, addColumnAfter, deleteTable } from 'prosemirror-tables';
import { EditorView } from 'prosemirror-view';
import { keymap } from 'prosemirror-keymap';
import {
  baseKeymap, toggleMark, setBlockType, chainCommands, exitCode,
} from 'prosemirror-commands';
import { splitListItem, liftListItem, sinkListItem } from 'prosemirror-schema-list';
import { history, undo, redo } from 'prosemirror-history';
import { inputRules, wrappingInputRule, textblockTypeInputRule, InputRule } from 'prosemirror-inputrules';
import { schema, isTask } from './schema.js';
import { parseMarkdown, serializeMarkdown, renderTableHTML, IND } from './md.js';
import { installContextMenu, showTablePicker } from './contextmenu.js';
import { installWikiAutocomplete, setWikiCandidates } from './wikiauto.js';
import { installImageAutocomplete, setImageCandidates } from './imageauto.js';
import { multiCursorPlugin, addCursor, clearCursors, extraRanges, isComposing, noteCompositionMeta } from './multicursor.js';
import { hideWikiPreview } from './wikipreview.js';
import { ensureHljs, ensureKatex, ensureMermaid } from './lazy.js';

const editorEl = document.getElementById('editor');
const S = {
  docDir: '',
  trailingNewline: true,
  lastSent: '',
  theme: 'light',
};

/* ---------------- 和宿主通信 ---------------- */

const host = window.chrome && window.chrome.webview;
/* 主题化确认框：页面问、宿主用 AskDialog 弹，回复按 seq 对号入座。
   用在「删表格」这种不可逆动作上（Ctrl+Z 能救，但还是先问一句）。 */
let confirmSeq = 0;
const confirmWaiters = new Map();

function askConfirm(message, buttons, defaultIndex) {
  const seq = ++confirmSeq;
  return new Promise((resolve) => {
    confirmWaiters.set(seq, resolve);
    post({
      type: 'confirm',
      seq,
      message,
      buttons: buttons || ['取消', '删除'],
      defaultIndex: defaultIndex == null ? 0 : defaultIndex,
    });
  });
}

function post(msg) {
  if (!host || !host.postMessage) return;
  // 带上这次 load 的序号：宿主用它丢弃"上一个文档"迟到的消息
  // （否则旧文档的 change 会把新标签的内容覆盖掉）
  if (S.loadSeq != null && msg && msg.loadSeq === undefined) msg.loadSeq = S.loadSeq;
  host.postMessage(msg);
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
      // 宿主的大纲按 id 跳转，id 就用块的位置（稳定、不用维护额外状态）
      out.push({ level: node.attrs.level, text: node.textContent, pos: offset, id: String(offset) });
    }
  });
  return out;
}

/* 引用里按退格：只在"当前这一行"上去掉引用，不要把整个引用块都拆了。
   默认行为是 lift 整个 blockquote —— 第一行删掉后第二行也跟着没引用了。
   做法：在行首按退格时，把引用第一段按第一个硬换行切开，前半段变成引用外面的
   普通段落，后半段留在引用里。 */
/* 在带格式的文字边界上按退格：把这一段的格式去掉，而不是吃掉前一个字。
   因为光标进来时标记是"显示出来的"（**粗体**），用户看到的退格位置就在标记之后，
   按退格期望删掉标记 —— 模型里标记是 mark，所以等价于"去掉这个 mark"。 */
function unmarkAtBoundary(state, dispatch) {
  const sel = state.selection;
  if (!sel.empty) return false;
  const $pos = sel.$from;
  const parent = $pos.parent;
  if (!parent.isTextblock || parent.type.name === 'code_block') return false;
  const off = $pos.parentOffset;
  const after = $pos.nodeAfter;

  let markType = null;
  if (off === 0) {
    // 行首：**HTML** 这种，光标在 H 前面按退格应该是去掉粗体，
    // 而不是让 baseKeymap 把整段并到上一行去。左边没有文字可比，
    // 直接拿右边紧邻文字的第一层 mark。
    const rightMarks = after && after.isText ? after.marks : [];
    if (!rightMarks.length) return false;
    markType = rightMarks[0].type;
  } else {
    const before = $pos.nodeBefore;
    if (!before || !before.isText) return false;
    // 光标右边必须紧邻带格式的文字，左边不带同一个格式 —— 否则就是普通退格
    const rightMarks = after && after.isText ? after.marks : [];
    const leftTypes = new Set(before.marks.map((m) => m.type));
    const hit = rightMarks.find((m) => !leftTypes.has(m.type));
    if (!hit) return false;
    markType = hit.type;
  }
  const blockStart = $pos.start($pos.depth);
  const blockEnd = $pos.end($pos.depth);
  const hasMark = (n) => !!(n && n.isText && n.marks.some((m) => m.type === markType));

  let start = $pos.pos;
  let end = $pos.pos;
  while (start > blockStart) {
    const prev = state.doc.resolve(start).nodeBefore;
    if (!hasMark(prev)) break;
    start -= prev.nodeSize;
  }
  while (end < blockEnd) {
    const next = state.doc.resolve(end).nodeAfter;
    if (!hasMark(next)) break;
    end += next.nodeSize;
  }
  if (end <= start) return false;

  if (dispatch) {
    const tr = state.tr.removeMark(start, end, markType);
    tr.setSelection(TextSelection.create(tr.doc, Math.min($pos.pos, tr.doc.content.size)));
    dispatch(tr.scrollIntoView());
  }
  return true;
}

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
    tr.setSelection(selectionNear(tr.doc, inside));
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
    Enter: chainCommands(enterInTable, newSiblingIfAtEnd, enterTask, splitListItem(listItem), baseKeymap.Enter),
    'Shift-Enter': (state, dispatch) => {
      if (dispatch) dispatch(state.tr.replaceSelectionWith(schema.nodes.hard_break.create()).scrollIntoView());
      return true;
    },
    // 表格里 Tab 走下一个单元格（prosemirror-tables），列表里才是缩进
    Backspace: chainCommands(unmarkAtBoundary, quoteBackspace, baseKeymap.Backspace),
    Tab: (state, dispatch) => {
      // 表格里换格、列表里缩进；都不是就往里插 4 个空格
      // （一定要 return true：返回 false 浏览器就会把焦点移到下一个控件，
      //  编辑区直接失焦，这是"按 Tab 就点不了字"的原因）
      if (goToNextCell(1)(state, dispatch)) return true;
      if (sinkListItem(listItem)(state, dispatch)) return true;
      if (dispatch) dispatch(state.tr.insertText('    '));
      return true;
    },
    'Shift-Tab': (state, dispatch) => {
      if (goToNextCell(-1)(state, dispatch)) return true;
      if (liftListItem(listItem)(state, dispatch)) return true;
      // 普通段落：Tab 插了 4 个空格，Shift+Tab 要把这 4 个（或光标前最后几个）删掉，
      // 否则「减少缩进」等于没反应。只在行首/光标前是空格时才动，别误删正文。
      if (dispatch) {
        const { $from } = state.selection;
        const start = $from.start();
        const before = state.doc.textBetween(start, $from.pos, '\n', '\n');
        let n = 0;
        const trailing = before.length - before.replace(/ +$/, '').length;
        if (trailing > 0) n = Math.min(4, trailing);
        else if (before.length === 0) {
          // 光标已在行首：删掉本行开头最多 4 个空格
          const after = state.doc.textBetween($from.pos, Math.min($from.pos + 4, $from.end()), '\n', '\n');
          n = after.length - after.replace(/^ +/, '').length;
          if (n === 0) return true;
          dispatch(state.tr.delete($from.pos, $from.pos + n));
          return true;
        }
        if (n === 0) return true;
        dispatch(state.tr.delete($from.pos - n, $from.pos));
      }
      return true;   // 吃掉，别让焦点跑掉
    },
    'Mod-b': toggleMark(schema.marks.strong),
    'Mod-i': toggleMark(schema.marks.em),
    'Mod-Shift-x': toggleMark(schema.marks.strike),
    'Mod-e': toggleMark(schema.marks.code),
    'Mod-z': undo,
    'Mod-y': redo,
    'Mod-Shift-z': redo,
    // 保存/打开/关闭标签交给宿主（WebView 里 Ctrl+S 自己不会冒泡到 WPF）
    'Mod-s': () => { post({ type: 'shortcut', key: 's' }); return true; },
    'Mod-Shift-s': () => { post({ type: 'shortcut', key: 'shift+s' }); return true; },
    'Mod-o': () => { post({ type: 'shortcut', key: 'o' }); return true; },
    'Mod-n': () => { post({ type: 'shortcut', key: 'n' }); return true; },
    'Mod-w': () => { post({ type: 'shortcut', key: 'w' }); return true; },
    // Ctrl+Tab / Ctrl+Shift+Tab 切标签（焦点在 WebView 里时宿主收不到，必须页面转发）
    'Mod-Tab': () => { post({ type: 'shortcut', key: 'tabNext' }); return true; },
    'Mod-Shift-Tab': () => { post({ type: 'shortcut', key: 'tabPrev' }); return true; },
    // Ctrl+Shift+F：全目录搜索（宿主实现）
    'Mod-Shift-f': () => { post({ type: 'shortcut', key: 'shift+f' }); return true; },
    // 中文输入法会把 Ctrl+Shift+F 吃掉（简繁切换），这条是给输入法中文状态下用的备选
    'Mod-Alt-f': () => { post({ type: 'shortcut', key: 'shift+f' }); return true; },
    'Mod-f': () => { openFind(false); return true; },
    'Mod-h': () => { openFind(true); return true; },
    'Mod-/': () => { toggleSource(); return true; },
    F1: () => { post({ type: 'shortcut', key: 'f1' }); return true; },
    'Mod-a': (state, dispatch) => {
      // 用 AllSelection：直接 TextSelection.create(doc, 0, size) 的两个端点不在行内内容上，
      // 会报 "endpoint not pointing into a node with inline content"
      if (dispatch) dispatch(state.tr.setSelection(new AllSelection(state.doc)));
      return true;
    },
    ArrowRight: edgeArrowCommand('right'),
    ArrowLeft: edgeArrowCommand('left'),
  };

  /* 输入规则：# 空格 → 标题、- 空格 → 列表（保持在 markdown 里手写的手感） */
  const rules = inputRules({
    rules: [
      textblockTypeInputRule(/^(#{1,6})\s$/, schema.nodes.heading, (m) => ({ level: m[1].length })),
      textblockTypeInputRule(/^```$/, schema.nodes.code_block),
      // 手打 markdown 标记就地转换：**粗** *斜* `行内代码` ~~删~~
      markRule(/(\*\*)([^*]+)(?:\*\*)$/, schema.marks.strong),
      markRule(/(?:^|[^*])(\*)([^*]+)(?:\*)$/, schema.marks.em),
      markRule(/(~~)([^~]+)(?:~~)$/, schema.marks.strike),
      markRule(/(`)([^`]+)(?:`)$/, schema.marks.code),
      markRule(/(==)([^=]+)(?:==)$/, schema.marks.highlight),
      // 手打 [[笔记]] 收尾就转成双链节点；否则要切一次标签/模式才被解析成链接
      new InputRule(/\[\[([^\[\]\n]+)\]\]$/, (state, match, start, end) => {
        const body = match[1];
        let target = body;
        let alias = '';
        let anchor = '';
        const bar = body.indexOf('|');
        if (bar >= 0) { target = body.slice(0, bar); alias = body.slice(bar + 1); }
        const hash = target.indexOf('#');
        if (hash >= 0) { anchor = target.slice(hash + 1).trim(); target = target.slice(0, hash); }
        if (!target.trim()) return null;
        return state.tr.replaceWith(start, end,
          schema.nodes.wikilink.create({ target: target.trim(), alias: alias.trim(), anchor }));
      }),
      // 手打 ![alt](path) 收尾就变图片节点（补全插入走 imageauto，这里是兜底）
      new InputRule(/!\[([^\]\n]*)\]\(([^)\n]+)\)$/, (state, match, start, end) => {
        const src = match[2].trim();
        if (!src) return null;
        return state.tr.replaceWith(start, end,
          schema.nodes.image.create({ src, alt: match[1] || '', title: null }));
      }),
      wrappingInputRule(/^\s*([-+*])\s$/, schema.nodes.bullet_list),
      wrappingInputRule(/^(\d+)\.\s$/, schema.nodes.ordered_list, (m) => ({ order: +m[1] })),
      wrappingInputRule(/^\s*>\s$/, schema.nodes.blockquote),
    ],
  });

  /* 光标停在行内格式（粗体/斜体/行内代码…）的一侧边界时，打字不要再继承那种格式。
     PM 的默认规则是「跟光标前那个字符的标记走」，于是：
       **粗体**|的示例  → 在「的」前打字，字被吞进粗体
       这是|**粗体**    → 在粗体前打字（若行首是粗体，nodeBefore 为空时取 nodeAfter）也会粗体
     行内代码同理。
     这里在选区变化后（只针对空选区、storedMarks 为空）算一次「左右两边的标记交集」：
     两边都有的（正常在格式中间）保持不动，只有一边有的（边界）就置为交集（通常是空），
     这样在边界上敲出来的字就是普通文字。段落开头/末尾只有一侧时维持原样。 */
  const boundaryMarks = new Plugin({
    appendTransaction(trs, oldState, newState) {
      // 输入法组字期间的文档事务不能附加 storedMarks：PM 的 updateStateInner 看到
      // composing 中 state.storedMarks 非空会 clearComposition 把组字打断。
      if (imeCompositionActive) return null;
      if (!trs.some((t) => t.selectionSet || t.docChanged)) return null;
      if (!newState.selection.empty || newState.storedMarks) return null;
      const $pos = newState.doc.resolve(newState.selection.from);
      const before = $pos.nodeBefore;
      const after = $pos.nodeAfter;
      if (!before || !after || !before.isText || !after.isText) return null;
      const common = before.marks.filter((m) => after.marks.some((x) => x.eq(m)));
      const inherited = $pos.marks();
      if (common.length === inherited.length && common.every((m) => inherited.some((x) => x.eq(m)))) return null;
      const tr = newState.tr.setStoredMarks(common);
      tr.setMeta('addToHistory', false);
      return tr;
    },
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

  const tableArrowsPlugin = new Plugin({
    props: {
      handleKeyDown(view, event) {
        return tableArrows(view, event);
      },
    },
  });

  // installWikiAutocomplete 必须在最前面：候选面板打开时 Enter/Tab 要先被它吃掉，
  // 排在 keymap 后面的话回车会先被"拆块"处理，双链插不进去
  return [multiCursorPlugin(), installWikiAutocomplete(), installImageAutocomplete(), boundaryMarks, rules, keymap(keys), keymap(baseKeymap), history(), taskClick, headingBadge, markSrcPlugin(), codeEdgeCaretPlugin(), findDecoPlugin,
    tableArrowsPlugin, columnResizing({ handleWidth: 6, cellMinWidth: 56 }), tableEditing()];
}

/* ---------------- [[双链]] ----------------
   Obsidian 风格：点一下让宿主在当前目录里找同名 .md 并打开；
   找不到就提示（宿主负责找文件，页面只负责发出请求）。 */
function wikiLinkView(node) {
  const el = document.createElement('span');
  el.className = 'wikilink';
  const sync = (nd) => {
    const target = nd.attrs.target || '';
    const anchorText = nd.attrs.anchor ? '#' + nd.attrs.anchor : '';
    el.textContent = (nd.attrs.alias || target) + anchorText;
    el.setAttribute('data-target', target);
    el.setAttribute('data-anchor', nd.attrs.anchor || '');
    el.title = '打开：' + target + anchorText;
  };
  sync(node);
  // 用 mousedown 而不是 click：PM 在 mousedown 时会重画这个 node view，
  // 元素被换掉之后 mouseup 落在新元素上，浏览器就不派发 click 了
  // （现象：点双链没反应，但侧边栏的反向链接能点）。
  el.addEventListener('mousedown', (e) => {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    const cur = el.dataset.target || '';
    post({ type: 'openWiki', target: cur, anchor: el.dataset.anchor || '' });
  });
  return {
    dom: el,
    update(nd) {
      if (nd.type !== node.type) return false;
      sync(nd);
      return true;
    },
    ignoreMutation() { return true; },
    stopEvent(e) { return !!(e.target && e.target.closest && e.target.closest('.wikilink')); },
  };
}

/* ---------------- 图片 ----------------/* ---------------- 图片 ----------------
   markdown 里存的是相对路径（assets/xxx.png），显示时要换成宿主注册的
   mw-img://local/<绝对路径>，否则 WebView 里请求的是 https://mw.localhost/assets/xxx.png，必然 404。 */
function absImagePath(src) {
  if (!src) return '';
  const low = src.toLowerCase();
  if (low.startsWith('http:') || low.startsWith('https:') || low.startsWith('data:')
    || low.startsWith('mw-img:') || low.startsWith('file:') || low.startsWith('blob:')) return src;

  const BS = String.fromCharCode(92);
  let dir = (S.docDir || '').split(BS).join('/');
  while (dir.endsWith('/')) dir = dir.slice(0, -1);
  if (!dir) return src;

  let raw = src.split(BS).join('/');
  if (raw.startsWith('/')) raw = raw.slice(1);
  const joined = dir + '/' + raw;
  const out = [];
  for (const seg of joined.split('/')) {
    if (!seg || seg === '.') continue;
    if (seg === '..') { if (out.length > 1) out.pop(); continue; }
    out.push(seg);
  }
  const abs = out.join('/');
  if (/^[a-zA-Z]:/.test(abs)) return 'mw-img://local/' + abs;
  return 'mw-img://local/' + encodeURI(abs);
}

function imageView(node) {
  const img = document.createElement('img');
  img.className = 'md-image';
  const sync = (nd, first) => {
    img.alt = nd.attrs.alt || '';
    if (nd.attrs.title) img.title = nd.attrs.title;
    const want = absImagePath(nd.attrs.src || '');
    if (first || img.getAttribute('src') !== want) img.setAttribute('src', want);
    img.setAttribute('data-src', nd.attrs.src || '');
  };
  sync(node, true);
  img.addEventListener('error', () => img.classList.add('broken'));
  img.addEventListener('load', () => img.classList.remove('broken'));
  return {
    dom: img,
    update(nd) {
      if (nd.type !== node.type) return false;
      sync(nd, false);
      return true;
    },
    ignoreMutation() { return true; },
  };
}

/* ---------------- 公式（KaTeX） ----------------
   原子节点，渲染成 KaTeX；双击就地改 LaTeX 原文，回车应用、Esc 取消。
   和代码块的语言输入框同一个套路：输入框长在节点上，keydown 不外泄。 */
function katexHtml(text, display) {
  const k = window.katex;
  if (!k || !k.renderToString) return null;
  try {
    return k.renderToString(text, { displayMode: display, throwOnError: false, strict: false });
  } catch (e) {
    return null;
  }
}

function mathView(node, view, getPos, display) {
  const dom = document.createElement(display ? 'div' : 'span');
  dom.className = display ? 'math-block' : 'math-inline';
  dom.setAttribute('contenteditable', 'false');
  let current = node;
  let editing = false;

  const paint = () => {
    const text = current.attrs.text || '';
    // 第一次遇到公式才去拉 katex，拉到之后再重画一次（先显示原始 LaTeX 兜底）
    if (!window.katex) {
      dom.textContent = text;
      ensureKatex().then(() => { if (!editing) paint(); }).catch(() => {});
      return;
    }
    const html = katexHtml(text, display);
    dom.textContent = '';
    if (html) dom.innerHTML = html;
    else {
      const raw = document.createElement('code');
      raw.className = 'math-raw';
      raw.textContent = (display ? '$$' : '$') + text + (display ? '$$' : '$');
      dom.appendChild(raw);
    }
    dom.title = '双击改公式';
  };

  const commit = (text) => {
    if (typeof getPos !== 'function') return;
    const pos = getPos();
    const n = view.state.doc.nodeAt(pos);
    if (!n) return;
    view.dispatch(view.state.tr.setNodeMarkup(pos, null, { ...n.attrs, text }));
  };

  const startEdit = () => {
    if (editing) return;
    editing = true;
    const input = document.createElement(display ? 'textarea' : 'input');
    input.className = 'math-edit';
    input.value = current.attrs.text || '';
    input.spellcheck = false;
    if (display) input.rows = Math.min(6, Math.max(2, (input.value.split('\n').length || 1)));
    dom.appendChild(input);
    let done = false;
    const finish = (save) => {
      if (done) return;
      done = true;
      editing = false;
      const val = input.value;
      input.remove();
      if (save) commit(val);
      else paint();
    };
    input.addEventListener('keydown', (e) => {
      e.stopPropagation();
      if (e.key === 'Enter' && (display ? e.ctrlKey || e.metaKey : true)) { e.preventDefault(); finish(true); }
      else if (e.key === 'Escape') { e.preventDefault(); finish(false); }
    });
    input.addEventListener('blur', () => setTimeout(() => finish(true), 120));
    input.focus();
    input.select();
  };

  paint();
  dom.addEventListener('dblclick', (e) => { e.preventDefault(); e.stopPropagation(); startEdit(); });

  return {
    dom,
    update(nd) {
      if (nd.type !== node.type) return false;
      current = nd;
      if (!editing) paint();
      return true;
    },
    stopEvent(e) {
      const t = e.target;
      return !!(t && t.closest && (t.closest('.math-edit')));
    },
    ignoreMutation() { return true; },
  };
}

/* ---------------- 表格里的方向键 ----------------
   浏览器的默认行为在单元格里很不讲理：↑ 直接跳到表格上面那一段、↓ 把光标丢到元素级、
   ←/→ 在单元格边界上会把选区弄丢。这里自己接管：
     ←/→ 在单元格边界上跨格，跨到表格外就落到表格前后
     ↑/↓ 在同一列里上下走，按原来的横向位置对齐，跨到表格外就落到前后段落
   不在边界上时返回 false，交给浏览器在单元格内逐字/逐行走。 */
/* 落在"表格前后""引用里面"这类可能不是行内位置的地方时，找最近的文字位置。
   prosemirror-state 这版没有 Selection.near，用 findFrom 自己找。 */
function selectionNear(doc, pos, bias = 1) {
  const at = Math.max(0, Math.min(pos, doc.content.size));
  const $p = doc.resolve(at);
  // 注意别写成全局的 Selection —— WebView 里那是 DOM 的 Selection 接口，
  // 没有 findFrom/near（会报 "Selection.findFrom is not a function"）
  return PMSelection.findFrom($p, bias, true) || PMSelection.findFrom($p, -bias, true) || PMSelection.atStart(doc);
}

/* 判断光标是不是在这个文字块的可视边界上。
   PM 自带的 endOfTextblock 在表格单元格里经常给错（同一个单行单元格 up=true、
   down=false、在文字末尾 right=false），所以自己算：左右比位置，上下比行号。 */
function blockEdges(view) {
  const { $head } = view.state.selection;
  if (!$head.parent.isTextblock) return null;
  const pStart = $head.start($head.depth);
  const pEnd = $head.end($head.depth);
  const left = $head.pos <= pStart;
  const right = $head.pos >= pEnd;
  let up = left;
  let down = right;
  try {
    const dom = view.nodeDOM(pStart - 1);
    if (dom && dom.getBoundingClientRect) {
      const rect = dom.getBoundingClientRect();
      const style = getComputedStyle(dom);
      let lh = parseFloat(style.lineHeight);
      if (!lh || Number.isNaN(lh)) lh = parseFloat(style.fontSize) * 1.6 || 20;
      const caret = view.coordsAtPos($head.pos);
      const lines = Math.max(1, Math.round(rect.height / lh));
      const idx = Math.round((caret.top - rect.top) / lh);
      up = idx <= 0;
      down = idx >= lines - 1;
    }
  } catch (e) { /* 量不出来就按左右边界算 */ }
  return { up, down, left, right };
}

/* 表格内移动：dir = 'left' | 'right' | 'up' | 'down'
   左右走相邻单元格，上下走同一列；到表格边界就落到表格前后的正文。 */
function moveInTable(view, dir) {
  const state = view.state;
  const found = findTable(state.selection.$head);
  if (!found) return false;
  const $head = state.selection.$head;
  let cellStart = -1;
  for (let d = $head.depth; d > 0; d--) {
    const n = $head.node(d).type.name;
    if (n === 'table_cell' || n === 'table_header') { cellStart = $head.before(d); break; }
  }
  if (cellStart < 0) return false;

  if (dir === 'left' || dir === 'right') {
    if (goToNextCell(dir === 'left' ? -1 : 1)(state, view.dispatch)) { view.focus(); return true; }
    return exitTable(view, dir);
  }

  const map = TableMap.get(found.node);
  const rect = map.findCell(cellStart - found.start);
  const targetRow = rect.top + (dir === 'up' ? -1 : 1);
  if (targetRow < 0 || targetRow >= map.height) return exitTable(view, dir);

  const targetAbs = found.start + map.map[targetRow * map.width + rect.left];
  const targetNode = state.doc.nodeAt(targetAbs);
  const x = view.coordsAtPos(state.selection.from).left;
  view.dispatch(state.tr.setSelection(TextSelection.near(state.doc.resolve(targetAbs + 2))));
  // 按原来的横向位置在目标单元格里对齐（对不进去就停在单元格开头）
  const probe = view.posAtCoords({ left: x, top: view.coordsAtPos(view.state.selection.from).top });
  if (probe && targetNode && probe.pos > targetAbs && probe.pos < targetAbs + targetNode.nodeSize) {
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, probe.pos)));
  }
  view.focus();
  return true;
}

/* 离开表格：落到表格前/后的正文；后面没有块就补一个空段落 */
function exitTable(view, dir) {
  const state = view.state;
  const found = findTable(state.selection.$head);
  if (!found) return false;
  // findTable().start 指向表格内容起点（= 表格节点位置 + 1），这里要的是节点位置
  const tableStart = found.start - 1;
  const after = tableStart + found.node.nodeSize;
  const before = tableStart;
  if (dir === 'down' || dir === 'right') {
    const hasNext = after < state.doc.content.size;
    let tr = state.tr;
    if (!hasNext) tr = tr.insert(after, schema.nodes.paragraph.create());
    tr = tr.setSelection(selectionNear(tr.doc, after + 1, 1));
    view.dispatch(tr.scrollIntoView());
  } else {
    if (before <= 0) return false;
    view.dispatch(state.tr.setSelection(selectionNear(state.doc, before, -1)).scrollIntoView());
  }
  view.focus();
  return true;
}

function tableArrows(view, event) {
  const key = event.key;
  if (key !== 'ArrowUp' && key !== 'ArrowDown' && key !== 'ArrowLeft' && key !== 'ArrowRight') return false;
  if (!isInTable(view.state)) return false;
  const dir = key === 'ArrowUp' ? 'up' : key === 'ArrowDown' ? 'down' : key === 'ArrowLeft' ? 'left' : 'right';
  // 只有到了这一块文字的可视边界才跨格，否则保持原生移动
  const edges = blockEdges(view);
  if (!edges || !edges[dir]) return false;
  return moveInTable(view, dir);
}

/* 表格里按回车：往下走一格（和 Excel/Notion 一样），最后一行就落到表格下面。
   不然 PM 默认会在单元格里再切一个段落出来，markdown 表格装不下，序列化会丢东西。 */
function enterInTable(state, dispatch, view) {
  if (!isInTable(state) || !view) return false;
  if (dispatch) moveInTable(view, 'down');
  return true;
}


/* 行内 mark 的输入规则：手打 **粗** / *斜* / ~~删~~ / `代码` 就地转换。
   prosemirror-inputrules 只给块级规则，mark 规则得自己写（官方示例里那个 markInputRule）。 */
function markRule(regexp, markType, getAttrs) {
  // match[1] = 开标记，match[2] = 内容；开标记前面可能还粘着一个普通字符
  // （正则里的 (?:^|[^*]) 用来防止匹配到词中间），那个字符必须留着，
  // 只删标记本身 —— 早先按"删到内容起点"的写法会把前一个字一起吞掉，
  // 在单元格里就会把整张表搞坏。
  return new InputRule(regexp, (state, match, start, end) => {
    const marker = match[1];
    const text = match[2];
    if (!text) return null;
    // 光标正处在未闭合的行内代码里（比如刚打了 ` 然后写 ./hdc_std.exe ... <path_）：
    // 这里面的 * 都是代码字符，不能当 markdown 标记就地转换。
    // 注意 handler 拿到的 state 还没插入本次字符，要数的是「匹配起点之前」的反引号。
    try {
      const $start = state.doc.resolve(start);
      if ($start.parent.isTextblock) {
        const before = $start.parent.textBetween(0, $start.parentOffset);
        let ticks = 0;
        for (let i = 0; i < before.length; i++) if (before.charCodeAt(i) === 96) ticks++;
        if (ticks % 2 === 1) return null;
      }
    } catch (e) { }
    const attrs = getAttrs instanceof Function ? getAttrs(match) : getAttrs;
    const tr = state.tr;
    const contentStart = start + match[0].indexOf(text);
    const contentEnd = contentStart + text.length;
    const openStart = contentStart - marker.length;
    if (contentEnd < end) tr.delete(contentEnd, end);
    if (contentStart > openStart) tr.delete(openStart, contentStart);
    tr.addMark(openStart, openStart + text.length, markType.create(attrs));
    tr.removeStoredMark(markType);
    return tr;
  });
}

/* ---------------- 宿主菜单插入片段 ----------------
   以前是 tr.insertText("# 标题")，结果是纯文本，必须切源码再切回来才渲染。
   现在按 markdown 解析成真块再插入。 */
function insertSnippet(text) {
  let doc;
  try { doc = parseMarkdown(text); } catch (e) { return; }
  const nodes = [];
  doc.forEach((n) => nodes.push(n));
  if (!nodes.length) return;

  const { state } = view;
  const { $from } = state.selection;
  let tr = state.tr;
  let insertPos = $from.pos;

  const para = $from.parent;
  const emptyPara = para.isTextblock && para.content.size === 0 && $from.depth >= 1;
  if (emptyPara) {
    // 空段落直接替换掉，别在它后面再堆一个空行
    const start = $from.before($from.depth);
    tr = tr.replaceWith(start, $from.after($from.depth), nodes);
    insertPos = start;
  } else {
    const at = $from.depth >= 1 ? $from.after(1) : $from.pos;
    tr = tr.insert(at, nodes);
    insertPos = at;
  }

  appendTailIfNeeded(tr);
  const sel = PMSelection.near(tr.doc.resolve(Math.min(insertPos + 1, tr.doc.content.size)));
  view.dispatch(tr.setSelection(sel).scrollIntoView());
  view.focus();
}

/* ---------------- 代码块高亮（node view） ---------------- */

function codeView(node, view, getPos) {
  /* 可编辑的代码块：contentDOM 是 <code>，模型里的文字直接编进这里。
     高亮放在一层不接鼠标的 .code-hl 里（编辑层的文字是透明的，只留光标），
     打字时只更新那层 span，光标和 DOM 结构不会被 hljs 搅乱。 */
  const wrap = document.createElement('div');
  wrap.className = 'code-block';

  const hl = document.createElement('pre');
  hl.className = 'code-hl';
  hl.setAttribute('aria-hidden', 'true');
  const hlCode = document.createElement('code');
  hl.appendChild(hlCode);

  const pre = document.createElement('pre');
  pre.className = 'code-edit';
  const code = document.createElement('code');
  pre.appendChild(code);

  // mermaid：代码块下面挂一个预览（代码仍然可编辑，改完自动重画）
  const preview = document.createElement('div');
  preview.className = 'mermaid-preview';
  preview.setAttribute('contenteditable', 'false');

  const badge = document.createElement('button');
  badge.type = 'button';
  badge.className = 'code-lang';

  const langOf = (n) => (n.attrs.params || '').trim().split(/\s+/)[0] || '';
  let current = node;

  const paint = (n) => {
    const lang = langOf(n);
    const text = n.textContent;
    // highlight.js 也懒加载：首屏少解析 120KB，第一次出现代码块时再拉，拉完重画
    if (!window.hljs) {
      hlCode.textContent = text;
      ensureHljs().then(() => paint(current)).catch(() => {});
      return;
    }
    const h = window.hljs;
    if (h && lang && h.getLanguage && h.getLanguage(lang)) {
      try { hlCode.innerHTML = h.highlight(text, { language: lang, ignoreIllegals: true }).value; return; } catch (e) { /* 纯文本兜底 */ }
    }
    hlCode.textContent = text;
  };
  const syncChrome = (n) => {
    const lang = langOf(n);
    code.className = lang ? 'language-' + lang : '';
    badge.textContent = lang || 'text';
    badge.title = '点击改语言';
  };

  syncChrome(node);
  paint(node);

  let mermaidTimer = null;
  let mermaidSeq = 0;
  const renderMermaid = () => {
    preview.dataset.lang = langOf(current) || '(empty)';
    if (langOf(current) !== 'mermaid') {
      preview.textContent = '';
      preview.style.display = 'none';
      return;
    }
    // 第一次遇到 mermaid 图才加载那 3.2MB；加载完重跑一次渲染
    if (!window.mermaid) {
      ensureMermaid().then(renderMermaid).catch(() => { preview.style.display = 'none'; });
      return;
    }
    const mm = window.mermaid;
    preview.style.display = '';
    const text = current.textContent;
    const seq = ++mermaidSeq;
    const finish = (svg) => {
      if (seq !== mermaidSeq) return;
      if (typeof svg === 'string' && svg.indexOf('<svg') >= 0) {
        preview.innerHTML = svg;
      } else if (svg && svg.svg) {
        preview.innerHTML = svg.svg;
      } else {
        preview.innerHTML = '';
      }
    };
    const fail = (err) => {
      if (seq !== mermaidSeq) return;
      preview.innerHTML = '';
      const msg = document.createElement('div');
      msg.className = 'mermaid-error';
      const detail = err && (err.message || err.str || err);
      msg.textContent = 'Mermaid 解析失败：' + String(detail || '').split(String.fromCharCode(10))[0].slice(0, 120);
      preview.appendChild(msg);
    };
    try {
      const theme = document.documentElement.classList.contains('dark') ? 'dark' : 'default';
      mm.initialize({ startOnLoad: false, theme, securityLevel: 'loose' });
      const id = 'mmd-' + seq + '-' + Math.random().toString(36).slice(2);
      // 老版本（0.x）是回调式：render(id, text, cb)；新版本返回 Promise
      // v10 的 render 只返回 Promise（第三个参数不是回调，传函数反而会炸）
      const ret = mm.render(id, text);
      if (ret && typeof ret.then === 'function') ret.then(finish).catch(fail);
      else if (typeof ret === 'string') finish(ret);
    } catch (e) { fail(e); }
  };
  const scheduleMermaid = () => {
    if (mermaidTimer) clearTimeout(mermaidTimer);
    mermaidTimer = setTimeout(renderMermaid, 350);
  };

  // 点右下角的语言标记就地改语言（不用 window.prompt：WebView2 弹的是系统白框，
  // 和主题完全不搭）。输入框直接长在代码块右下角，回车确认、Esc 取消。
  const LANGS = ['js', 'javascript', 'jsx', 'ts', 'typescript', 'tsx', 'json', 'html', 'css', 'scss',
    'python', 'bash', 'shell', 'powershell', 'c', 'cpp', 'csharp', 'java', 'go', 'rust', 'php', 'ruby',
    'sql', 'yaml', 'toml', 'xml', 'markdown', 'diff', 'ini', 'makefile', 'dockerfile'];
  // 语言候选：自己画一个跟主题一致的下拉，不用 <datalist>
  // （datalist 的弹层是 Chromium 原生 UI，主题没法跟，而且输入框右边会出现两个小箭头）
  let langList = null;
  const closeLangList = () => {
    if (langList) { langList.remove(); langList = null; }
  };
  const openLangList = (input) => {
    closeLangList();
    langList = document.createElement('div');
    langList.className = 'code-lang-pop';
    const render = () => {
      const q = input.value.trim().toLowerCase();
      const items = LANGS.filter((l) => !q || l.indexOf(q) >= 0);
      langList.textContent = '';
      for (const l of items.slice(0, 8)) {
        const row = document.createElement('div');
        row.className = 'code-lang-item';
        row.textContent = l;
        row.addEventListener('mousedown', (e) => { e.preventDefault(); input.value = l; finish(true); });
        langList.appendChild(row);
      }
      if (!items.length) {
        const row = document.createElement('div');
        row.className = 'code-lang-item muted';
        row.textContent = '回车用 "' + q + '"';
        langList.appendChild(row);
      }
    };
    render();
    wrap.appendChild(langList);
    input.addEventListener('input', render);
  };

  const applyLang = (raw) => {
    if (typeof getPos !== 'function') return;
    const pos = getPos();
    const n = view.state.doc.nodeAt(pos);
    if (!n) return;
    const next = String(raw || '').trim();
    if (next === langOf(current)) return;
    view.dispatch(view.state.tr.setNodeMarkup(pos, null, { ...n.attrs, params: next }));
  };

  /** 确认语言后，保证代码框下面有一段正文，光标直接落进去 ——
      否则代码块在文档末尾时根本没地方继续写。 */
  const ensureParagraphBelow = () => {
    if (typeof getPos !== 'function') return;
    const pos = getPos();
    const node = view.state.doc.nodeAt(pos);
    if (!node) return;
    const after = pos + node.nodeSize;
    const next = view.state.doc.nodeAt(after);
    if (next && next.type === schema.nodes.paragraph && next.content.size === 0) {
      // 下面已经是空段落了：只把光标移过去，别再造一个空行
      view.dispatch(view.state.tr.setSelection(PMSelection.near(view.state.doc.resolve(after + 1))).scrollIntoView());
    } else {
      const tr = view.state.tr.insert(after, schema.nodes.paragraph.create());
      view.dispatch(tr.setSelection(PMSelection.near(tr.doc.resolve(after + 1))).scrollIntoView());
    }
    view.focus();
  };

  let finish = () => {};
  const startLangEdit = () => {
    if (wrap.querySelector('.code-lang-input')) return;
    const input = document.createElement('input');
    input.className = 'code-lang-input';
    input.type = 'text';
    input.value = langOf(current);
    input.placeholder = 'js / python / text';
    input.spellcheck = false;
    badge.style.display = 'none';
    wrap.appendChild(input);
    let done = false;
    finish = (commit) => {
      if (done) return;
      done = true;
      if (commit) applyLang(input.value);
      closeLangList();
      input.remove();
      badge.style.display = '';
    };
    const move = (delta) => {
      if (!langList) return;
      const rows = [...langList.querySelectorAll('.code-lang-item')];
      const idx = rows.findIndex((r) => r.classList.contains('active'));
      const next = Math.max(0, Math.min(rows.length - 1, idx + delta));
      rows.forEach((r, i) => r.classList.toggle('active', i === next));
      if (rows[next]) input.value = rows[next].textContent;
    };
    input.addEventListener('keydown', (e) => {
      // 别让编辑区的 keymap 接到（回车、退格、Ctrl+B...）
      e.stopPropagation();
      if (e.key === 'Enter') { e.preventDefault(); finish(true); ensureParagraphBelow(); }
      else if (e.key === 'Escape') { e.preventDefault(); finish(false); }
      else if (e.key === 'ArrowDown') { e.preventDefault(); move(1); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); move(-1); }
    });
    openLangList(input);
    // 点别处关闭（不再靠 blur：WebView 里点一下 badge 常常立刻失焦，表现为"闪一下"）
    const onDocDown = (e) => {
      if (input.contains(e.target) || (langList && langList.contains(e.target))) return;
      finish(true);
      document.removeEventListener('mousedown', onDocDown, true);
    };
    document.addEventListener('mousedown', onDocDown, true);
    input.focus();
    input.select();
  };

  // 用 mousedown 而不是 click 打开：点在 badge 上时 PM 会重画这个 node view
  // （元素被换掉），mouseup 落在新元素上，click 事件根本不会触发 ——
  // 这就是"点一下没反应 / 有时候只闪一下"的原因。
  badge.addEventListener('mousedown', (e) => {
    e.preventDefault();
    e.stopPropagation();
    startLangEdit();
  });
  badge.addEventListener('click', startLangEdit);

  wrap.append(hl, pre, badge);
  wrap.append(preview);
  renderMermaid();

  return {
    dom: wrap,
    contentDOM: code,
    update(nd) {
      if (nd.type !== node.type) return false;
      const sameText = nd.textContent === current.textContent;
      const sameLang = langOf(nd) === langOf(current);
      current = nd;
      if (!sameLang) syncChrome(nd);
      if (!sameText) paint(nd);
      if (!sameLang || !sameText) scheduleMermaid();
      return true;
    },
    // badge / 下拉 / 输入框这些外壳不归 PM 管：不让它接事件，也别因为它重画 node view
    stopEvent(e) {
      const t = e.target;
      if (!t || !t.closest) return false;
      return !!(t.closest('.code-lang') || t.closest('.code-lang-pop') || t.closest('.code-lang-input'));
    },
    // 只忽略高亮层（.code-hl）里我们自己动的 DOM。
    // 千万别整体返回 true —— 那样连 contentDOM 里的输入都会被 PM 忽略，
    // 字只落在 DOM 上、更新不进模型（现象：光标在动但代码不显示，保存也丢）
    ignoreMutation(m) {
      // 编辑层（contentDOM）里的改动要交给 PM —— 早先整体返回 true，
      // 结果打字只落在 DOM 上、更新不进模型（"光标在动但不显示"）。
      // 其余都是我们自己的外壳：高亮层、badge、下拉、输入框，PM 不用管；
      // 不忽略的话 PM 会把整个 node view 重画掉（输入框刚出来就被拆）。
      return !(code === m.target || code.contains(m.target));
    },
  };
}

/* 表格：节点里存的是 GFM 原文，这里渲染成真表格（只读，保证往返一字不改） */
function tableView(node) {
  const wrap = document.createElement('div');
  wrap.className = 'table-render';
  wrap.setAttribute('data-table-raw', '1');
  const hint = document.createElement('div');
  hint.className = 'table-raw-hint';
  hint.textContent = '只读表格：这段没法转成可编辑表格（切到源码可以改原文）';
  wrap.appendChild(hint);
  const body = document.createElement('div');
  body.innerHTML = renderTableHTML(node.attrs.raw);
  wrap.appendChild(body);
  return { dom: wrap };
}

/* ---------------- 查找 / 替换 ----------------
   宿主菜单发 {cmd:'find'} / {cmd:'findReplace'}，这里弹一个自己的小条：
   输入即高亮所有命中，回车下一个、Shift+回车上一个、Esc 关闭；
   替换模式多一个输入框和一个"替换 / 全部替换"。 */
const findState = { open: false, replace: false, query: '', index: 0, matches: [] };

function collectMatches(doc, query) {
  const out = [];
  if (!query) return out;
  const q = query.toLowerCase();
  doc.descendants((node, pos) => {
    if (!node.isText || !node.text) return;
    const text = node.text.toLowerCase();
    let idx = text.indexOf(q);
    while (idx >= 0) {
      out.push({ from: pos + idx, to: pos + idx + q.length });
      idx = text.indexOf(q, idx + 1);
    }
  });
  return out;
}

const findDecoPlugin = new Plugin({
  props: {
    decorations(state) {
      if (!findState.open || !findState.matches.length) return null;
      const decos = findState.matches.map((m, i) => Decoration.inline(m.from, m.to, {
        class: i === findState.index ? 'find-hit find-hit-current' : 'find-hit',
      }));
      return DecorationSet.create(state.doc, decos);
    },
  },
});

let findBar = null;
function ensureFindBar() {
  if (findBar) return findBar;
  findBar = document.createElement('div');
  findBar.id = 'findbar';
  findBar.innerHTML = `
    <input id="find-input" type="text" placeholder="查找" spellcheck="false">
    <span id="find-count">0/0</span>
    <button id="find-prev" type="button" title="上一个（Shift+回车）">↑</button>
    <button id="find-next" type="button" title="下一个（回车）">↓</button>
    <input id="find-replace-input" type="text" placeholder="替换为" spellcheck="false">
    <button id="find-replace-one" type="button">替换</button>
    <button id="find-replace-all" type="button">全部</button>
    <button id="find-close" type="button" title="关闭（Esc）">×</button>
  `;
  document.body.appendChild(findBar);

  const input = findBar.querySelector('#find-input');
  const count = findBar.querySelector('#find-count');
  const refresh = () => {
    findState.query = input.value;
    findState.matches = collectMatches(view.state.doc, findState.query);
    findState.index = 0;
    count.textContent = (findState.matches.length ? 1 : 0) + '/' + findState.matches.length;
    rerenderFind();
    scrollToCurrentHit();
  };
  const go = (delta) => {
    if (!findState.matches.length) return;
    findState.index = (findState.index + delta + findState.matches.length) % findState.matches.length;
    count.textContent = (findState.index + 1) + '/' + findState.matches.length;
    const m = findState.matches[findState.index];
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, m.from, m.to)).scrollIntoView());
    rerenderFind();
    scrollToCurrentHit();
  };
  const replaceOne = () => {
    const m = findState.matches[findState.index];
    const text = findBar.querySelector('#find-replace-input').value;
    if (!m) return;
    view.dispatch(view.state.tr.insertText(text, m.from, m.to));
    refresh();
    go(0);
  };
  const replaceAll = () => {
    const text = findBar.querySelector('#find-replace-input').value;
    if (!findState.query) return;
    let tr = view.state.tr;
    for (let i = findState.matches.length - 1; i >= 0; i--) {
      const m = findState.matches[i];
      tr = tr.insertText(text, m.from, m.to);
    }
    view.dispatch(tr);
    refresh();
  };

  input.addEventListener('input', refresh);
  input.addEventListener('keydown', (e) => {
    e.stopPropagation();
    if (e.key === 'Enter') { e.preventDefault(); go(e.shiftKey ? -1 : 1); }
    else if (e.key === 'Escape') { e.preventDefault(); closeFind(); }
  });
  findBar.querySelector('#find-next').addEventListener('click', () => go(1));
  findBar.querySelector('#find-prev').addEventListener('click', () => go(-1));
  findBar.querySelector('#find-replace-one').addEventListener('click', replaceOne);
  findBar.querySelector('#find-replace-all').addEventListener('click', replaceAll);
  findBar.querySelector('#find-close').addEventListener('click', closeFind);
  findBar.addEventListener('mousedown', (e) => e.stopPropagation());
  return findBar;
}

function rerenderFind() {
  // 用一个空事务把 decoration 插件唤醒
  view.dispatch(view.state.tr.setMeta('findRefresh', Date.now()));
}

/* 让当前命中滚进视口中央。
   输入框拿着焦点时 PM 不会把选区同步到 DOM，只靠 tr.scrollIntoView() 不一定动；
   等 decoration 渲染完直接拿高亮节点滚。已经看得见就不动，避免每敲一个字母页面都跳。 */
function scrollToCurrentHit() {
  // 用 setTimeout 而不是 requestAnimationFrame：窗口在后台/被遮挡时 rAF 会被节流甚至不触发
  setTimeout(() => {
    const el = document.querySelector('#editor .find-hit-current');
    if (!el) return;
    const r = el.getBoundingClientRect();
    if (r.top >= 0 && r.bottom <= window.innerHeight) return;
    // 直接改滚动容器的 scrollTop：页面的 scrollIntoView 在 WebView2 里对这个布局没反应
    const sc = document.scrollingElement || document.documentElement;
    const target = sc.scrollTop + r.top - (window.innerHeight / 2 - r.height / 2);
    sc.scrollTop = Math.max(0, target);
  }, 0);
}

function openFind(replace) {
  const bar = ensureFindBar();
  findState.open = true;
  findState.replace = !!replace;
  bar.classList.toggle('with-replace', !!replace);
  bar.style.display = 'flex';
  const input = bar.querySelector('#find-input');
  const sel = view.state.selection;
  if (!sel.empty && sel.to - sel.from < 80) input.value = view.state.doc.textBetween(sel.from, sel.to, ' ');
  input.focus();
  input.select();
  findState.matches = collectMatches(view.state.doc, input.value);
  findState.index = 0;
  bar.querySelector('#find-count').textContent = (findState.matches.length ? 1 : 0) + '/' + findState.matches.length;
  rerenderFind();
  scrollToCurrentHit();
}

function closeFind() {
  if (!findBar) return;
  findState.open = false;
  findState.matches = [];
  findBar.style.display = 'none';
  rerenderFind();
  view.focus();
}

const editorNodeViews = {
  code_block: (node, view, getPos) => codeView(node, view, getPos),
  image: (node) => imageView(node),
  wikilink: (node) => wikiLinkView(node),
  math_inline: (node, view, getPos) => mathView(node, view, getPos, false),
  math_block: (node, view, getPos) => mathView(node, view, getPos, true),
  // table_raw 只在"表格原文解析不出来"时兜底显示
  table_raw: (node) => tableView(node),
};

const view = new EditorView(editorEl, {
  state: EditorState.create({
    doc: parseMarkdown(''),
    plugins: buildPlugins(),
  }),
  nodeViews: editorNodeViews,
  // 纯文本粘贴按 markdown 解析成块。这里不用 clipboardTextParser + replaceSelection：
  // PM 的 Fitter 会把"闭合切片"拆开，第一块的内容被并进当前段落（文本混进正文里）。
  // 自己按块边界插入，顺序和层级才不会被揉。
  handlePaste(view, event) {
    const cd = event.clipboardData;
    if (!cd) return false;

    // 代码块里粘贴：一律按纯文本原样插入。
    // 不能走下面的 markdown 解析 —— 解析出来的段落/标题插不进代码框，PM 会把内容
    // 挪到块外（现象：粘贴的代码跑到代码框外面）；带 HTML 的复制（浏览器、VS Code）
    // 若交给默认处理器还会丢掉换行。
    const $sel = view.state.selection.$from;
    if ($sel.parent.type.spec.code) {
      const filesInCode = cd.files ? Array.from(cd.files) : [];
      if (filesInCode.some((f) => (f.type || '').indexOf('image/') === 0)) {
        post({ type: 'toast', text: '代码块里不能直接粘图片' });
        return true;
      }
      const raw = cd.getData('text/plain');
      if (!raw) return false;
      const { from, to } = view.state.selection;
      view.dispatch(view.state.tr
        .insertText(raw.replace(/\r\n?/g, '\n'), from, to)
        .scrollIntoView());
      return true;
    }

    // 剪贴板里的图片文件：交给宿主存成 assets/xxx.png 再回插
    const files = cd.files ? Array.from(cd.files) : [];
    const imgFile = files.find((f) => (f.type || '').indexOf('image/') === 0);
    if (imgFile) {
      const reader = new FileReader();
      reader.onload = () => post({ type: 'imagePaste', dataUrl: String(reader.result || ''), name: f.name });
      reader.readAsDataURL(imgFile);
      return true;
    }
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
    // 记下输入法事务的 composition id，后面把上屏文字补到其它光标时要套用它（同一个 undo 组）
    noteCompositionMeta(tr.getMeta('composition'));
    view.updateState(next);
    if (tr.docChanged || tr.selectionSet) scheduleSync();
    // 双链节点有增删才通知宿主重算正向链接：不要串到每次 change 上，
    // 那样每敲一个字宿主都要全量扫一遍文档（用户明确问过这个性能问题）。
    if (tr.docChanged && wikiTouchedBy(tr)) post({ type: 'forwardLinks', links: wikiTargets(next.doc) });
    if (tr.docChanged) scheduleSideSync();
  },
  handleClickOn(_, __, node) {
    if (node.type.name === 'table_raw') {
      post({ type: 'toast', text: '表格目前是只读的（下一步接可编辑表格）' });
    }
    return false;
  },
});

/* ---------------- 正向链接（[[..]]）增量通知 ----------------
   只在这笔事务真的插入/删除了 wikilink 节点时才扫一遍文档，平时零成本。 */
function wikiTouchedBy(tr) {
  let hit = false;
  tr.steps.forEach((step) => {
    const slice = step.slice;
    if (!slice) return;
    slice.content.descendants((n) => {
      if (n.type.name === 'wikilink') { hit = true; return false; }
      return true;
    });
  });
  return hit;
}

function wikiTargets(doc) {
  const out = [];
  doc.descendants((n) => {
    if (n.type.name === 'wikilink' && n.attrs.target) out.push(n.attrs.target);
    return true;
  });
  return out;
}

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

    // 大纲：新写了标题（或改了标题文字）要立刻反映到侧栏。
    // 只在大纲内容真的变了才发 —— 纯打字不该让宿主重建面板。
    const ol = outlineOf(view.state.doc);
    const sig = JSON.stringify(ol);
    if (sig !== S.lastOutlineSig) {
      S.lastOutlineSig = sig;
      post({ type: 'outlineNow', outline: ol });
    }
  }, 120);
}

function currentMarkdown() {
  return serializeMarkdown(view.state.doc, { trailingNewline: S.trailingNewline });
}

/* ---------------- 末尾可写性 ----------------
   代码块 / 表格 / 公式块 / 分隔线是“原子块”，末尾停在它们上面时没法接着写。
   解析后（以及插入后）补一个空段落；序列化时这个空段落本来就会被去掉，
   所以文件内容不受影响。 */
const TAIL_ATOMIC = new Set(['code_block', 'table', 'math_block', 'horizontal_rule']);

function withEditableTail(doc) {
  const last = doc.lastChild;
  if (!last || !TAIL_ATOMIC.has(last.type.name)) return doc;
  const nodes = [];
  doc.forEach((n) => nodes.push(n));
  nodes.push(schema.nodes.paragraph.create());
  return doc.type.create(doc.attrs, nodes, doc.marks);
}

function appendTailIfNeeded(tr) {
  const last = tr.doc.lastChild;
  if (last && TAIL_ATOMIC.has(last.type.name)) tr.insert(tr.doc.content.size, schema.nodes.paragraph.create());
  return tr;
}

function setDoc(md) {
  // 换文档后旧的边界光标状态不能带过来（否则新文档同一种边界会沿用旧 side）
  edgeCaretState = { pos: -1, kind: null, side: null };
  edgeCaretLastPos = -1;
  // 先把还没被 DOMObserver 处理的输入落进旧 state，再换文档；
  // 否则刚打完字就切文件时，旧 DOM 的 mutation 之后会被回放，把新内容顶掉（实测出现过）
  try { view.domObserver && view.domObserver.flush(); } catch (e) { }
  S.trailingNewline = !md || md.endsWith('\n');
  const doc = withEditableTail(parseMarkdown(md || ''));
  const state = EditorState.create({ doc, plugins: buildPlugins() });
  view.updateState(state);
  S.lastSent = view.state.doc.childCount ? currentMarkdown() : '';
  post({ type: 'stats', stats: statsOf(doc) });
  post({ type: 'outlineNow', outline: outlineOf(doc) });
  S.lastOutlineSig = JSON.stringify(outlineOf(doc));
  outlineActivePos = null;          // 换文档后重新算，别沿用上一篇的小节
  scheduleOutlineActive();
  requestAnimationFrame(() => view.focus());
}

/* ---------------- 主题 / 字号 / 页宽 ---------------- */

function applyPrefs(m) {
  const root = document.documentElement;
  const theme = (m.theme || S.theme || 'github').toLowerCase();
  S.theme = theme;
  root.setAttribute('data-theme', theme);
  root.classList.toggle('dark', theme === 'night');
  // 代码高亮主题跟着整体主题走（两套 hljs css 都引了，靠 disabled 切）
  const light = document.getElementById('hljs-light');
  const darkCss = document.getElementById('hljs-dark');
  const wantDark = theme === 'night';
  if (light) light.disabled = wantDark;
  if (darkCss) darkCss.disabled = !wantDark;
  if (m.fontSize) root.style.setProperty('--font-size', m.fontSize + 'px');
  if (m.pageWidth) root.style.setProperty('--page-width', m.pageWidth + 'px');
  // 选"默认（跟随主题）"时宿主发的是 null，必须把内联变量清掉，
  // 否则 CSS 变量还停在上一款字体上（"切换字体无反应"就是这个）
  if (m.bookFont !== undefined) {
    if (m.bookFont) root.style.setProperty('--font-body', `"${m.bookFont}", "Microsoft YaHei", sans-serif`);
    else root.style.removeProperty('--font-body');
  }
  if (m.codeFont !== undefined) {
    if (m.codeFont) root.style.setProperty('--font-mono', `"${m.codeFont}", Consolas, monospace`);
    else root.style.removeProperty('--font-mono');
  }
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
    if (e.key === 'Tab' && (e.ctrlKey || e.metaKey)) {
      // 源码模式里 Ctrl+Tab 也是切标签，不是缩进
      e.preventDefault();
      post({ type: 'shortcut', key: e.shiftKey ? 'tabPrev' : 'tabNext' });
    } else if (e.key === 'Tab') {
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

/* ---------------- 源码 ↔ 渲染 光标换算 ----------------
   不按字符去猜 markdown 记号，而是借序列化器本身算：把文档在光标处截断、
   序列化出的 markdown 长度，就是光标在源码里的位置。这样粗体/斜体/行内代码/
   链接/列表/表格等的开合记号都自动算对，不会累积偏移。
   做法：先把每个顶层块单独序列化（拼起来就是整篇），得到各块在源码里的起点；
   块内用「截断块序列化 → 与整块源码求公共前缀长度」得到相对位置。 */

function serializeBlock(node) {
  return serializeMarkdown(view.state.schema.topNodeType.create(null, node), { trailingNewline: false });
}

/* 截取顶层块里 [0, rel) 这一段的序列化结果（rel 是文档坐标，块起点=0） */
function serializeBlockPrefix(node, rel) {
  const size = node.content.size;
  const cutLen = Math.max(0, Math.min(rel - 1, size));
  const partial = node.copy(node.content.cut(0, cutLen));
  return serializeMarkdown(view.state.schema.topNodeType.create(null, partial), { trailingNewline: false, keepTrailing: true });
}

function sourceBlocks() {
  const doc = view.state.doc;
  const blocks = [];
  let start = 0;
  let docPos = 0;
  doc.forEach((child) => {
    const md = serializeBlock(child);
    blocks.push({ node: child, docStart: docPos, docEnd: docPos + child.nodeSize, start, md });
    start += md.length + 2;   // 块间两个换行
    docPos += child.nodeSize;
  });
  return blocks;
}

function commonPrefixLen(a, b) {
  const n = Math.min(a.length, b.length);
  let i = 0;
  while (i < n && a.charCodeAt(i) === b.charCodeAt(i)) i++;
  return i;
}

function posToSourceIndex(pos, blocks, mdLen) {
  let b = blocks[0];
  for (const x of blocks) { if (pos >= x.docStart) b = x; else break; }
  if (!b) return 0;
  if (pos >= b.docEnd) return Math.min(b.start + b.md.length, mdLen);
  const partial = serializeBlockPrefix(b.node, pos - b.docStart);
  return Math.min(b.start + commonPrefixLen(partial, b.md), mdLen);
}

function sourceIndexToPos(idx, blocks, doc) {
  if (!blocks.length) return 0;
  let b = blocks[blocks.length - 1];
  for (const x of blocks) { if (idx <= x.start + x.md.length + 1) { b = x; break; } }
  const target = Math.max(0, Math.min(idx - b.start, b.md.length));
  let lo = b.docStart, hi = b.docEnd;
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1;
    const partial = serializeBlockPrefix(b.node, mid - b.docStart);
    const got = commonPrefixLen(partial, b.md);
    if (got <= target) lo = mid; else hi = mid - 1;
  }
  return Math.min(lo, doc.content.size);
}

function toggleSource() {
  const root = document.documentElement;
  if (!inSourceMode()) {
    const ratio = scrollRatioOf(document.scrollingElement || document.documentElement);
    const md = currentMarkdown();
    const blocks = sourceBlocks();
    const sel = view.state.selection;
    const from = posToSourceIndex(sel.from, blocks, md.length);
    const to = sel.empty ? from : posToSourceIndex(sel.to, blocks, md.length);
    const el = ensureSourceEl();
    el.value = md;
    root.setAttribute('data-mode', 'source');
    el.focus();
    el.setSelectionRange(from, to);
    el.scrollTop = 0;
    applyScrollRatio(el, ratio);
    revealSourceCaret();
    post({ type: 'mode', mode: 'source' });
  } else {
    const ratio = scrollRatioOf(sourceEl);
    const text = sourceEl.value;
    const caretFrom = sourceEl.selectionStart;
    const caretTo = sourceEl.selectionEnd;
    const beforeMd = currentMarkdown();
    root.setAttribute('data-mode', 'wysiwyg');
    setDoc(text);
    const doc = view.state.doc;
    const blocks = sourceBlocks();
    const a = sourceIndexToPos(caretFrom, blocks, doc);
    const b = caretTo > caretFrom ? sourceIndexToPos(caretTo, blocks, doc) : a;
    const selA = PMSelection.near(doc.resolve(a), 1);
    const selB = b > a ? PMSelection.near(doc.resolve(b), -1) : selA;
    const tr = view.state.tr.setSelection(TextSelection.create(doc, selA.from, Math.max(selA.from, selB.from)));
    view.dispatch(tr.scrollIntoView());
    view.focus();
    applyScrollRatio(document.scrollingElement || document.documentElement, ratio);
    post({ type: 'mode', mode: 'wysiwyg' });
    // 只是来回切模式、内容一字没变（重新序列化后等价）→ 不要标脏，也别触发快照/退出提示
    const afterMd = currentMarkdown();
    if (afterMd !== beforeMd) post({ type: 'change', md: afterMd, dirty: true });
  }
}

/* 让 textarea 里的光标行出现在可视范围（比例滚动之后光标可能刚好在屏外） */
function revealSourceCaret() {
  const el = sourceEl;
  const before = el.value.slice(0, el.selectionStart);
  const line = before.split('\n').length - 1;
  const cs = getComputedStyle(el);
  const lh = parseFloat(cs.lineHeight) || parseFloat(cs.fontSize) * 1.5 || 20;
  const y = line * lh;
  if (y < el.scrollTop + lh) el.scrollTop = Math.max(0, y - lh * 2);
  else if (y > el.scrollTop + el.clientHeight - lh * 2) el.scrollTop = y - el.clientHeight + lh * 3;
}

/* ---------------- 点空白处 → 光标落到最近的编辑点 ----------------
   原来点在文档末尾下方的留白上，ProseMirror 不处理，浏览器就把焦点给了 body，
   看起来像“失焦”。这里手动把光标放到离点击点最近的位置（下方就是最后一个可写点）。 */
function blankClickToCaret() {
  document.addEventListener('mousedown', (e) => {
    if (inSourceMode()) return;
    const t = e.target;
    if (!(t instanceof Element)) return;
    if (t.closest('#editor') || t.closest('.cm') || t.closest('.code-lang') ||
        t.closest('input, textarea, button, select, a, .mw-tip')) return;
    // 只处理“页面留白”：body / html / 外层容器
    const blank = t === document.body || t === document.documentElement ||
      t.id === 'wrap' || t.id === 'app' || t.id === 'page' ||
      t.classList.contains('page') || t.classList.contains('editor-wrap');
    if (!blank) return;
    const hit = view.posAtCoords({ left: e.clientX, top: e.clientY });
    const pos = hit ? hit.pos : view.state.doc.content.size;
    const sel = PMSelection.near(view.state.doc.resolve(pos));
    view.dispatch(view.state.tr.setSelection(sel));
    view.focus();
    e.preventDefault();
  }, true);
}

/* ---------------- 宿主 → 页面 ---------------- */

function onHost(msg) {
  const m = typeof msg === 'string' ? JSON.parse(msg) : msg;
  if (!m || !m.cmd) return;
  switch (m.cmd) {
    case 'load': {
      // 迟到的旧 load 直接丢：连续开两个文件（拖 .md 进来、标签切得快）时，
      // 先发的那次可能后到，把新文档的正文盖成旧内容（偶发"拖进来解析不对"）
      const seq = m.loadSeq;
      if (seq != null && S.loadSeq != null && seq < S.loadSeq) break;
      S.loadSeq = seq;
      S.docDir = m.docDir || '';
      setDoc(m.md || '');
      // 首屏渲染完成打点：宿主用来判断「启动 → 出内容」到底花在哪
      requestAnimationFrame(() => post({ type: 'renderDone', ms: Math.round(performance.now()) }));
      break;
    }
    case 'wikiCandidates':
      setWikiCandidates(m.items || []);
      break;
    case 'imageCandidates':
      setImageCandidates(m.items || []);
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
      const map = { '**': 'strong', '*': 'em', '~~': 'strike', '`': 'code', '==': 'highlight' };
      const mark = schema.marks[map[m.mark]];
      if (mark) toggleMark(mark)(view.state, view.dispatch);
      break;
    }
    case 'toParagraph': {
      // 正文：把选中的块（标题/引用/列表项）退回普通段落
      const para = schema.nodes.paragraph;
      if (!setBlockType(para)(view.state, view.dispatch)) {
        const { $from } = view.state.selection;
        for (let d = $from.depth; d > 0; d--) {
          if ($from.node(d).type.name === 'list_item') {
            liftListItem(listItem)(view.state, view.dispatch);
            break;
          }
        }
      }
      view.focus();
      break;
    }
    case 'insert':
      if (m.text) insertSnippet(m.text);
      break;
    case 'setCursor': {
      const pos = Math.max(1, Math.min(view.state.doc.content.size - 1, Number(m.pos) || 1));
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, pos)).scrollIntoView());
      view.focus();
      break;
    }

    case 'confirmAnswer': {
      const w = confirmWaiters.get(Number(m.seq));
      if (w) { confirmWaiters.delete(Number(m.seq)); w(Number(m.index)); }
      break;
    }
    case 'split':
      setSplit(m.mode || 'same', m.md, m.title, m.ratio);
      break;

    case 'replaceInDoc': {
      const n = replaceInDoc(String(m.find || ''), String(m.replace == null ? '' : m.replace));
      post({ type: 'replaceDone', count: n });
      break;
    }
    case 'gotoText': {
      // 目录搜索命中：找到第一处包含这段文字的文本块，选中并滚过去
      const q = String(m.text || '').trim();
      if (!q) break;
      const needle = q.toLowerCase();
      let found = -1;
      view.state.doc.descendants((node, pos) => {
        if (found >= 0) return false;
        if (node.isTextblock) {
          const idx = node.textContent.toLowerCase().indexOf(needle);
          if (idx >= 0) { found = pos + 1 + idx; return false; }
        }
        return true;
      });
      if (found >= 0) {
        view.dispatch(view.state.tr
          .setSelection(TextSelection.create(view.state.doc, found, found + q.length))
          .scrollIntoView());
        view.focus();
      } else {
        post({ type: 'toast', text: '这个文件里没找到「' + q + '」' });
      }
      break;
    }
    case 'alignTables':
      setTablesAligned(m.on !== false);
      break;
    case 'insertTable':
      showTablePicker(view);
      break;
    case 'insertImage': {
      if (m.docDir) S.docDir = m.docDir;
      const src = m.path ? (m.path.startsWith('http') || m.path.startsWith('data:') ? m.path : m.path) : '';
      if (src) {
        const node = schema.nodes.image.create({ src, alt: m.alt || '', title: null });
        const { state } = view;
        const { $from, empty } = state.selection;
        let tr;
        if (empty && $from.parent.isTextblock && $from.parent.content.size === 0) {
          // 空段落里就直接放（用户通常就是这么点的）
          tr = state.tr.replaceSelectionWith(node);
        } else if ($from.parent.isTextblock) {
          // 光标在正文/标题/选中文字里：图片单独成段插在光标处，段落该拆就拆
          const para = schema.nodes.paragraph.create(null, node);
          const { from, to } = state.selection;
          if (empty && $from.parentOffset === 0) {
            // 在段落最前面：插到这段前面（replaceWith 在偏移 0 会多留一个空段落）
            const at = $from.before(1);
            tr = state.tr.insert(at, para);
            tr = tr.setSelection(TextSelection.create(tr.doc, at + 1));
          } else if (empty && $from.parentOffset === $from.parent.content.size) {
            const at = $from.after(1);
            tr = state.tr.insert(at, para);
            tr = tr.setSelection(TextSelection.create(tr.doc, at + 1));
          } else {
            tr = state.tr.replaceWith(from, to, para);
            const inside = Math.min(from + 1, tr.doc.content.size);
            tr = tr.setSelection(TextSelection.create(tr.doc, inside));
          }
        } else {
          // 其他位置（如在块外）：另起一段
          const pos = $from.depth > 0 ? $from.after(1) : state.doc.content.size;
          const para = schema.nodes.paragraph.create(null, node);
          tr = state.tr.insert(pos, para);
          tr = tr.setSelection(TextSelection.create(tr.doc, pos + 1));
        }
        view.dispatch(tr.scrollIntoView());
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
    case 'find':
      openFind(false);
      break;
    case 'findReplace':
      openFind(true);
      break;
    case 'gotoBlock': {
      const raw = String(m.id == null ? '' : m.id);
      let target = Number(raw);
      if (!Number.isFinite(target)) {
        // 也允许按标题文字跳
        let found = null;
        view.state.doc.descendants((n, p2) => {
          if (found == null && n.type.name === 'heading' && n.textContent === raw) found = p2;
        });
        target = found == null ? NaN : found;
      }
      if (Number.isFinite(target) && target >= 0 && target <= view.state.doc.content.size) {
        view.dispatch(view.state.tr.setSelection(selectionNear(view.state.doc, target + 1, 1)));
        scrollBlockToMiddle(target);
        view.focus();
      }
      break;
    }
    default:
      break;
  }
}

if (host && host.addEventListener) host.addEventListener('message', (e) => onHost(e.data));

/* ---------------- 本文件批量替换 ---------------- */

/**
 * 把当前文档里所有 find 换成 replace（大小写不敏感），一次事务完成 —— Ctrl+Z 可整体撤销。
 * 返回替换处数。
 */
function replaceInDoc(find, repl) {
  if (!find) return 0;
  const needle = find.toLowerCase();
  const hits = [];
  view.state.doc.descendants((node, pos) => {
    if (!node.isText) return true;
    const text = node.text || '';
    const lower = text.toLowerCase();
    let i = 0;
    while ((i = lower.indexOf(needle, i)) >= 0) {
      hits.push({ from: pos + i, to: pos + i + find.length, marks: node.marks });
      i += find.length;
    }
    return true;
  });
  if (hits.length === 0) return 0;
  let tr = view.state.tr;
  for (let k = hits.length - 1; k >= 0; k--) {
    const h = hits[k];
    tr = tr.replaceWith(h.from, h.to, repl.length ? schema.text(repl, h.marks) : []);
  }
  view.dispatch(tr);
  view.focus();
  return hits.length;
}


/* ---------------- 分屏（同一文档左右对照 / 并排另一篇） ----------------
   右侧是只读的第二个 ProseMirror 视图：
   - same：镜像当前文档，左侧滚动按比例带动右侧；
   - other：显示宿主送来的另一篇 markdown，滚动独立。
   只读是有意的：两个可编辑视图同时改同一份文档，撤销栈/脏标记/保存语义都会打架。 */

let sideView = null;
let sidePane = null;
let splitMode = 'off';
let splitSyncTimer = null;

/* 分屏比例：右侧栏宽度占窗口的百分比，拖动中间的竖条改它。
   0.2–0.8 之间夹住，太窄两边都没法读。比例由宿主存进设置，下次开分屏沿用。 */
let splitRatio = 0.5;

function applySplitRatio(r) {
  if (typeof r === 'number' && isFinite(r)) splitRatio = Math.min(0.8, Math.max(0.2, r));
  const side = document.getElementById('side');
  const page = document.getElementById('page');
  const gutter = document.getElementById('side-gutter');
  if (!document.body.classList.contains('split')) return;
  if (side) side.style.width = (splitRatio * 100) + '%';
  if (page) page.style.width = ((1 - splitRatio) * 100) + '%';
  if (gutter) gutter.style.right = 'calc(' + (splitRatio * 100) + '% - 3px)';
}

function startGutterDrag(e) {
  e.preventDefault();
  const gutter = e.currentTarget;
  gutter.setPointerCapture(e.pointerId);
  document.body.classList.add('split-drag');

  const move = (ev) => {
    const w = window.innerWidth || 1;
    applySplitRatio((w - ev.clientX) / w);
  };
  const up = (ev) => {
    document.body.classList.remove('split-drag');
    try { gutter.releasePointerCapture(ev.pointerId); } catch { }
    gutter.removeEventListener('pointermove', move);
    gutter.removeEventListener('pointerup', up);
    gutter.removeEventListener('pointercancel', up);
    post({ type: 'splitRatio', ratio: splitRatio });
  };
  gutter.addEventListener('pointermove', move);
  gutter.addEventListener('pointerup', up);
  gutter.addEventListener('pointercancel', up);
}

window.addEventListener('resize', () => applySplitRatio());

function ensureSidePane() {
  if (sidePane) return sidePane;
  sidePane = document.createElement('div');
  sidePane.id = 'side';

  const head = document.createElement('div');
  head.id = 'side-head';
  const titleEl = document.createElement('span');
  titleEl.id = 'side-title';
  const closeEl = document.createElement('button');
  closeEl.id = 'side-close';
  closeEl.textContent = '✕';
  closeEl.title = '关闭分屏';
  // 关闭要在这里收尾：只发消息给宿主的话，页面自己的 #side 没人拆（旧 bug：点 ✕ 没反应）
  closeEl.addEventListener('click', () => splitOff());
  head.appendChild(titleEl);
  head.appendChild(closeEl);

  const page = document.createElement('div');
  page.id = 'side-page';
  const hostEl = document.createElement('div');
  hostEl.id = 'side-editor';
  hostEl.className = 'pm-doc';
  page.appendChild(hostEl);

  sidePane.appendChild(head);
  sidePane.appendChild(page);
  document.body.appendChild(sidePane);

  const gutter = document.createElement('div');
  gutter.id = 'side-gutter';
  gutter.title = '拖动调整分屏比例（双击恢复一半）';
  gutter.addEventListener('pointerdown', startGutterDrag);
  gutter.addEventListener('dblclick', () => { applySplitRatio(0.5); post({ type: 'splitRatio', ratio: 0.5 }); });
  document.body.appendChild(gutter);

  applySplitRatio();
  return sidePane;
}

function renderSide(md, title) {
  ensureSidePane();
  const state = EditorState.create({ doc: parseMarkdown(md || ''), plugins: [] });
  const root = document.getElementById('side-editor');
  if (!sideView) {
    sideView = new EditorView(document.createElement('div'), {
      state,
      editable: () => false,
      nodeViews: editorNodeViews,
    });
    root.replaceChildren(sideView.dom);
  } else {
    sideView.updateState(state);
  }
  // 右侧只读，但要能选中复制：Chromium 里 contenteditable=false 的容器拖不出选区
  // （实测拖完 selection 永远为空），所以把根节点这个属性摘掉，当普通静态 DOM 用。
  sideView.dom.removeAttribute('contenteditable');
  sideView.dom.removeAttribute('tabindex');
  const t = document.getElementById('side-title');
  if (t && title != null) t.textContent = title;
}

function splitOff() {
  splitMode = 'off';
  document.body.classList.remove('split', 'split-drag');
  try { sideView && sideView.destroy(); } catch { }
  sideView = null;
  if (sidePane) sidePane.remove();
  sidePane = null;
  const sideRoot = document.getElementById('side-editor');
  if (sideRoot) sideRoot.replaceChildren();
  // 分隔条和并不存在了 —— 以前只拆 #side，这两样留在页面上：
  // 7px 的分隔条还能悬停出手势/提示，左边 #page 也还是半宽，看着像分屏线没退。
  const gutter = document.getElementById('side-gutter');
  if (gutter) gutter.remove();
  const page = document.getElementById('page');
  if (page) page.style.width = '';
  post({ type: 'splitState', mode: 'off' });
}

function setSplit(mode, md, title, ratio) {
  if (mode === 'off') { splitOff(); return; }
  splitMode = mode;
  document.body.classList.add('split');
  // 每次开都重建，免得旧视图的 DOM 残留
  try { sideView && sideView.destroy(); } catch { }
  sideView = null;
  if (sidePane) { sidePane.remove(); sidePane = null; }
  renderSide(mode === 'same' ? currentMarkdown() : (md || ''),
             title || (mode === 'same' ? '同一文档' : ''));
  applySplitRatio(typeof ratio === 'number' ? ratio : splitRatio);
  post({ type: 'splitState', mode });
}

/* 左侧滚 → 右侧按比例跟上（只读预览没必要双向同步） */
(function initSplitScrollSync() {
  let raf = 0;
  window.addEventListener('scroll', () => {
    if (splitMode !== 'same' || !sidePane) return;
    if (raf) return;
    raf = requestAnimationFrame(() => {
      raf = 0;
      const page = document.getElementById('side-page');
      if (!page) return;
      const sc = document.scrollingElement || document.documentElement;
      const max = Math.max(1, sc.scrollHeight - sc.clientHeight);
      const ratio = sc.scrollTop / max;
      page.scrollTop = ratio * Math.max(0, page.scrollHeight - page.clientHeight);
    });
  }, { passive: true });
})();

/* 编辑时把右侧镜同步过去（节流，别每敲一个字都重建视图） */
function scheduleSideSync() {
  if (splitMode !== 'same') return;
  clearTimeout(splitSyncTimer);
  splitSyncTimer = setTimeout(() => {
    if (splitMode !== 'same') return;
    const page = document.getElementById('side-page');
    const keep = page ? page.scrollTop / Math.max(1, page.scrollHeight - page.clientHeight) : 0;
    renderSide(currentMarkdown());
    if (page) page.scrollTop = keep * Math.max(0, page.scrollHeight - page.clientHeight);
  }, 140);
}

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
  // 表格：PM 在单元格内边距上会把 inside 算成"表格行"，而 mousedown 优先用 inside，
  // 光标就落到表格外面（点不进去、拖拽选不中、格式也就打不上）。pos 本身是对的，
  // 所以这种情况直接把 inside 置 -1，让 PM 用 pos —— 这样原生的拖拽选词也能正常工作。
  {
    const rawPosAtCoords = view.posAtCoords.bind(view);
    view.posAtCoords = (coords) => {
      const r = rawPosAtCoords(coords);
      if (!r || typeof r.inside !== 'number' || r.inside < 0) return r;
      try {
        const $pos = view.state.doc.resolve(r.pos);
        const $in = view.state.doc.resolve(r.inside);
        let inTable = false;
        for (let d = $pos.depth; d > 0; d--) {
          if ($pos.node(d).type.name === 'table') { inTable = true; break; }
        }
        const insideStruct = $in.parent.type.name === 'table_row' || $in.parent.type.name === 'table';
        if (inTable && $pos.parent.isTextblock && insideStruct) return { pos: r.pos, inside: -1 };
      } catch (e) { /* 位置越界原样返回 */ }
      return r;
    };
  }

/* ---------------- 光标进入格式文字时显示 markdown 标记 ----------------
   装饰而已，不动文档：光标落在带 mark 的文字上（或紧挨着）时，
   在两端各挂一个不可编辑的小 span，显示 ** * ` ~~ 和链接的 [](url)。
   这样一眼能看出这块是粗体还是斜体，也方便知道该删什么。 */
const MARK_SYNTAX = {
  strong: ['**', '**'],
  em: ['*', '*'],
  code: ['`', '`'],
  strike: ['~~', '~~'],
  highlight: ['==', '=='],
};

// 行内 code 边界上的光标其实有两个「视觉格」：
//   开头边界：中|`this  （外侧 out） 和 `|this  （代码内 t 前 in）
//   结尾边界：code|`     （代码内 in） 和 `|示例  （外侧 out）
// 逻辑位置只有一个，所以方向键经过边界时要先后停两格（外侧→里侧或里侧→外侧），
// 不能直接跳进代码里或者跳过下一个字。这里用 edgeCaretState 记住当前停在哪一侧，
// ArrowRight/ArrowLeft 在边界上先切 side，切不动了再交回浏览器默认逐字移动。
let imeCompositionActive = false;
let edgeCaretState = { pos: -1, kind: null, side: null };
let edgeCaretLastPos = -1;

function codeEdgeAt(state) {
  const sel = state.selection;
  if (!sel.empty) return null;
  const pos = sel.from;
  const $pos = state.doc.resolve(pos);
  const parent = $pos.parent;
  if (!parent.isTextblock || parent.type.name === 'code_block') return null;
  const isCode = (n) => !!(n && n.marks && n.marks.some((m) => m.type.name === 'code'));
  const beforeCode = isCode($pos.nodeBefore);
  const afterCode = isCode($pos.nodeAfter);
  if (beforeCode === afterCode) return null; // 不在 code 边界，或在 code 内部
  return { pos, kind: afterCode ? 'start' : 'end', parent };
}

function findEdgeCodeEl(view, edge) {
  const domPos = view.domAtPos(edge.pos);
  let p = domPos.node;
  if (p.nodeType !== 1) p = p.parentNode;
  if (!p || !p.querySelectorAll) return null;
  const codes = p.querySelectorAll('code');
  for (const c of codes) {
    let start;
    try { start = view.posAtDOM(c, 0); } catch (e) { continue; }
    const len = c.textContent.length;
    if (edge.kind === 'start' && start === edge.pos) return c;
    if (edge.kind === 'end' && start + len === edge.pos) return c;
  }
  return codes.length === 1 ? codes[0] : null;
}

function setDomCaret(view, node, offset) {
  const doc = view.dom.ownerDocument;
  const dsel = doc.getSelection();
  if (!dsel) return;
  if (dsel.anchorNode === node && dsel.anchorOffset === offset && dsel.isCollapsed) return;
  const range = doc.createRange();
  range.setStart(node, offset);
  range.collapse(true);
  dsel.removeAllRanges();
  dsel.addRange(range);
  // 告诉 PM 我们刚刚挪了 DOM 选区：否则它收到 selectionchange 后读到同一个
  // 逻辑位置，会把 DOM 光标又按默认（mark 内侧）摆回去。
  try { if (view.domSel && view.domSel.read) view.domSel.read(); } catch (e) { }
}

function renderEdgeCaret(view, edge, side) {
  const codeEl = findEdgeCodeEl(view, edge);
  if (!codeEl || !codeEl.parentNode) return;
  const p = codeEl.parentNode;
  if (side === 'in') {
    // 代码内容里的位置：开头边界 = 第一个字前，结尾边界 = 最后一个字后
    let t = codeEl.firstChild;
    while (t && t.nodeType !== 3) t = t.nextSibling;
    if (!t) return;
    setDomCaret(view, t, edge.kind === 'start' ? 0 : t.nodeValue.length);
    return;
  }
  if (edge.kind === 'start') {
    // 外侧：前一段文字的末尾（中|`）；Chrome 把光标放在 contenteditable=false
    // 的 widget 前会被推到 widget 后面，所以用文字节点末尾这个点。
    let prev = codeEl.previousSibling;
    let t = prev && prev.nodeType === 3 ? prev
      : (prev && prev.previousSibling && prev.previousSibling.nodeType === 3 ? prev.previousSibling : null);
    if (t) setDomCaret(view, t, t.nodeValue.length);
    else if (prev) setDomCaret(view, p, Array.prototype.indexOf.call(p.childNodes, prev));
    else setDomCaret(view, p, Array.prototype.indexOf.call(p.childNodes, codeEl));
  } else {
    // 外侧：收尾反引号 widget 之后、后一段文字开头（`|示例）
    let n = codeEl.nextSibling;
    if (n && n.nodeType === 1 && n.classList && n.classList.contains('mark-src')) n = n.nextSibling;
    if (n && n.nodeType === 3) setDomCaret(view, n, 0);
    else if (n) setDomCaret(view, p, Array.prototype.indexOf.call(p.childNodes, n));
    else setDomCaret(view, p, Array.prototype.indexOf.call(p.childNodes, codeEl) + 1);
  }
}

function edgeDesiredMarks(state, edge, side) {
  const $pos = state.doc.resolve(edge.pos);
  const codeNode = edge.kind === 'start' ? $pos.nodeAfter : $pos.nodeBefore;
  const otherNode = edge.kind === 'start' ? $pos.nodeBefore : $pos.nodeAfter;
  if (side === 'in') return codeNode ? codeNode.marks : [];
  // 外侧 = 与 boundaryMarks 一致的两边共同标记（不含 code，通常是空）
  if (!otherNode) return [];
  return otherNode.marks.filter((m) => m.type.name !== 'code' &&
    (!codeNode || codeNode.marks.some((x) => x.eq(m))));
}

// 停在边界里侧（看着在代码内）时打字应带 code；外侧时打字是普通文字。
// boundaryMarks 默认把边界 storedMarks 清空，这里按当前视觉侧覆盖回来。
function syncEdgeStoredMarks(view, edge, side) {
  const desired = edgeDesiredMarks(view.state, edge, side);
  const cur = view.state.storedMarks;
  if (cur && cur.length === desired.length && desired.every((m) => cur.some((x) => x.eq(m)))) return;
  const tr = view.state.tr.setStoredMarks(desired);
  tr.setMeta('addToHistory', false);
  view.dispatch(tr);
}

function nudgeCodeEdgeCaret(view, docEdited) {
  const selFrom = view.state.selection.from;
  const edge = codeEdgeAt(view.state);
  if (view.composing || imeCompositionActive) {
    // 输入法组字中绝不能动 DOM 选区（会把组字打断/把拼音写进文档），
    // 但要记住边界已经挪到哪了：组字期间的文档变化发生在 composing 事务里，
    // 提交那一次 update 的 doc 可能已经相等，靠 docEdited 会判不出来。
    if (edge) {
      if (edgeCaretState.pos >= 0 && edgeCaretState.kind === edge.kind) {
        edgeCaretState = { pos: edge.pos, kind: edge.kind, side: edgeCaretState.side };
      }
      edgeCaretLastPos = edge.pos;
    }
    return;
  }
  if (!edge) {
    edgeCaretState = { pos: -1, kind: null, side: null };
    edgeCaretLastPos = selFrom;
    return;
  }
  const prevEdge = edgeCaretState;
  if (prevEdge.pos >= 0 && prevEdge.kind === edge.kind) {
    // 已经在同一种边界上（位置可能因为打字/删字/输入法提交而挪了 n 格）：
    // 保持在原来那一侧，不能当成「从另一侧走过来」而把光标甩到外侧。
    edgeCaretState = { pos: edge.pos, kind: edge.kind, side: prevEdge.side };
  } else if (prevEdge.pos !== edge.pos || prevEdge.kind !== edge.kind) {
    let side;
    if (edgeCaretLastPos === edge.pos) side = prevEdge.side || 'out';
    else if (edge.kind === 'start') side = edgeCaretLastPos === edge.pos + 1 ? 'in' : 'out';
    else side = edgeCaretLastPos === edge.pos - 1 ? 'in' : 'out';
    edgeCaretState = { pos: edge.pos, kind: edge.kind, side };
  }
  edgeCaretLastPos = edge.pos;
  syncEdgeStoredMarks(view, edge, edgeCaretState.side);
  renderEdgeCaret(view, edge, edgeCaretState.side);
}

// 边界上的方向键：先在同一逻辑位置的两格之间切（外侧 ↔ 里侧），
// 已经在外侧/里侧尽头时返回 false，让浏览器默认逐字移动。
function edgeArrowCommand(dir) {
  return (state, dispatch, view) => {
    if (!view) return false;
    const edge = codeEdgeAt(state);
    if (!edge) return false;
    // 状态的 side 是上一次 renderEdgeCaret/组字跟踪写下的，优先信它：
    // keydown 开头 PM 会 forceFlush，把 DOM 光标重置回 mark 内侧，若按 DOM 判断
    // 会把本来停在外侧的边界误判成里侧。只有状态缺失/不在同一位置时才回退。
    let side = null;
    if (edgeCaretState.pos === edge.pos && edgeCaretState.kind === edge.kind && edgeCaretState.side) {
      side = edgeCaretState.side;
    }
    if (!side) {
      const codeEl = findEdgeCodeEl(view, edge);
      const dsel = view.dom.ownerDocument.getSelection();
      if (codeEl && dsel && dsel.isCollapsed && dsel.anchorNode) {
        side = codeEl.contains(dsel.anchorNode) ? 'in' : 'out';
      }
    }
    if (!side) {
      nudgeCodeEdgeCaret(view);
      if (edgeCaretState.pos !== edge.pos) return false;
      side = edgeCaretState.side;
    }
    edgeCaretState = { pos: edge.pos, kind: edge.kind, side };
    let toggle = false;
    if (dir === 'right') toggle = (edge.kind === 'start' && side === 'out') || (edge.kind === 'end' && side === 'in');
    else toggle = (edge.kind === 'start' && side === 'in') || (edge.kind === 'end' && side === 'out');
    if (!toggle) {
      // 边界外侧再往段落外面走：如果前后已经没有别的块（文档首/尾），
      // 浏览器默认行为在 keydown 开头 forceFlush 后拿着 mark 内侧的 DOM
      // 选区动不了，视觉上光标又落回代码里面，像卡住。这里直接把光标重新
      // 摆回外侧并吃掉按键。
      const $edge = state.doc.resolve(edge.pos);
      let d = $edge.depth;
      while (d > 0 && !$edge.node(d).isTextblock) d--;
      if (d > 0) {
        if (dir === 'right' && edge.kind === 'end' && side === 'out' &&
            edge.pos === $edge.end(d) && $edge.after(d) >= state.doc.content.size) {
          edgeCaretLastPos = edge.pos;
          renderEdgeCaret(view, edge, 'out');
          return true;
        }
        if (dir === 'left' && edge.kind === 'start' && side === 'out' &&
            edge.pos === $edge.start(d) && $edge.before(d) <= 0) {
          edgeCaretLastPos = edge.pos;
          renderEdgeCaret(view, edge, 'out');
          return true;
        }
      }
      return false;
    }
    edgeCaretState.side = side === 'out' ? 'in' : 'out';
    edgeCaretLastPos = edge.pos;
    syncEdgeStoredMarks(view, edge, edgeCaretState.side);
    renderEdgeCaret(view, edge, edgeCaretState.side);
    return true;
  };
}

function codeEdgeCaretPlugin() {
  return new Plugin({
    view(view) {
      // PM 在 composing 状态下如果 state.storedMarks 非空（边界里侧我们设了 code，
      // boundaryMarks 也可能设了 []），收到 input 更新时会 clearComposition 把
      // 输入法组字打断、拼音被当普通文字写进文档。组字开始前先把 storedMarks 清掉，
      // 让 PM 走正常 composition 流程；此时 DOM 光标本身在 <code> 里，提交的字
      // 会按 DOM 上下文带 code mark。
      const doc = view.dom.ownerDocument;
      const onCompStart = (event) => {
        if (!view.dom.contains(event.target)) return;
        imeCompositionActive = true;
        if (!view.state.storedMarks) return;
        const tr = view.state.tr.setStoredMarks(null);
        tr.setMeta('addToHistory', false);
        view.dispatch(tr);
      };
      const onCompEnd = (event) => {
        if (!view.dom.contains(event.target)) return;
        imeCompositionActive = false;
        // 组字结束这次不一定还有新的 state update，主动补一次边界光标渲染/侧别判断
        setTimeout(() => nudgeCodeEdgeCaret(view, false), 0);
      };
      // 挂 document 捕获阶段：必须早于 PM 自己挂在 view.dom 上的 compositionstart
      doc.addEventListener('compositionstart', onCompStart, true);
      doc.addEventListener('compositionend', onCompEnd, true);
      return {
        // 延到当前 update/flush 栈结束之后再摆光标，否则键盘方向键这条路径里
        // PM 的 DOMObserver 会在 flush 末尾把光标又按默认位置写回去。
        update(view, prevState) { const edited = !!(prevState && prevState.doc !== view.state.doc); setTimeout(() => nudgeCodeEdgeCaret(view, edited), 0); },
        destroy() {
          doc.removeEventListener('compositionstart', onCompStart, true);
          doc.removeEventListener('compositionend', onCompEnd, true);
        },
      };
    },
  });
}

function markSrcSpan(text) {
  const el = document.createElement('span');
  el.className = 'mark-src';
  el.textContent = text;
  el.setAttribute('contenteditable', 'false');
  return el;
}

function markSrcPlugin() {
  return new Plugin({
    props: {
      decorations(state) {
        const sel = state.selection;
        const $from = sel.$from;
        if (!$from.parent.isTextblock || $from.parent.type.name === 'code_block') return null;
        const start = $from.start();
        const runs = [];
        $from.parent.forEach((child, offset) => {
          if (!child.isText) return;
          const from = start + offset;
          const to = from + child.nodeSize;
          for (const m of child.marks) {
            const key = m.type.name + ':' + JSON.stringify(m.attrs || {});
            const prev = runs.find((r) => r.key === key && r.to === from);
            if (prev) prev.to = to;
            else runs.push({ key, mark: m, from, to });
          }
        });
        if (!runs.length) return null;

        const decos = [];
        for (const r of runs) {
          // 只在光标落在这段格式里（或正好贴着边界）时露出来
          if (sel.from > r.to || sel.to < r.from) continue;
          const syn = MARK_SYNTAX[r.mark.type.name];
          if (syn) {
            decos.push(Decoration.widget(r.from, markSrcSpan(syn[0]), { side: -1 }));
            decos.push(Decoration.widget(r.to, markSrcSpan(syn[1]), { side: 1 }));
          } else if (r.mark.type.name === 'link') {
            decos.push(Decoration.widget(r.from, markSrcSpan('['), { side: -1 }));
            const href = r.mark.attrs.href || '';
            decos.push(Decoration.widget(r.to, markSrcSpan('](' + href + ')'), { side: 1 }));
          }
        }
        return decos.length ? DecorationSet.create(state.doc, decos) : null;
      },
    },
  });
}

/* ---------------- 补标记：先写内容、再回头在两端补 ** * ` ~~ ----------------
   输入规则只在"收尾标记刚打完、紧贴光标"的那一刻命中。
   先写"粗"再回头补 ** 的时候，两个标记是分两次、在两端打的，
   输入规则永远不会触发。这里在光标离开这个段落/单元格时补一遍：
   把已经是完整成对标记的文本就地转成 mark。 */
const INLINE_MARKS = [
  { type: 'strong', re: /\*\*(?=\S)([^\n]+?\S)\*\*/g, open: 2 },
  { type: 'strike', re: /~~(?=\S)([^\n]+?\S)~~/g, open: 2 },
  { type: 'code', re: /`([^`\n]+)`/g, open: 1 },
  { type: 'em', re: /\*(?=\S)([^*\n]+?\S)\*/g, open: 1 },
];

function textblockAt(selection) {
  const $from = selection.$from;
  for (let d = $from.depth; d > 0; d--) {
    if ($from.node(d).isTextblock) return { pos: $from.before(d) };
  }
  return null;
}

function normalizeMarksInBlock(pos) {
  if (!Number.isFinite(pos) || pos < 0 || pos >= view.state.doc.content.size) return false;
  const node = view.state.doc.nodeAt(pos);
  if (!node || !node.isTextblock || node.type.name === 'code_block') return false;
  const text = node.textContent;
  if (!text) return false;
  if (text.indexOf('*') < 0 && text.indexOf('~~') < 0 && text.indexOf('`') < 0) return false;

  const candidates = [];
  for (const spec of INLINE_MARKS) {
    const markType = schema.marks[spec.type];
    if (!markType) continue;
    spec.re.lastIndex = 0;
    let m;
    while ((m = spec.re.exec(text))) {
      const content = m[1];
      if (!content) continue;
      const start = m.index + spec.open;
      const end = start + content.length;
      if (end > m.index + m[0].length) continue;
      candidates.push({ start, end, markStart: m.index, markEnd: m.index + m[0].length, markType });
    }
  }
  if (!candidates.length) return false;

  // 先按位置排序，再贪心去重叠（** 比 * 先收集，等长时优先）
  candidates.sort((a, b) => a.markStart - b.markStart || b.markEnd - a.markEnd);
  const picked = [];
  let lastEnd = -1;
  for (const c of candidates) {
    if (c.markStart < lastEnd) continue;
    picked.push(c);
    lastEnd = c.markEnd;
  }
  if (!picked.length) return false;

  // 从后往前改，前面的偏移就不会动
  const base = pos + 1;
  let tr = view.state.tr;
  for (let i = picked.length - 1; i >= 0; i--) {
    const f = picked[i];
    const closeLen = f.markEnd - f.end;
    const openLen = f.start - f.markStart;
    if (closeLen > 0) tr = tr.delete(base + f.end, base + f.end + closeLen);
    if (openLen > 0) tr = tr.delete(base + f.markStart, base + f.start);
    const at = base + f.markStart;
    tr = tr.addMark(at, at + (f.end - f.start), f.markType.create());
  }
  try {
    const cur = view.state.selection;
    const mapped = tr.mapping.map(cur.from);
    tr = tr.setSelection(selectionNear(tr.doc, mapped, 1));
    view.dispatch(tr);
  } catch (err) {
    console.warn('补标记失败（忽略这一块）', err);
    return false;
  }
  return true;
}

let lastTextblockPos = null;
function syncMarkedBlock() {
  const cur = textblockAt(view.state.selection);
  const curPos = cur ? cur.pos : null;
  if (lastTextblockPos != null && lastTextblockPos !== curPos) {
    normalizeMarksInBlock(lastTextblockPos);
  }
  lastTextblockPos = curPos;
}
document.addEventListener('selectionchange', syncMarkedBlock);
window.addEventListener('blur', () => {
  if (lastTextblockPos != null) normalizeMarksInBlock(lastTextblockPos);
});

installContextMenu(view, { confirm: askConfirm });
blankClickToCaret();

/* 点到某块（大纲跳转）时，把它放到视口 25% 处（略高于 1/4，读起来不头重脚轻）。
   首节 / 末尾节天然会被浏览器夹到顶端 / 底端 —— 那正是应有的表现，不用特判。 */
function scrollBlockToMiddle(pos, ratio) {
  const size = view.state.doc.content.size;
  const p = Math.max(0, Math.min(pos + 1, size));
  let c = null;
  try { c = view.coordsAtPos(p); } catch { }
  if (!c) return;
  const h = Math.max(0, c.bottom - c.top);
  const vh = window.innerHeight || document.documentElement.clientHeight || 0;
  const desiredTop = vh * (ratio == null ? 0.25 : ratio) - h / 2;
  const delta = c.top - desiredTop;
  if (Math.abs(delta) < 2) return;
  try {
    window.scrollBy({ top: delta, behavior: 'smooth' });
  } catch {
    window.scrollBy(0, delta);
  }
}

/* 表格等宽对齐：把所有表（或指定一张）标成 aligned，序列化时按显示宽度补齐。
   不做成"每次保存都自动对齐"，是因为那会改动用户所有历史文档的字节。 */
function setTablesAligned(aligned) {
  let tr = view.state.tr;
  let n = 0;
  view.state.doc.descendants((node, pos) => {
    if (node.type.name !== 'table') return true;
    if (!!node.attrs.aligned === aligned) return true;
    tr = tr.setNodeMarkup(pos, null, { ...node.attrs, aligned });
    n++;
    return true;
  });
  if (n) view.dispatch(tr.scrollIntoView());
  return n;
}

/* ---------------- 大纲跟随滚动 ----------------
   滚动时算出"当前在屏幕顶部的那一节"（viewport 里 top <= 60 的最后一个标题），
   变了才发一次 {type:'outlineActive', pos} —— 宿主据此高亮侧栏大纲。
   以前只有点击大纲跳正文，反过来没有；用户滚正文时大纲一动不动。 */
let outlineActivePos = null;
let outlineTimer = null;

function currentHeadingPos() {
  let best = null;
  let first = null;
  view.state.doc.descendants((node, pos) => {
    if (node.type.name !== 'heading') return true;
    if (first == null) first = pos;
    let top = null;
    try { const c = view.coordsAtPos(pos + 1); top = c ? c.top : null; } catch { }
    if (top != null && top <= 60) best = pos;   // 已经滚过顶部的最后一个标题
    return true;
  });
  return best != null ? best : first;
}

function scheduleOutlineActive() {
  if (outlineTimer) return;
  outlineTimer = setTimeout(() => {
    outlineTimer = null;
    const pos = currentHeadingPos();
    if (pos == null || pos === outlineActivePos) return;
    outlineActivePos = pos;
    post({ type: 'outlineActive', pos });
  }, 80);
}

window.addEventListener('scroll', scheduleOutlineActive, { passive: true, capture: true });
window.addEventListener('resize', scheduleOutlineActive);

/* ---------------- 从资源管理器拖文件进来 ----------------
   编辑区被 WebView2 的 HWND 盖住，WPF 侧收不到 Drop（airspace），所以在这里接管：
   - 图片：FileReader 读成 dataURL → {type:'imagePaste'}，宿主按设置落盘再回插
   - .md / .txt：File 对象没有路径，用 postMessageWithAdditionalObjects 把真实文件交给宿主
   dragover 必须 preventDefault，否则 WebView2 会直接把拖进来的文件当导航打开。 */
function initFileDrop() {
  const block = (e) => {
    if (!e.dataTransfer) return false;
    const types = Array.from(e.dataTransfer.types || []);
    if (types.indexOf('Files') < 0) return false;
    e.preventDefault();
    e.stopPropagation();
    if (e.dataTransfer) e.dataTransfer.dropEffect = 'copy';
    return true;
  };
  window.addEventListener('dragover', block, true);

  window.addEventListener('drop', (e) => {
    const dt = e.dataTransfer;
    if (!dt) return;
    const files = Array.from(dt.files || []);
    if (!files.length) return;
    block(e);

    const images = files.filter((f) => (f.type || '').indexOf('image/') === 0);
    const docs = files.filter((f) => /\.(md|markdown|mdown|txt)$/i.test(f.name || ''));

    images.forEach((f) => {
      const reader = new FileReader();
      reader.onload = () => post({ type: 'imagePaste', dataUrl: String(reader.result || ''), name: f.name });
      reader.readAsDataURL(f);
    });

    if (docs.length) {
      try {
        const cw = window.chrome && window.chrome.webview;
        if (cw && cw.postMessageWithAdditionalObjects) {
          cw.postMessageWithAdditionalObjects({ type: 'dropFiles' }, docs);
        } else if (cw) {
          cw.postMessage({ type: 'dropFilesUnsupported' });
        }
      } catch { }
    }
  }, true);
}

window.MW = {
  replaceInDoc,
  split: { open: (mode, md, title) => setSplit(mode, md, title), close: () => splitOff(), mode: () => splitMode },
  multicursor: {
    ranges: () => extraRanges(view.state).slice(),
    add: (pos) => addCursor(view, pos),
    clear: () => clearCursors(view),
    composing: () => isComposing(),
  },
  nextCell: (dir) => goToNextCell(dir)(view.state, view.dispatch),
  // 排查用：暴露 prosemirror-tables 的几个定位工具
  tables: { findTable, TableMap, isInTable, goToNextCell },
  alignTables: (on) => setTablesAligned(on !== false),
  outlineProbe: () => ({ current: currentHeadingPos(), last: outlineActivePos }),
  gotoBlock: (pos) => { scrollBlockToMiddle(Number(pos)); },
  debugQuoteBackspace: () => quoteBackspace(view.state, view.dispatch),
  debugArrows: (k) => tableArrows(view, { key: k }),
  debugExit: (d) => exitTable(view, d),
  debugEdges2: () => blockEdges(view),
  debugEdge: () => ({
    focus: view.hasFocus(),
    active: document.activeElement && document.activeElement.className,
    inTable: isInTable(view.state),
    up: view.endOfTextblock('up'),
    down: view.endOfTextblock('down'),
    left: view.endOfTextblock('left'),
    right: view.endOfTextblock('right'),
    from: view.state.selection.from,
  }),
  prefs: (m) => applyPrefs(m),
  toggleSource: () => toggleSource(),
  toMarkdown: () => currentMarkdown(),
  pm: { TextSelection },
  loadText: (md) => setDoc(md),
  view: () => view,
  schema,
};

initFileDrop();

post({ type: 'ready' });
