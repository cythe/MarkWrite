import { Plugin, PluginKey, TextSelection } from 'prosemirror-state';
import { Decoration, DecorationSet } from 'prosemirror-view';
import { schema } from './schema.js';

/*
 * 多光标（实验）：Ctrl + 左键点出一堆额外的插入点，打字/删除/回车同步作用到每一个点。
 *
 * 设计取舍：
 * - 主选区仍然是 ProseMirror 自己的 Selection（原生行为全部保留），
 *   额外的光标只存在插件 state 里，用 widget decoration 画竖线。
 * - 所有修改在**同一个事务**里做完（位置降序依次应用，前面的编辑不影响后面的坐标），
 *   所以 Ctrl+Z 一次就能整体撤销。
 * - 中文输入法（composition）期间完全不接管：拼音半成品只会落在主光标，
 *   上屏（compositionend）之后再把这段文字补到其它光标 —— 否则会出现「women我们」。
 */

export const mcKey = new PluginKey('multicursor');

let composing = null;   // { pos }：composition 开始时的主光标位置

export const isComposing = () => !!composing;

const isOn = (state) => (mcKey.getState(state)?.ranges?.length ?? 0) > 0;
export const extraRanges = (state) => mcKey.getState(state)?.ranges ?? [];

/** 把额外光标映射过事务（前面的编辑会让位置漂移） */
function mapRanges(tr, ranges) {
  const out = [];
  for (const r of ranges) {
    // 零宽光标用 assoc=1 贴到刚插入的文字后面；有选区时起点 -1、终点 1
    const from = tr.mapping.map(r.from, r.from === r.to ? 1 : -1);
    const to = r.from === r.to ? from : tr.mapping.map(r.to, 1);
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

  const targets = [{ from: state.selection.from, to: state.selection.to }]
    .concat(extras)
    // 从后往前改：前面的坐标不会被后面的改动影响
    .sort((a, b) => b.from - a.from);

  let tr = state.tr;
  for (const t of targets) {
    if (t.from > tr.doc.content.size || t.to > tr.doc.content.size) continue;
    tr = build(tr, t);
  }

  const cursorPos = tr.mapping.map(state.selection.from, 1);
  tr = tr.setSelection(TextSelection.create(tr.doc, Math.min(cursorPos, tr.doc.content.size - 1)));
  view.dispatch(tr);
  return true;
}

/** 插入文字（打字走这里；composition 期间不会被调用） */
export function insertAll(view, text) {
  if (!isOn(view.state)) return false;
  return editAll(view, (tr, t) => tr.replaceWith(t.from, t.to, text.length ? schema.text(text) : []));
}

/** 删除：dir = -1 退格，1 删后；跨块边界不越界（避免一下删掉整块） */
export function deleteAll(view, dir) {
  if (!isOn(view.state)) return false;
  return editAll(view, (tr, t) => {
    if (t.from !== t.to) return tr.delete(t.from, t.to);
    const $pos = tr.doc.resolve(t.from);
    if (dir < 0) {
      if ($pos.parentOffset === 0) return tr;      // 段首退格交给原生（合并段落）
      return tr.delete(t.from - 1, t.from);
    }
    if ($pos.parentOffset >= $pos.parent.content.size) return tr;
    return tr.delete(t.from, t.from + 1);
  });
}

/** 回车：每个光标处都拆段落（代码块里插换行） */
export function enterAll(view) {
  if (!isOn(view.state)) return false;
  return editAll(view, (tr, t) => {
    let tr2 = t.from !== t.to ? tr.delete(t.from, t.to) : tr;
    const $from = tr2.doc.resolve(t.from);
    if ($from.parent.type.name === 'code_block') return tr2.insertText('\n', t.from);
    return tr2.split(t.from, 1);
  });
}

/** 额外光标用 decoration 画（主光标由 PM 自己渲染） */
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
  else extras.push({ from: pos, to: pos });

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
        // 显式设置（加/删/清光标）就用给的值；其余情况（含我们自己的编辑事务）按 mapping 平移
        if (meta && Array.isArray(meta.ranges)) return { ranges: meta.ranges };
        let ranges = mapRanges(tr, prev.ranges);
        // 换了选区（用户点了别处 / 全选）就收掉与主光标重合的那些
        if (!tr.docChanged && !newState.selection.eq(oldState.selection) && ranges.length) {
          ranges = ranges.filter((r) => r.from !== newState.selection.from || r.to !== newState.selection.to);
        }
        return { ranges };
      },
    },

    // 中文输入法：必须用 capture 阶段的原生监听，否则上屏文字会走 handleTextInput 跑到每个光标上
    view(view) {
      const blockText = () => {
        try { return view.state.selection.$from.parent.textContent; } catch { return ''; }
      };
      const onStart = () => { composing = { pos: view.state.selection.from }; };
      // 上屏后不做任何回放：把上屏文字补到其它光标很容易重复（不同输入法的 composition 事件
      // 次数和时序都不一样，补一次就可能变成「women我们」）。这版只保证「不污染」，
      // 中文输入时文字只落在主光标，其它光标原地不动。
      const onEnd = () => { composing = null; };
      view.dom.addEventListener('compositionstart', onStart, true);
      view.dom.addEventListener('compositionend', onEnd, true);
      return {
        destroy() {
          view.dom.removeEventListener('compositionstart', onStart, true);
          view.dom.removeEventListener('compositionend', onEnd, true);
        },
      };
    },

    props: {
      // composition 期间不挂任何装饰：往里插 widget/inline decoration 会让浏览器重排正在
      // 组词的那段 DOM，输入法就会把拼音当正文再插一遍（表现成「wo'men我们」）。
      decorations: (state) => (composing ? DecorationSet.empty : buildDecorations(state)),

      handleDOMEvents: {
        // Ctrl/Cmd + 左键加光标（普通点击交给 PM 自己，换选区时多余光标会自动收掉）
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

      handleTextInput(view, from, to, text) {
        if (composing) return false;        // 输入法上屏：交给浏览器/PM 原生
        if (!isOn(view.state)) return false;
        return insertAll(view, text);
      },

      handleKeyDown(view, e) {
        if (!isOn(view.state)) return false;
        if (composing) return false;        // 输入法编辑中：让原生处理
        if (e.key === 'Escape') { clearCursors(view); return true; }
        if (e.key === 'Backspace') return deleteAll(view, -1);
        if (e.key === 'Delete') return deleteAll(view, 1);
        if (e.key === 'Enter' && !e.shiftKey && !e.ctrlKey && !e.metaKey) return enterAll(view);
        return false;
      },
    },
  });
}
