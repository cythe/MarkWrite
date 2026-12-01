/**
 * 表格右键菜单（光标在表格里时弹出）。
 *
 *   | 上插行 | 下插行 | 左插列 | 右插列 |
 *   | 删行   | 删列   | 删表格 |
 *   对齐：[左] [中] [右]
 *
 * 对齐要同时改两处：每个单元格的 alignment 属性（渲染用）
 * 和 table 节点的 aligns 数组（序列化成 |:---:| 那一行用）。
 */
import {
  isInTable, findTable, TableMap,
  addRowBefore, addRowAfter, addColumnBefore, addColumnAfter,
  deleteRow, deleteColumn, deleteTable,
} from 'prosemirror-tables';
import { TextSelection } from 'prosemirror-state';

function mkBtn(label, title, onClick) {
  const b = document.createElement('button');
  b.type = 'button';
  b.className = 'cm-btn';
  b.textContent = label;
  b.title = title;
  b.addEventListener('mousedown', (e) => { e.preventDefault(); e.stopPropagation(); });
  b.addEventListener('click', (e) => { e.preventDefault(); e.stopPropagation(); onClick(); });
  return b;
}

function currentCell(view) {
  const { state } = view;
  const found = findTable(state.selection.$from);
  if (!found) return null;
  const $head = state.selection.$head;
  let cellStart = -1;
  for (let d = $head.depth; d > 0; d--) {
    const name = $head.node(d).type.name;
    if (name === 'table_cell' || name === 'table_header') { cellStart = $head.before(d); break; }
  }
  if (cellStart < 0) return null;
  const map = TableMap.get(found.node);
  const rect = map.findCell(cellStart - found.start);
  return { found, map, rect, cellStart };
}

function currentAlign(view) {
  const c = currentCell(view);
  if (!c) return null;
  const node = view.state.doc.nodeAt(c.cellStart);
  return (node && node.attrs.alignment) || null;
}

function setColumnAlign(view, align) {
  const c = currentCell(view);
  if (!c) return;
  const { state } = view;
  const { found, map, rect } = c;
  let tr = state.tr;
  for (let row = 0; row < map.height; row++) {
    const abs = found.start + map.map[row * map.width + rect.left];
    const node = state.doc.nodeAt(abs);
    if (node) tr = tr.setNodeMarkup(abs, null, { ...node.attrs, alignment: align });
  }
  // aligns 数组要跟着改，否则保存出来的分隔行还是老对齐
  const aligns = Array.isArray(found.node.attrs.aligns) ? [...found.node.attrs.aligns] : [];
  while (aligns.length < map.width) aligns.push(null);
  aligns[rect.left] = align;
  tr = tr.setNodeMarkup(found.start - 1, null, { ...found.node.attrs, aligns });
  view.dispatch(tr.scrollIntoView());
  view.focus();
}

/* 加/删列之后把 table.aligns 按第一行单元格的实际对齐重新对齐一遍，
   否则删掉带对齐的列后，分隔行还留着那个 :---: */
function resyncAligns(view) {
  const { state } = view;
  const found = findTable(state.selection.$from);
  if (!found) return;
  const aligns = [];
  found.node.firstChild.forEach((cell) => aligns.push(cell.attrs.alignment || null));
  const cur = Array.isArray(found.node.attrs.aligns) ? found.node.attrs.aligns : [];
  if (JSON.stringify(aligns) === JSON.stringify(cur)) return;
  view.dispatch(state.tr.setNodeMarkup(found.start - 1, null, { ...found.node.attrs, aligns }));
}


/* ---------- 整行 / 整列的移动 ----------
   GFM 表格没有「行身份」，移动就是把节点重新排一遍：重建 table 节点后整体替换。
   第一行是表头（分隔行的对齐信息挂在 table.attrs.aligns 上），不参与移动。 */
function moveRow(view, dir) {
  const c = currentCell(view);
  if (!c) return;
  const { found, rect } = c;
  const table = found.node;
  const from = rect.top;
  const to = from + dir;
  if (from <= 0 || to <= 0 || to >= table.childCount) return;   // 表头不动、越界不动

  const rows = [];
  table.forEach((r) => rows.push(r));
  const [moved] = rows.splice(from, 1);
  rows.splice(to, 0, moved);

  const next = table.type.create(table.attrs, rows);
  view.dispatch(view.state.tr.replaceWith(found.start, found.start + table.nodeSize, next));
  view.focus();
}

function moveColumn(view, dir) {
  const c = currentCell(view);
  if (!c) return;
  const { found, rect } = c;
  const table = found.node;
  const width = c.map.width;
  const from = rect.left;
  const to = from + dir;
  if (to < 0 || to >= width) return;

  const rebuild = (node) => {
    const cells = [];
    node.forEach((cell) => cells.push(cell));
    const [moved] = cells.splice(from, 1);
    cells.splice(to, 0, moved);
    return node.type.create(node.attrs, cells);
  };

  const rows = [];
  table.forEach((row) => rows.push(rebuild(row)));

  // 列对齐跟着一起挪，不然颜色/对齐串到隔壁列
  let aligns = Array.isArray(table.attrs.aligns) ? [...table.attrs.aligns] : [];
  while (aligns.length < width) aligns.push(null);
  const [colAlign] = aligns.splice(from, 1);
  aligns.splice(to, 0, colAlign);

  const next = table.type.create({ ...table.attrs, aligns }, rows);
  view.dispatch(view.state.tr.replaceWith(found.start, found.start + table.nodeSize, next));
  view.focus();
}

export function buildTableMenu(view, closeAll, place, confirmFn) {
  const box = document.createElement('div');
  box.className = 'cm';
  box.addEventListener('contextmenu', (e) => e.preventDefault());
  box.addEventListener('mousedown', (e) => e.stopPropagation());

  const run = (cmd) => () => { closeAll(); cmd(view.state, view.dispatch); resyncAligns(view); view.focus(); };

  /* 版式：动词在左、行列固定两列
       插入 | 上方行 下方行 ‖ 左侧列 右侧列
       移动 | 上移   下移   ‖ 左移   右移
       删除 | 删行          ‖ 删列
       ────────────────────────────────
       对齐 | 左 中 右
       ────────────────────────────────
       删除表格（危险动作，单独一行 + 确认） */
  const cell = currentCell(view);
  const inHeaderRow = cell ? cell.rect.top === 0 : false;
  const lastRow = cell ? cell.rect.top === cell.map.height - 1 : false;
  const onlyRow = cell ? cell.map.height === 2 : false;      // 表头 + 1 行 = 删了就没数据行
  const onlyCol = cell ? cell.map.width === 1 : false;

  const mkRow = (labelText) => {
    const row = document.createElement('div');
    row.className = 'cm-row cm-matrix-row';
    const lab = document.createElement('span');
    lab.className = 'cm-row-label';
    lab.textContent = labelText;
    row.appendChild(lab);
    return row;
  };
  const mkGroup = (row) => {
    const g = document.createElement('div');
    g.className = 'cm-group';
    row.appendChild(g);
    return g;
  };
  const mkDivider = (row) => {
    const d = document.createElement('span');
    d.className = 'cm-divider';
    row.appendChild(d);
  };
  const put = (group, btn) => { group.appendChild(btn); return btn; };

  // ---- 插入 ----
  const insRow = mkRow('插入');
  const insRows = mkGroup(insRow);
  const gInsAbove = put(insRows, mkBtn('上方行', inHeaderRow ? '表头上方不能再插行' : '在上方插入一行', run(addRowBefore)));
  if (inHeaderRow) gInsAbove.disabled = true;
  put(insRows, mkBtn('下方行', '在下方插入一行', run(addRowAfter)));
  mkDivider(insRow);
  const insCols = mkGroup(insRow);
  put(insCols, mkBtn('左侧列', '在左边插入一列', run(addColumnBefore)));
  put(insCols, mkBtn('右侧列', '在右边插入一列', run(addColumnAfter)));
  box.appendChild(insRow);

  // ---- 移动 ----
  const mvRow = mkRow('移动');
  const mvRows = mkGroup(mvRow);
  const up = put(mvRows, mkBtn('上移', inHeaderRow ? '表头行不能移动' : '这一行往上挪一格', () => { closeAll(); moveRow(view, -1); }));
  const down = put(mvRows, mkBtn('下移', lastRow ? '已经是最后一行' : '这一行往下挪一格', () => { closeAll(); moveRow(view, 1); }));
  if (inHeaderRow || onlyRow) up.disabled = true;
  if (lastRow) down.disabled = true;
  mkDivider(mvRow);
  const mvCols = mkGroup(mvRow);
  const left = put(mvCols, mkBtn('左移', onlyCol ? '只有一列' : '这一列往左挪一格', () => { closeAll(); moveColumn(view, -1); }));
  const right = put(mvCols, mkBtn('右移', onlyCol ? '只有一列' : '这一列往右挪一格', () => { closeAll(); moveColumn(view, 1); }));
  if (onlyCol) { left.disabled = true; right.disabled = true; }
  box.appendChild(mvRow);

  // ---- 删除行列 ----
  const delRow = mkRow('删除');
  const delRows = mkGroup(delRow);
  const delR = put(delRows, mkBtn('删行', inHeaderRow ? '表头行不能删' : '删除这一行', run(deleteRow)));
  if (inHeaderRow || onlyRow) delR.disabled = true;
  mkDivider(delRow);
  const delCols = mkGroup(delRow);
  const delC = put(delCols, mkBtn('删列', onlyCol ? '只有一列' : '删除这一列', run(deleteColumn)));
  if (onlyCol) delC.disabled = true;
  box.appendChild(delRow);

  box.appendChild(Object.assign(document.createElement('div'), { className: 'cm-sep' }));

  // ---- 对齐 ----
  const alignRow = mkRow('对齐');
  const alignGroup = mkGroup(alignRow);
  const cur = currentAlign(view);
  const mkAlign = (text, align, title) => {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'cm-btn cm-align-btn' + (cur === align ? ' on' : '');
    b.textContent = text;
    b.title = title;
    b.addEventListener('mousedown', (e) => { e.preventDefault(); e.stopPropagation(); });
    b.addEventListener('click', (e) => {
      e.preventDefault();
      e.stopPropagation();
      closeAll();
      setColumnAlign(view, align);
    });
    return b;
  };
  alignGroup.append(
    mkAlign('左', 'left', '这一列左对齐'),
    mkAlign('中', 'center', '这一列居中'),
    mkAlign('右', 'right', '这一列右对齐'),
  );
  box.appendChild(alignRow);

  box.appendChild(Object.assign(document.createElement('div'), { className: 'cm-sep' }));

  // ---- 排版：等宽对齐（类似 vim 的 Tabular） ----
  const layoutRow = mkRow('排版');
  const layoutGroup = mkGroup(layoutRow);
  const aligned = !!(cell && cell.found.node.attrs.aligned);
  put(layoutGroup, mkBtn(aligned ? '改为紧凑' : '等宽对齐', aligned
    ? '去掉补空格，恢复成 | a | b | 的紧凑写法'
    : '按显示宽度补空格，源码里各列对齐（中文按两列算）', () => {
    const c = currentCell(view);
    if (!c) return;
    closeAll();
    const node = c.found.node;
    view.dispatch(view.state.tr.setNodeMarkup(c.found.start - 1, null, { ...node.attrs, aligned: !node.attrs.aligned }));
    view.focus();
  }));
  box.appendChild(layoutRow);

  box.appendChild(Object.assign(document.createElement('div'), { className: 'cm-sep' }));

  // ---- 删整表：单独一行、危险色、先确认 ----
  const tableRow = document.createElement('div');
  tableRow.className = 'cm-row cm-center-row';
  const delTable = mkBtn('删除表格', '删掉整个表格（会先确认）', async () => {
    closeAll();
    let ok = 1;
    if (confirmFn) {
      ok = await confirmFn('删除整个表格？' + String.fromCharCode(10, 10) +
        '表格里 ' + (cell ? (cell.map.height - 1) + ' 行 × ' + cell.map.width + ' 列' : '') +
        ' 的内容都会被删掉。' + String.fromCharCode(10) + '删完还能按 Ctrl+Z 撤销一次。',
        ['取消', '删除'], 0);
    }
    if (ok === 1) { deleteTable(view.state, view.dispatch); }
    view.focus();
  });
  delTable.className = 'cm-btn cm-danger';
  tableRow.appendChild(delTable);
  box.appendChild(tableRow);

  return { box, isTableMenu: true, inTable: isInTable(view.state) };
}

/* 让表格菜单在打开时先跟一下位置（和普通菜单同一套 place） */
export function openTableMenu(view, x, y, closeAll, place, confirmFn) {
  const { box } = buildTableMenu(view, closeAll, place, confirmFn);
  place(box, x, y);
  return box;
}
