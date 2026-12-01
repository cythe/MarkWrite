/**
 * 编辑区右键菜单。
 *
 * 版式（三行按钮 + 两个级联菜单）：
 *   | 剪切 | 复制 | 粘贴 | 删除 |
 *   |  B  |  I  | </> |  L  |
 *   | 引用 | 有序列表 | 无序列表 | 任务列表 |
 *   当前标题级别 ▸ 一级…六级 / 正文
 *   插入 ▸ 图像 / 水平分割线 / 表格 / 代码块 / 公式块 / 双链
 *
 * 全部用 button 做，图标 + title 提示（悬停能看到"加粗/斜体/代码/链接/引用/…"）。
 */
import { toggleMark, setBlockType, wrapIn, lift } from 'prosemirror-commands';
import { wrapInList } from 'prosemirror-schema-list';
import { TextSelection, NodeSelection, Selection as PMSelection } from 'prosemirror-state';
import { schema } from './schema.js';
import { isInTable } from 'prosemirror-tables';
import { openTableMenu } from './tablemenu.js';

const ITEM_HINT = {
  cut: '剪切（Ctrl+X）',
  copy: '复制（Ctrl+C）',
  paste: '粘贴（Ctrl+V）',
  del: '删除',
  bold: '加粗（Ctrl+B）',
  italic: '斜体（Ctrl+I）',
  code: '行内代码（Ctrl+E）',
  link: '链接',
  quote: '引用',
  ol: '有序列表',
  ul: '无序列表',
  task: '任务列表',
};

function mk(tag, cls, text) {
  const el = document.createElement(tag);
  if (cls) el.className = cls;
  if (text != null) el.textContent = text;
  return el;
}

function btn(label, title, onClick, extraClass) {
  const b = document.createElement('button');
  b.type = 'button';
  b.className = 'cm-btn' + (extraClass ? ' ' + extraClass : '');
  b.innerHTML = label;
  b.title = title;
  b.addEventListener('mousedown', (e) => { e.preventDefault(); e.stopPropagation(); });
  b.addEventListener('click', (e) => { e.preventDefault(); e.stopPropagation(); onClick(b); });
  return b;
}

/* ---------- 具体命令 ---------- */

function setTaskItems(view, checked) {
  const { state } = view;
  const targets = [];
  state.doc.nodesBetween(state.selection.from, state.selection.to, (node, pos) => {
    if (node.type.name === 'list_item') targets.push(pos);
  });
  // 光标在列表项里但 nodesBetween 没覆盖到时，往前找一层
  if (!targets.length) {
    const { $from } = state.selection;
    for (let d = $from.depth; d > 0; d--) {
      if ($from.node(d).type.name === 'list_item') { targets.push($from.before(d)); break; }
    }
  }
  if (!targets.length) return false;
  let tr = state.tr;
  for (const pos of targets) {
    const node = state.doc.nodeAt(pos);
    if (node && node.type.name === 'list_item') tr = tr.setNodeMarkup(pos, null, { ...node.attrs, checked });
  }
  view.dispatch(tr);
  return true;
}

function inTaskList(state) {
  const { $from } = state.selection;
  for (let d = $from.depth; d > 0; d--) {
    const n = $from.node(d);
    if (n.type.name === 'list_item') return n.attrs.checked != null;
  }
  return false;
}

function toggleTask(view) {
  if (inTaskList(view.state)) return setTaskItems(view, null);
  if (!wrapInList(schema.nodes.bullet_list)(view.state, view.dispatch)) return false;
  // 包成无序列表之后再统一打上 checked=false（分两步做，位置才稳）
  requestAnimationFrame(() => setTaskItems(view, false));
  return true;
}

function makeTable(rows, cols) {
  const cell = (type, text) => type.create(null, schema.nodes.paragraph.create(null, text ? schema.text(text) : null));
  const headCells = [];
  for (let c = 0; c < cols; c++) headCells.push(cell(schema.nodes.table_header, '列' + (c + 1)));
  const rowNodes = [schema.nodes.table_row.create(null, headCells)];
  for (let r = 1; r < rows; r++) {
    const cells = [];
    for (let c = 0; c < cols; c++) cells.push(cell(schema.nodes.table_cell, ' '));
    rowNodes.push(schema.nodes.table_row.create(null, cells));
  }
  return schema.nodes.table.create({ aligns: [] }, rowNodes);
}


/* ---------- 插入表格：选行列数的网格 ---------- */
const TABLE_GRID_MAX = 8;
function openTablePicker(view, closeAll) {
  const panel = mk('div', 'cm-table-picker');
  const label = mk('div', 'cm-table-label', '插入表格');
  const hint = mk('div', 'cm-table-hint', '选择行列数');
  const grid = mk('div', 'cm-table-grid');
  const cells = [];
  for (let r = 1; r <= TABLE_GRID_MAX; r++) {
    for (let c = 1; c <= TABLE_GRID_MAX; c++) {
      const cell = mk('div', 'cm-table-cell');
      cell.dataset.r = String(r);
      cell.dataset.c = String(c);
      cell.title = r + ' 行 × ' + c + ' 列';
      cell.addEventListener('mouseenter', () => paint(r, c));
      cell.addEventListener('mousedown', (e) => { e.preventDefault(); e.stopPropagation(); });
      cell.addEventListener('click', (e) => {
        e.preventDefault();
        e.stopPropagation();
        closeAll();
        insertBlock(view, makeTable(r, c));
      });
      grid.appendChild(cell);
      cells.push(cell);
    }
  }
  const paint = (rows, cols) => {
    for (const cell of cells) {
      const r = +cell.dataset.r;
      const c = +cell.dataset.c;
      cell.classList.toggle('on', r <= rows && c <= cols);
    }
    hint.textContent = rows + ' 行 × ' + cols + ' 列';
  };
  panel.append(label, hint, grid);
  grid.addEventListener('mouseleave', () => paint(0, 0));
  return panel;
}

function insertBlock(view, node) {
  const { state } = view;
  const { $from } = state.selection;
  // 插在当前块之后，光标跟进去
  const pos = $from.depth >= 1 ? $from.after(1) : $from.pos;
  const tr = state.tr.insert(pos, node);
  view.dispatch(tr.setSelection(PMSelection.near(tr.doc.resolve(Math.min(pos + 1, tr.doc.content.size)))));
  view.focus();
}

function applyLink(view, href) {
  const { state } = view;
  const mark = schema.marks.link.create({ href, title: null });
  const { from, to, empty } = state.selection;
  if (empty) {
    const text = state.doc.textBetween(from, to) || href;
    view.dispatch(state.tr.insertText(text, from, to).addMark(from, from + text.length, mark));
  } else {
    view.dispatch(state.tr.addMark(from, to, mark));
  }
  view.focus();
}

/* ---------- 菜单本体 ---------- */

export function installContextMenu(view, helpers) {
  const confirmFn = (helpers && helpers.confirm) || null;
  let menu = null;
  let submenu = null;
  let linkInput = null;

  const close = () => {
    if (submenu) { submenu.remove(); submenu = null; }
    if (menu) { menu.remove(); menu = null; }
    linkInput = null;
  };

  const place = (el, x, y) => {
    el.style.left = '0px';
    el.style.top = '0px';
    document.body.appendChild(el);
    const r = el.getBoundingClientRect();
    const left = Math.min(x, window.innerWidth - r.width - 8);
    const top = Math.min(y, window.innerHeight - r.height - 8);
    el.style.left = Math.max(6, left) + 'px';
    el.style.top = Math.max(6, top) + 'px';
  };

  const openSubmenu = (anchor, items) => {
    if (submenu) { submenu.remove(); submenu = null; }
    const panel = mk('div', 'cm-sub');
    for (const it of items) {
      const row = mk('button', 'cm-sub-item', it.label);
      row.type = 'button';
      row.title = it.title || it.label;
      if (it.checked) row.classList.add('on');
      row.addEventListener('mousedown', (e) => { e.preventDefault(); e.stopPropagation(); });
      row.addEventListener('click', (e) => {
        e.preventDefault();
        e.stopPropagation();
        // keepOpen：这个动作要接着弹自己的界面（比如插入表格的行列选择）
        if (!it.keepOpen) close();
        it.run();
      });
      panel.appendChild(row);
    }
    const r = anchor.getBoundingClientRect();
    place(panel, r.right + 2, r.top);
    submenu = panel;
  };

  const sep = () => mk('div', 'cm-sep');

  // 插入表格：先把二级菜单换成行列选择网格
  const openTablePickerInline = (v) => {
    if (!submenu) return;
    const panel = openTablePicker(v, close);
    const r = submenu.getBoundingClientRect();
    submenu.remove();
    submenu = null;
    place(panel, r.left, r.top);
    submenu = panel;
    // 选完面板自己会 close()，这里把它挂到 submenu 上只是复用关闭逻辑
  };

  const build = () => {
    const box = mk('div', 'cm');
    box.addEventListener('contextmenu', (e) => e.preventDefault());
    box.addEventListener('mousedown', (e) => e.stopPropagation());

    // 第一行：剪切 / 复制 / 粘贴 / 删除
    const row1 = mk('div', 'cm-row');
    row1.append(
      btn('剪切', ITEM_HINT.cut, () => { close(); document.execCommand('cut'); }),
      btn('复制', ITEM_HINT.copy, () => { close(); document.execCommand('copy'); }),
      btn('粘贴', ITEM_HINT.paste, () => { close(); pasteFromClipboard(view); }),
      btn('删除', ITEM_HINT.del, () => {
        const { state } = view;
        close();
        if (!state.selection.empty) view.dispatch(state.tr.deleteSelection());
      }),
    );
    box.appendChild(row1);

    // 第二行：B / I / </> / L
    const row2 = mk('div', 'cm-row');
    row2.append(
      btn('<b>B</b>', ITEM_HINT.bold, () => { close(); toggleMark(schema.marks.strong)(view.state, view.dispatch); view.focus(); }, 'bold'),
      btn('<i>I</i>', ITEM_HINT.italic, () => { close(); toggleMark(schema.marks.em)(view.state, view.dispatch); view.focus(); }, 'italic'),
      btn('&lt;/&gt;', ITEM_HINT.code, () => { close(); toggleMark(schema.marks.code)(view.state, view.dispatch); view.focus(); }, 'code'),
      btn('L', ITEM_HINT.link, (b) => { openLinkInput(view, box, b); }, 'link'),
    );
    box.appendChild(row2);

    // 第三行：引用 / 有序列表 / 无序列表 / 任务列表
    const row3 = mk('div', 'cm-row');
    row3.append(
      btn('❝', ITEM_HINT.quote, () => {
        close();
        const { state } = view;
        if (!wrapIn(schema.nodes.blockquote)(state, view.dispatch)) lift(state, view.dispatch);
        view.focus();
      }, 'quote'),
      btn('1.', ITEM_HINT.ol, () => { close(); wrapInList(schema.nodes.ordered_list)(view.state, view.dispatch); view.focus(); }, 'ol'),
      btn('•', ITEM_HINT.ul, () => { close(); wrapInList(schema.nodes.bullet_list)(view.state, view.dispatch); view.focus(); }, 'ul'),
      btn('☑', ITEM_HINT.task, () => { close(); toggleTask(view); view.focus(); }, 'task'),
    );
    box.appendChild(row3);

    box.appendChild(sep());

    // 当前标题级别（级联）
    const headingRow = mk('button', 'cm-item cm-has-sub', '当前标题级别');
    headingRow.type = 'button';
    headingRow.title = '把当前段落设成标题级别';
    headingRow.addEventListener('mousedown', (e) => { e.preventDefault(); e.stopPropagation(); });
    headingRow.addEventListener('click', (e) => { e.preventDefault(); e.stopPropagation(); });
    headingRow.addEventListener('mouseenter', () => {
      const cur = currentHeadingLevel(view.state);
      const items = [];
      for (let lv = 1; lv <= 6; lv++) {
        items.push({
          label: ['一', '二', '三', '四', '五', '六'][lv - 1] + '级标题',
          checked: cur === lv,
          run: () => { setBlockType(schema.nodes.heading, { level: lv })(view.state, view.dispatch); view.focus(); },
        });
      }
      items.push({
        label: '正文',
        checked: cur === 0,
        run: () => { setBlockType(schema.nodes.paragraph)(view.state, view.dispatch); view.focus(); },
      });
      openSubmenu(headingRow, items);
    });
    box.appendChild(headingRow);

    // 插入（级联）
    const insertRow = mk('button', 'cm-item cm-has-sub', '插入');
    insertRow.type = 'button';
    insertRow.title = '插入图片、表格、代码块…';
    insertRow.addEventListener('mousedown', (e) => { e.preventDefault(); e.stopPropagation(); });
    insertRow.addEventListener('click', (e) => { e.preventDefault(); e.stopPropagation(); });
    insertRow.addEventListener('mouseenter', () => {
      openSubmenu(insertRow, [
        { label: '图像', run: () => { post({ type: 'pickImage' }); } },
        { label: '水平分割线', run: () => { insertBlock(view, schema.nodes.horizontal_rule.create()); } },
        { label: '表格', keepOpen: true, run: () => { openTablePickerInline(view); } },
        { label: '代码块', run: () => { insertBlock(view, schema.nodes.code_block.create({ params: '' })); } },
        { label: '公式块', run: () => { insertBlock(view, schema.nodes.math_block.create({ text: 'E = mc^2' })); } },
        { label: '双链 [[笔记]]', run: () => {
          const { state } = view;
          const node = schema.nodes.wikilink.create({ target: '笔记', alias: '', anchor: '' });
          view.dispatch(state.tr.replaceSelectionWith(node));
          view.focus();
        } },
      ]);
    });
    box.appendChild(insertRow);

    return box;
  };

  const open = (x, y) => {
    close();
    menu = build();
    place(menu, x, y);
  };

  // 打开链接输入：在菜单里就地长一个输入框
  const openLinkInput = (v, box, anchorBtn) => {
    const input = document.createElement('input');
    input.className = 'cm-link-input';
    input.placeholder = 'https://…';
    input.spellcheck = false;
    const { state } = v;
    const existing = currentLink(state);
    if (existing) input.value = existing;
    box.appendChild(input);
    input.focus();
    input.select();
    input.addEventListener('keydown', (e) => {
      e.stopPropagation();
      if (e.key === 'Enter') {
        e.preventDefault();
        const href = input.value.trim();
        close();
        if (href) applyLink(v, href);
      } else if (e.key === 'Escape') {
        e.preventDefault();
        close();
      }
    });
  };

  document.addEventListener('contextmenu', (e) => {
    const inside = e.target && e.target.closest && e.target.closest('#editor .ProseMirror');
    if (!inside) { close(); return; }
    e.preventDefault();
    // 右键点在选区外时，先把光标挪过去（贴近常见编辑器行为）
    const sel = window.getSelection();
    // 表格里优先按"点到的那个单元格"定光标：posAtCoords 在单元格内边距上
    // 会落到隔壁列，右键插行/对齐就会作用到错的列上
    const cellEl = e.target && e.target.closest ? e.target.closest('td, th') : null;
    let caretPos = null;
    if (cellEl && view.dom.contains(cellEl)) {
      try {
        const firstText = (cellEl.querySelector('p') || cellEl).firstChild;
        caretPos = firstText ? view.posAtDOM(firstText, Math.min(1, (firstText.nodeValue || '').length)) : null;
      } catch (err) { caretPos = null; }
    }
    if (caretPos == null) {
      const pos = view.posAtCoords({ left: e.clientX, top: e.clientY });
      caretPos = pos ? pos.pos : null;
    }
    if (caretPos != null && sel && (sel.isCollapsed || !inSelection(view, caretPos))) {
      try { view.dispatch(view.state.tr.setSelection(TextSelection.near(view.state.doc.resolve(caretPos)))); } catch (err) { /* 位置越界 */ }
    }
    // 光标在表格里：换成表格专用菜单（插行/插列/删/对齐）
    if (isInTable(view.state)) {
      // 表格菜单要挂到 menu 上，close() 才收得掉（否则每右键一次就多一个残留在 DOM 里）
      menu = openTableMenu(view, e.clientX, e.clientY, close, place, confirmFn);
      return;
    }
    open(e.clientX, e.clientY);
  });

  document.addEventListener('mousedown', (e) => {
    if (!menu) return;
    if (menu.contains(e.target) || (submenu && submenu.contains(e.target))) return;
    close();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') close();
  }, true);
  window.addEventListener('blur', close);
}

/* ---------- 小工具 ---------- */

function inSelection(view, pos) {
  const { from, to } = view.state.selection;
  return pos >= from && pos <= to;
}

function currentLink(state) {
  const { $from, to } = state.selection;
  const marks = state.doc.rangeHasMark($from.pos, to || $from.pos, schema.marks.link)
    ? state.doc.nodeAt($from.pos).marks
    : [];
  for (const m of $from.marks()) if (m.type === schema.marks.link) return m.attrs.href;
  for (const m of marks) if (m.type === schema.marks.link) return m.attrs.href;
  return '';
}

function currentHeadingLevel(state) {
  const { $from } = state.selection;
  for (let d = $from.depth; d > 0; d--) {
    const n = $from.node(d);
    if (n.type.name === 'heading') return n.attrs.level;
    if (n.type.name === 'paragraph') return 0;
  }
  return 0;
}

async function pasteFromClipboard(view) {
  try {
    const text = await navigator.clipboard.readText();
    if (!text) return;
    const doc = await import('./md.js').then((m) => m.parseMarkdown(text));
    const { state } = view;
    const nodes = [];
    doc.forEach((n) => nodes.push(n));
    if (!nodes.length) return;
    const { from } = state.selection;
    const tr = state.tr.insert(from, nodes);
    view.dispatch(tr.setSelection(PMSelection.near(tr.doc.resolve(Math.min(from + 1, tr.doc.content.size)))));
    view.focus();
  } catch (err) {
    post({ type: 'toast', text: '浏览器不允许直接读剪贴板，请用 Ctrl+V' });
  }
}

/**
 * 在光标处弹出“插入表格”的行列选择面板（宿主菜单「段落 → 表格」用）。
 * 和右键菜单里那套完全同一个面板，只是没有外围菜单。
 */
export function showTablePicker(view) {
  let panel = null;
  let closed = false;
  const close = () => {
    if (closed) return;
    closed = true;
    if (panel) panel.remove();
    document.removeEventListener('mousedown', outside, true);
  };
  function outside(e) { if (panel && !panel.contains(e.target)) close(); }

  panel = openTablePicker(view, close);
  document.body.appendChild(panel);

  const anchor = (() => {
    try { return view.coordsAtPos(view.state.selection.from); } catch (e) { return null; }
  })();
  const r = panel.getBoundingClientRect();
  const x = anchor ? anchor.left : window.innerWidth / 2 - r.width / 2;
  const y = anchor ? anchor.bottom + 6 : window.innerHeight / 2 - r.height / 2;
  panel.style.left = Math.max(8, Math.min(x, window.innerWidth - r.width - 8)) + 'px';
  panel.style.top = Math.max(8, Math.min(y, window.innerHeight - r.height - 8)) + 'px';

  setTimeout(() => document.addEventListener('mousedown', outside, true), 0);
  return panel;
}
