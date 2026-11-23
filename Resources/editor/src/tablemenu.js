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

export function buildTableMenu(view, closeAll, place) {
  const box = document.createElement('div');
  box.className = 'cm';
  box.addEventListener('contextmenu', (e) => e.preventDefault());
  box.addEventListener('mousedown', (e) => e.stopPropagation());

  const run = (cmd) => () => { closeAll(); cmd(view.state, view.dispatch); resyncAligns(view); view.focus(); };

  const row1 = document.createElement('div');
  row1.className = 'cm-row';
  // 表头（第一行）上方不插行：插了也是一行没有表头意义的空行
  const inHeaderRow = currentCell(view)?.rect.top === 0;
  if (!inHeaderRow) row1.appendChild(mkBtn('↑行', '在上面插入一行', run(addRowBefore)));
  row1.append(
    mkBtn('↓行', '在下面插入一行', run(addRowAfter)),
    mkBtn('←列', '在左边插入一列', run(addColumnBefore)),
    mkBtn('→列', '在右边插入一列', run(addColumnAfter)),
  );
  box.appendChild(row1);

  const row2 = document.createElement('div');
  row2.className = 'cm-row';
  row2.append(
    mkBtn('删行', '删除当前行', run(deleteRow)),
    mkBtn('删列', '删除当前列', run(deleteColumn)),
    mkBtn('删表', '删除整个表格', run(deleteTable)),
  );
  box.appendChild(row2);

  const alignRow = document.createElement('div');
  alignRow.className = 'cm-row cm-align-row';
  const label = document.createElement('span');
  label.className = 'cm-align-label';
  label.textContent = '对齐';
  alignRow.appendChild(label);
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
  alignRow.append(
    mkAlign('左', 'left', '这一列左对齐'),
    mkAlign('中', 'center', '这一列居中'),
    mkAlign('右', 'right', '这一列右对齐'),
  );
  box.appendChild(alignRow);

  return { box, isTableMenu: true, inTable: isInTable(view.state) };
}

/* 让表格菜单在打开时先跟一下位置（和普通菜单同一套 place） */
export function openTableMenu(view, x, y, closeAll, place) {
  const { box } = buildTableMenu(view, closeAll, place);
  place(box, x, y);
  return box;
}
