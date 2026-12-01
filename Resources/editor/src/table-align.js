import { cellMd } from './md.js';

/* ---------- 表格等宽对齐（类似 vim 的 Tabular） ----------
   中日韩字符占两列，按「显示宽度」补空格，源码里各列才能对齐；
   对齐后 git diff / 源码模式读起来才像张表。 */
function charWidth(cp) {
  return (cp >= 0x1100 && (
    cp <= 0x115f || cp === 0x2329 || cp === 0x232a ||
    (cp >= 0x2e80 && cp <= 0xa4cf && cp !== 0x303f) ||
    (cp >= 0xac00 && cp <= 0xd7a3) ||
    (cp >= 0xf900 && cp <= 0xfaff) ||
    (cp >= 0xfe30 && cp <= 0xfe6f) ||
    (cp >= 0xff00 && cp <= 0xff60) ||
    (cp >= 0xffe0 && cp <= 0xffe6) ||
    (cp >= 0x1f300 && cp <= 0x1faff))) ? 2 : 1;
}

function displayWidth(str) {
  let w = 0;
  for (const ch of String(str)) w += charWidth(ch.codePointAt(0));
  return w;
}

function padCell(str, width, align) {
  const padLen = Math.max(0, width - displayWidth(str));
  if (padLen === 0) return str;
  if (align === 'right') return ' '.repeat(padLen) + str;
  if (align === 'center') {
    const l = Math.floor(padLen / 2);
    return ' '.repeat(l) + str + ' '.repeat(padLen - l);
  }
  return str + ' '.repeat(padLen);
}

/* GFM 要求每种对齐的最短写法不能少：|:---:| 5 列、:--- 4、---: 4、--- 3 */
function delimMin(align) {
  return align === 'center' ? 5 : (align === 'right' || align === 'left' ? 4 : 3);
}

function delimFor(align, width) {
  const w = Math.max(delimMin(align), width);
  if (align === 'center') return ':' + '-'.repeat(w - 2) + ':';
  if (align === 'right') return '-'.repeat(w - 1) + ':';
  if (align === 'left') return ':' + '-'.repeat(w - 1);
  return '-'.repeat(w);
}

/* 渲染一张表格；aligned=true 时按列宽补空格 */
export function renderTableMd(node, prefix, aligned) {
  const rows = [];
  node.forEach((row) => {
    const cells = [];
    const aligns = [];
    row.forEach((cell, __, ci) => {
      cells.push(cellMd(cell));
      aligns.push(cell.attrs.alignment || (node.attrs.aligns || [])[ci] || null);
    });
    rows.push({ cells, aligns });
  });
  if (!rows.length) return '';

  const cols = Math.max(...rows.map((r) => r.cells.length));
  const widths = new Array(cols).fill(3);
  if (aligned) {
    rows.forEach((r) => {
      for (let i = 0; i < cols; i++) {
        widths[i] = Math.max(widths[i], displayWidth(r.cells[i] || ''));
        widths[i] = Math.max(widths[i], delimMin(r.aligns[i]));
      }
    });
  }

  const out = [];
  rows.forEach((r, ri) => {
    const parts = [];
    const ds = [];
    for (let i = 0; i < cols; i++) {
      const text = r.cells[i] == null ? '' : r.cells[i];
      parts.push(aligned ? padCell(text, widths[i], r.aligns[i]) : text);
      ds.push(aligned ? padCell(delimFor(r.aligns[i], widths[i]), widths[i], 'left') : delimFor(r.aligns[i], 3));
    }
    out.push(prefix + '| ' + parts.join(' | ') + ' |');
    if (ri === 0) out.push(prefix + '| ' + ds.join(' | ') + ' |');
  });
  return out.join(String.fromCharCode(10));
}

