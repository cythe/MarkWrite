import { Plugin, PluginKey, TextSelection } from 'prosemirror-state';
import { Decoration, DecorationSet } from 'prosemirror-view';
import { schema } from './schema.js';

/*
 * 多光标（实验）：Ctrl + 左键点出一堆额外的插入点，打字/删除同步作用到每一个点。
 *
 * 设计取舍：
 * - 主选区仍然是 ProseMirror 自己的 Selection（原生行为全部保留），
 *   额外的光标只存在插件 state 里，用 widget decoration 画竖线。
 * - 所有修改在**同一个事务**里做完（位置降序依次应用，前面的编辑不会影响后面的坐标），
 *   所以 Ctrl+Z 一次就能整体撤销。
 * - 中文输入法（composition）期间不接管：汉语拼音的半成品只会落在主光标处，
 *   composition 结束后不会回放到其它光标（多光标 + IME 的同步交给以后再做）。
 */

export const mcKey = new PluginKey('multicursor');

const isOn = (state) => (mcKey.getState(state)?.ranges?.length ?? 0) > 0;
export const extraRanges = (state) => mcKey.getState(state)?.ranges ?? [];

/** 把额外光标映射过事务（前面的编辑会让位置漂移） */
function mapRanges(tr, ranges) {
  const out = [];
  for (const r of ranges) {
    // 光标（零宽）用 assoc=1 贴到刚插入的文字后面；有选区时起点 -1、终点 1
    const from = tr.mapping.map(r.from, r.from === r.to ? 1 : -1);
    const to = r.from === r.to ? from : tr.mapping.map(r.to, 1);
    // 位置上已经被删掉的直接丢掉，避免插到非法位置
    if (from > tr.doc.content.size || to > tr.doc.content.size || from > to) continue;
    if (out.some((o) => o.from === from && o.to === to)) continue;
    out.push({ from, to });
  }
  return out;
}

/** 一次事务里对所有光标（主选区 + 额外光标）执行同样的编辑 */
function editAll(view, build) {
  const { state } = view;
  const extras = extraRanges(state);
  if (extras.length === 0) return false;

  const targets = [{ from: state.selection.from, to: state.selection.to, main: true }]
    .concat(extras.map((r) => ({ from: r.from, to: r.to, main: false })))
    // 从后往前改：这样前面的坐标不会被后面的改动影响
    .sort((a, b) => b.from - a.from);

  let tr = state.tr;
  for (const t of targets) {
    const before = tr.doc.content.size;
    if (t.from > before || t.to > before) continue;
    tr = build(tr, t);
  }

  // 主光标落到它自己那段编辑的后面
  const cursorPos = tr.mapping.map(state.selection.from, 1);
  const sel = TextSelection.create(tr.doc, Math.min(cursorPos, tr.doc.content.size - 1));
  tr = tr.setSelection(sel);
  view.dispatch(tr);
  return true;
}

/** 插入文字（打字、粘贴纯文本都走这里） */
export function insertAll(view, text) {
  if (!isOn(view.state)) return false;
  return editAll(view, (tr, t) =>
    tr.replaceWith(t.from, t.to, text.length ? schema.text(text) : []));
}

/** 删除：dir = -1 退格，1 删后；跨块边界不越界（避免一下删掉整块） */
export function deleteAll(view, dir) {
  if (!isOn(view.state)) return false;
  return editAll(view, (tr, t) => {
    if (t.from !== t.to) return tr.delete(t.from, t.to);      // 先吃掉选区
    const $pos = tr.doc.resolve(t.from);
    if (dir < 0) {
      if ($pos.parentOffset === 0) return tr;                  // 段首退格交给原生（合并段落）
      return tr.delete(t.from - 1, t.from);
    }
    if ($pos.parentOffset >= $pos.parent.content.size) return tr;
    return tr.delete(t.from, t.from + 1);
  });
}

/** 回车：每个光标处都拆段落（代码块里就插换行） */
export function enterAll(view) {
  if (!isOn(view.state)) return false;
  return editAll(view, (tr, t) => {
    if (t.from !== t.to) tr = tr.delete(t.from, t.to);
    const $from = tr.doc.resolve(t.from);
    if ($from.parent.type.name === 'code_block') return tr.insertText('\n', t.from);
    return tr.split(t.from, 1);
  });
}

/** 用一条装饰画额外光标（主光标由 PM 自己渲染） */
function buildDecorations(state) {
  const extras = extraRanges(state);
  if (extras.length === 0) return DecorationSet.empty;
  const decos = [];
  for (const r of extras) {
    if (r.from !== r.to) {
      decos.push(Decoration.inline(r.from, r.to, { class: 'mc-selection' }));
      decos.push(Decoration.widget(r.to, caretNode(), { side: 1 }));
    } else {
      decos.push(Decoration.widget(r.from, caretNode(), { side: 1 }));
    }
  }
  return DecorationSet.create(state.doc, decos);
}

function caretNode() {
  const el = document.createElement('span');
  el.className = 'mc-caret';
  return el;
}

/** Ctrl+左键：加一个光标点（点在已有光标上则取消） */
function toggleCursor(view, pos) {
  const extras = extraRanges(view.state).slice();
  const idx = extras.findIndex((r) => r.from === pos && r.to === pos);
  if (idx >= 0) extras.splice(idx, 1);
  else if (pos !== view.state.selection.from || view.state.selection.to !== pos) extras.push({ from: pos, to: pos });

  const tr = view.state.tr;
  tr.setMeta(mcKey, { ranges: extras });
  view.dispatch(tr);
  return true;
}

/** 供测试/宿主用：按文档位置加一个光标 */
export function addCursor(view, pos) {
  return toggleCursor(view, pos);
}

export function clearCursors(view) {
  if (!isOn(view.state)) return false;
  const tr = view.state.tr;
  tr.setMeta(mcKey, { ranges: [] });
  view.dispatch(tr);
  return true;
}

export function multiCursorPlugin() {
  return new Plugin({
    key: mcKey,
    state: {
      init: () => ({ ranges: [] }),
      apply(tr, prev, oldState, newState) {
        const meta = tr.getMeta(mcKey);
        let ranges = meta?.ranges ?? prev.ranges;
        if (meta && Array.isArray(meta.ranges)) return { ranges: meta.ranges };
        ranges = mapRanges(tr, prev.ranges);
        // 换了选区（用户点了别处 / 全选）就收掉多余光标，避免“看得到但改不到”
        if (!tr.docChanged && !newState.selection.eq(oldState.selection) && ranges.length) {
          // 只保留与主选区不重叠的
          ranges = ranges.filter((r) => r.from !== newState.selection.from || r.to !== newState.selection.to);
        }
        return { ranges };
      },
    },
    props: {
      decorations: (state) => buildDecorations(state),

      handleDOMEvents: {
        // Ctrl/Cmd + 左键加光标；点空白或普通点击时收掉（普通点击交给 PM 自己）
        mousedown(view, e) {
          if (!(e.ctrlKey || e.metaKey) || e.button !== 0) return false;
          const pos = view.posAtCoords({ left: e.clientX, top: e.clientY });
          if (!pos) return false;
          e.preventDefault();
          toggleCursor(view, pos.pos);
          view.focus();
          return true;
        },
      },

      // 打字同步
      handleTextInput(view, from, to, text) {
        if (!isOn(view.state)) return false;
        return insertAll(view, text);
      },

      handleKeyDown(view, e) {
        if (!isOn(view.state)) {
          if (e.key === 'Escape') return false;
          return false;
        }
        if (e.key === 'Escape') { clearCursors(view); return true; }
        if (e.key === 'Backspace') return deleteAll(view, -1);
        if (e.key === 'Delete') return deleteAll(view, 1);
        if (e.key === 'Enter' && !e.shiftKey && !e.ctrlKey && !e.metaKey) return insertAll(view, '\n');
        return false;
      },
    },
  });
}
