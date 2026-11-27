import { Plugin, PluginKey, TextSelection } from 'prosemirror-state';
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

let composing = null;
// PM 给输入法事务打的 composition 标记（数字 id）。我们后续补字时套同一个 id，
// prosemirror-history 才会把两笔事务并进同一个 undo 组，撤销一次就全撤。
let lastCompositionMeta = null;

export function noteCompositionMeta(v) { if (v != null) lastCompositionMeta = v; }   // { pos }：composition 开始时的主光标位置

export const isComposing = () => !!composing;

const isOn = (state) => (mcKey.getState(state)?.ranges?.length ?? 0) > 0;
export const extraRanges = (state) => mcKey.getState(state)?.ranges ?? [];

/**
 * 这次 composition 到底往主光标里插了什么：拿「组词前」和「上屏后」的同一段文字对比，
 * 去掉公共前后缀，剩下的就是新上屏的文字（拼音半成品已被替换掉，不会算进来）。
 */
function diffInserted(before, after) {
  if (!after || after === before) return '';
  let i = 0;
  while (i < before.length && i < after.length && before[i] === after[i]) i++;
  let j = 0;
  while (j < before.length - i && j < after.length - i &&
         before[before.length - 1 - j] === after[after.length - 1 - j]) j++;
  return after.slice(i, after.length - j);
}

/** 只往额外光标插入文字（主光标已经由输入法写好了） */
export function insertIntoCursors(view, text) {
  const extras = extraRanges(view.state);
  if (extras.length === 0 || !text) return false;
  const targets = extras.slice().sort((a, b) => b.from - a.from);
  let tr = view.state.tr;
  if (lastCompositionMeta != null) tr.setMeta('composition', lastCompositionMeta);
  for (const t of targets) {
    if (t.from > tr.doc.content.size) continue;
    if (t.from !== t.to) tr = tr.delete(t.from, t.to);
    tr = tr.insertText(text, t.from);
  }
  view.dispatch(tr);
  lastCompositionMeta = null;   // 用完即清，避免以后的普通编辑被并进这一组
  return true;
}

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
      const onStart = () => { composing = { pos: view.state.selection.from, before: blockText() }; };
      // 不能在 capture 阶段立刻清掉 composing：Chromium 的顺序是 compositionend → input（上屏文字），
      // 这中间 PM 还可能调 handleTextInput。一旦此时认为「不在组词」，上屏文字就会被当成普通输入
      // 插到每个光标上，同时把组词中的拼音提前落成正文 —— 就是「wo'men我们」。
      const onEnd = () => {
        const before = composing?.before ?? null;
        // 先让 PM 把上屏文字替换进文档，再补到其它光标（早一步就会出现「wo'men我们」）
        setTimeout(() => {
          composing = null;
          if (before != null && isOn(view.state)) {
            const text = diffInserted(before, blockText());
            if (text) insertIntoCursors(view, text);
          }
          schedule();
        }, 0);
      };
      view.dom.addEventListener('compositionstart', onStart, true);
      view.dom.addEventListener('compositionend', onEnd, true);

      /* 额外光标画在文档之外的浮层里（position:fixed + coordsAtPos）：
         用 decoration 画的话，每敲一个字 positions 都会变、decoration 重建，
         PM 就会重排正在组词的那段 DOM，输入法把拼音再插一遍 —— 「wo'men我们」就是这么来的。 */
      const layer = document.createElement('div');
      layer.className = 'mc-layer';
      document.body.appendChild(layer);

      let raf = 0;
      const draw = () => {
        raf = 0;
        layer.textContent = '';
        if (composing) return;                       // 组词期间不画，避免任何视觉抖动
        const extras = extraRanges(view.state);
        if (extras.length === 0) return;
        let top = Infinity, bottom = -Infinity;
        for (const r of extras) {
          let c;
          try { c = view.coordsAtPos(r.from); } catch { continue; }
          const el = document.createElement('span');
          el.className = 'mc-caret';
          el.style.left = c.left + 'px';
          el.style.top = c.top + 'px';
          el.style.height = Math.max(12, c.bottom - c.top) + 'px';
          layer.appendChild(el);
          top = Math.min(top, c.top);
          bottom = Math.max(bottom, c.bottom);
        }
      };
      const schedule = () => { if (!raf) raf = requestAnimationFrame(draw); };

      const onScroll = () => schedule();
      window.addEventListener('scroll', onScroll, true);
      window.addEventListener('resize', onScroll);
      // coordsAtPos 依赖布局，没有事件时也慢速校准一下
      const timer = setInterval(schedule, 400);
      schedule();

      return {
        update() { schedule(); },
        destroy() {
          clearInterval(timer);
          window.removeEventListener('scroll', onScroll, true);
          window.removeEventListener('resize', onScroll);
          view.dom.removeEventListener('compositionstart', onStart, true);
          view.dom.removeEventListener('compositionend', onEnd, true);
          if (raf) cancelAnimationFrame(raf);
          layer.remove();
        },
      };
    },

    props: {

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
