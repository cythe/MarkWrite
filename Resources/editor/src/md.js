/**
 * markdown 的进出。两个原则：
 *
 *   1. 解析用 markdown-it（CommonMark）。文档现在一级缩进 4 个空格，正文列满足规范，
 *      所以严格解析器认得出嵌套 —— 这是迁移的前提。
 *   2. 序列化自己写，不交给 remark/prosemirror-markdown 的默认串化：
 *      - 一级缩进 4 个空格（IND），跟编辑器里的 Tab 一致
 *      - 列表标记用 "- "，有序列表按 start 顺延（不会被改成 3）
 *      - 任务项写 "- [x] " / "- [ ] "
 *      - 代码块写 ```lang
 *   这样 sample/*.md 过一遍应当逐字节不变。
 */
import MarkdownIt from 'markdown-it';
import Token from 'markdown-it/lib/token.mjs';
import { MarkdownParser, defaultMarkdownParser } from 'prosemirror-markdown';
import { EditorState } from 'prosemirror-state';
import { schema, isTask } from './schema.js';
import { renderTableMd } from './table-align.js';

export const IND = 4;

// default preset 才带 GFM 的 table / strikethrough —— commonmark preset 连表格都认不出
const mdBase = MarkdownIt({ html: true, linkify: false });
// 关掉反斜杠转义：LaTeX 里的 \, \frac 不能被当成 CommonMark 的标点转义吃掉，
// 否则 $$...$$ 里的公式每过一次编辑器就少几个反斜杠
mdBase.disable('escape');

/* ---------- 公式：$...$ 行内、$$ ... $$ 块级 ----------
   markdown-it 默认把 $ 当普通字符，这里补两条规则。
   escape 规则已经关掉，所以公式里的 \frac、\, 不会被 CommonMark 吃掉。 */
mdBase.inline.ruler.after('escape', 'math_inline', (state, silent) => {
  const start = state.pos;
  if (state.src.charCodeAt(start) !== 0x24) return false;        // $
  if (state.src.charCodeAt(start + 1) === 0x24) return false;    // $$ 交给块级
  let pos = start + 1;
  while (pos < state.posMax) {
    const ch = state.src.charCodeAt(pos);
    if (ch === 0x5c) { pos += 2; continue; }                     // 跳过反斜杠
    if (ch === 0x24) break;
    pos++;
  }
  if (pos >= state.posMax) return false;
  const content = state.src.slice(start + 1, pos);
  if (!content.trim() || /^\s/.test(content) || /\s$/.test(content)) return false;
  if (!silent) {
    const token = state.push('math_inline', 'math', 0);
    token.content = content;
    token.markup = '$';
  }
  state.pos = pos + 1;
  return true;
});

/* [[双链]] / [[目标|别名]] / [[目标#标题]]：Obsidian 风格跨文件链接。
   放在 link 规则之前，这样不会被当成普通 [文本](链接) 解析；
   backticks 在它前面，所以代码里的 [[x]] 不受影响。 */
// ==高亮== —— GFM 没这条，但 Obsidian / Typora 都这么写
mdBase.inline.ruler.before('emphasis', 'highlight', (state, silent) => {
  const start = state.pos;
  if (state.src.charCodeAt(start) !== 0x3d || state.src.charCodeAt(start + 1) !== 0x3d) return false;
  const close = state.src.indexOf('==', start + 2);
  if (close < 0) return false;
  const content = state.src.slice(start + 2, close);
  if (!content.trim() || content.indexOf(String.fromCharCode(10)) >= 0) return false;
  if (!silent) {
    const open = state.push('hl_open', 'mark', 1);
    open.markup = '==';
    // 内容再走一遍内联解析，==**粗体**== 里的粗体才不会变成字面量
    state.md.inline.parse(content, state.md, state.env, state.tokens);
    const shut = state.push('hl_close', 'mark', -1);
    shut.markup = '==';
  }
  state.pos = close + 2;
  return true;
});

mdBase.inline.ruler.before('link', 'wikilink', (state, silent) => {
  const start = state.pos;
  if (state.src.charCodeAt(start) !== 0x5b || state.src.charCodeAt(start + 1) !== 0x5b) return false;
  const close = state.src.indexOf(']]', start + 2);
  if (close < 0) return false;
  const body = state.src.slice(start + 2, close);
  if (!body.trim() || body.indexOf('[') >= 0 || body.indexOf(String.fromCharCode(10)) >= 0) return false;
  let target = body;
  let alias = '';
  const bar = body.indexOf('|');
  if (bar >= 0) { target = body.slice(0, bar); alias = body.slice(bar + 1); }
  let anchor = '';
  const hash = target.indexOf('#');
  if (hash >= 0) { anchor = target.slice(hash + 1).trim(); target = target.slice(0, hash); }
  if (!silent) {
    const token = state.push('wikilink', '', 0);
    token.content = body;
    token.meta = { target: target.trim(), alias: alias.trim(), anchor };
  }
  state.pos = close + 2;
  return true;
});

mdBase.block.ruler.before('fence', 'math_block', (state, startLine, endLine, silent) => {
  const begin = state.bMarks[startLine] + state.tShift[startLine];
  const first = state.src.slice(begin, state.eMarks[startLine]);
  if (first.slice(0, 2) !== '$$') return false;

  // 单行写法 $$x$$
  const rest = first.slice(2);
  if (rest.length > 4 && rest.slice(-2) === '$$') {
    if (silent) return true;
    const token = state.push('math_block', 'math', 0);
    token.block = true;
    token.content = rest.slice(0, -2).trim();
    token.map = [startLine, startLine + 1];
    state.line = startLine + 1;
    return true;
  }

  // 多行写法：$$ 换行 内容 换行 $$
  let next = startLine + 1;
  let closed = -1;
  let lastBody = '';
  for (; next < endLine; next++) {
    const text = state.src.slice(state.bMarks[next] + state.tShift[next], state.eMarks[next]);
    if (text.trim().slice(-2) === '$$') {
      lastBody = text.trim().slice(0, -2);
      closed = next;
      break;
    }
  }
  if (closed < 0) return false;
  if (silent) return true;

  const lines = [];
  for (let i = startLine + 1; i < closed; i++) {
    lines.push(state.src.slice(state.bMarks[i] + state.tShift[i], state.eMarks[i]));
  }
  lines.push(lastBody);
  const token = state.push('math_block', 'math', 0);
  token.block = true;
  token.content = lines.join(String.fromCharCode(10)).trim();
  token.map = [startLine, closed + 1];
  state.line = closed + 1;
  return true;
});


/* markdown-it 会把内联 HTML（<u> <mark> <font ...> 这些）产出 html_inline token，
   我们没有对应的 schema 节点，之前会直接抛 "Token type html_inline not supported" ——
   整个文档打不开。这里把它们降级成普通文本，内容一字不改，序列化时原样写回去。 */
function demoteHtmlTokens(tokens) {
  const out = [];
  for (const t of tokens) {
    if (t.type === 'html_inline' && /^<\/?mark(\s[^>]*)?>$/i.test(String(t.content || '').trim())) {
      // <mark> / </mark>：能直接对上的语义就换成高亮 mark，别当纯文本露出来
      const closing = /^<\//.test(t.content.trim());
      const tok = new Token(closing ? 'hl_close' : 'hl_open', 'mark', closing ? -1 : 1);
      tok.markup = '==';
      tok.level = t.level;
      out.push(tok);
      continue;
    }
    if (t.type === 'html_inline') {
      const text = new Token('text', '', 0);
      text.content = t.content;
      text.level = t.level;
      out.push(text);
      continue;
    }
    if (t.type === 'html_block') {
      // 块级 HTML 也当一段文本处理，行与行之间用换行保留
      const open = new Token('paragraph_open', 'p', 1);
      const inline = new Token('inline', '', 0);
      inline.content = t.content;
      inline.block = true;
      inline.map = t.map;
      const inner = new Token('text', '', 0);
      inner.content = t.content;
      inline.children = [inner];
      const close = new Token('paragraph_close', 'p', -1);
      out.push(open, inline, close);
      continue;
    }
    // inline token 的 children 才是真正逐字解析的地方，这里也要洗一遍
    if (t.children && t.children.length) {
      t.children = demoteHtmlTokens(t.children);
      out.push(t);
      continue;
    }
    out.push(t);
  }
  return out;
}

/* markdown-it 把表格拆成 table_open / thead_open / tr_open / th_open … 一串 token，
   prosemirror-markdown 会当成未知 token 直接报错。这里先把整段表格压成一个
   table_raw token（内容用源码行切片，一字不改），后面再换真表格。 */
function pruneTables(tokens, src) {
  const out = [];
  const lines = src.split(String.fromCharCode(10));
  for (let i = 0; i < tokens.length; i++) {
    const t = tokens[i];
    if (t.type !== 'table_open') { out.push(t); continue; }
    let depth = 0;
    let j = i;
    for (; j < tokens.length; j++) {
      if (tokens[j].type === 'table_open') depth++;
      else if (tokens[j].type === 'table_close') { depth--; if (!depth) break; }
    }
    const range = t.map || [0, 0];
    const raw = lines.slice(range[0], range[1]).join(String.fromCharCode(10));
    // prosemirror-markdown 的 token 规则是按 "xxx_open" / "xxx_close" 成对生成的，
    // 所以这里要补一对，内容挂在开标记上
    out.push({ type: 'table_raw_open', tag: '', attrs: null, map: range, nesting: 1, level: 0,
      children: null, content: raw, markup: '', info: '', meta: null, block: true, hidden: false });
    out.push({ type: 'table_raw_close', tag: '', attrs: null, map: range, nesting: -1, level: 0,
      children: null, content: '', markup: '', info: '', meta: null, block: true, hidden: false });
    i = j;
  }
  return out;
}
const md = {
  parse: (src, env) => demoteHtmlTokens(pruneTables(mdBase.parse(src, env || {}), src)),
};

// 在默认 token 规则上补三条：软换行保留成 hard_break（否则引用/正文里的换行会被吞成空格）、
// 删除线、以及上面压出来的表格块
export const parser = new MarkdownParser(schema, md, {
  ...defaultMarkdownParser.tokens,
  softbreak: { node: 'hard_break' },
  wikilink: { node: 'wikilink', getAttrs: (tok) => (tok.meta || { target: '', alias: '', anchor: '' }) },
  hr: { node: 'horizontal_rule', getAttrs: (tok) => ({ markup: (tok.markup || '---').trim() || '---' }) },
  math_inline: { node: 'math_inline', getAttrs: (tok) => ({ text: tok.content }) },
  // 用 node:（addNode）而不是 block:：math_block 是原子节点，
  // block: 的处理方式会往节点里塞文本，原子节点塞不进去，结果整块被丢掉
  math_block: { node: 'math_block', getAttrs: (tok) => ({ text: tok.content }) },
  s: { mark: 'strike' },
  hl: { mark: 'highlight' },
  table_raw: { block: 'table_raw', getAttrs: (tok) => ({ raw: tok.content || '' }) },
  bullet_list: {
    block: 'bullet_list',
    getAttrs: (tok) => ({ bullet: (tok.markup || '-').trim() || '-' }),
  },
  ordered_list: {
    block: 'ordered_list',
    // markdown-it 的 markup 只有分隔符（"." 或 ")"），起始编号在 attr start 上
    getAttrs: (tok) => ({
      order: +(tok.attrGet ? tok.attrGet('start') : 1) || 1,
      delim: (tok.markup || '.').trim() === ')' ? ')' : '.',
    }),
  },
});

/* 把 "- [x] 文本" 变成 checked 属性：markdown-it 只把 [] 当普通文本，
   所以解析后走一遍文档树，删掉前缀并给 list_item 打标记 */
const TASK_RE = /^\[([ xX])\]\s?/;

export function parseMarkdown(text) {
  let doc = parser.parse(text || '');

  /* 表格：parser 先产出 table_raw 占位（原文），这里换成真表格节点。
     注意这段必须在"任务项"提前返回之前跑 —— 否则没有任务项的文档里表格永远是
     只读的 table_raw（旧版症状：表格看着对，但点进去改不了）。 */
  const tables = [];
  doc.descendants((node, pos) => {
    if (node.type.name === 'table_raw') tables.push({ pos, raw: node.attrs.raw || '' });
  });
  if (tables.length) {
    let trT = EditorState.create({ doc }).tr;
    for (let i = tables.length - 1; i >= 0; i--) {
      const t = tables[i];
      const table = buildTableNode(t.raw);
      if (table) trT = trT.replaceWith(t.pos, t.pos + 1, table);
    }
    doc = trT.doc;
  }

  /* 把 "- [x] 文本" 变成 checked 属性：markdown-it 只把 [] 当普通文本，
     所以解析后走一遍文档树，删掉前缀并给 list_item 打标记 */
  const found = [];
  doc.descendants((node, pos) => {
    if (node.type.name !== 'list_item') return;
    const first = node.firstChild;
    if (!first || first.type.name !== 'paragraph') return;
    const m = TASK_RE.exec(first.textContent);
    if (m) found.push({ pos, strip: m[0].length, checked: /x/i.test(m[1]) });
  });
  if (!found.length) return doc;

  // 从后往前改，前面的位置不会因为删除而移动
  let tr = EditorState.create({ doc }).tr;
  found.sort((a, b) => b.pos - a.pos);
  for (const it of found) {
    const start = it.pos + 2;      // list_item 开标记 1 + paragraph 开标记 1
    tr = tr.delete(start, start + it.strip);
    tr = tr.setNodeMarkup(it.pos, null, { checked: it.checked });
  }
  return tr.doc;
}


/* ---------------- GFM 表格 ↔ PM table ---------------- */

function splitRow(line) {
  let s = String(line).trim();
  if (s.startsWith('|')) s = s.slice(1);
  if (s.endsWith('|')) s = s.slice(0, -1);
  const cells = [];
  let cur = '';
  for (let i = 0; i < s.length; i++) {
    const ch = s[i];
    if (ch === '\\' && s[i + 1] === '|') { cur += '|'; i++; continue; }
    if (ch === '|') { cells.push(cur.trim()); cur = ''; continue; }
    cur += ch;
  }
  cells.push(cur.trim());
  return cells;
}

const DELIM_RE = /^:?-{1,}:?$/;

function alignOf(cell) {
  const t = cell.trim();
  if (!DELIM_RE.test(t)) return null;
  if (t.startsWith(':') && t.endsWith(':')) return 'center';
  if (t.endsWith(':')) return 'right';
  if (t.startsWith(':')) return 'left';
  return null;
}

/* 单元格里的行内 markdown 交给 markdown-it 解析成 inline fragment，
   这样加粗/链接/行内代码在表格里也能用 */
function inlineFragment(text) {
  if (!text) return null;
  const d = parser.parse(text);
  const p = d.firstChild;
  return p && p.isTextblock ? p.content : null;
}

export function buildTableNode(raw) {
  const lines = String(raw || '').split('\n').filter((l) => l.trim());
  if (lines.length < 2) return null;
  const head = splitRow(lines[0]);
  const delim = splitRow(lines[1]);
  if (!delim.length || !delim.every((c) => DELIM_RE.test(c.trim()))) return null;
  const aligns = delim.map(alignOf);
  const rows = [head, ...lines.slice(2).map(splitRow)];
  const cols = head.length;

  const nodeRows = rows.map((cells, ri) => {
    const type = ri === 0 ? schema.nodes.table_header : schema.nodes.table_cell;
    const made = [];
    for (let i = 0; i < cols; i++) {
      const text = cells[i] == null ? '' : cells[i];
      // 单元格内容必须是块（schema 里 cellContent: 'paragraph'）。
      // 以前这里直接塞行内 fragment，节点内容和 schema 不符：DOM 里没有 <p>，
      // 选中位置的 parent 就是 table_cell（不是 textblock），endOfTextblock 之类
      // 全算错 —— 表格里方向键乱跳就是这个原因。
      const inline = inlineFragment(text);
      const para = schema.nodes.paragraph.create(null, inline || null);
      made.push(type.create({ alignment: aligns[i] || null }, para));
    }
    return schema.nodes.table_row.create(null, made);
  });
  const table = schema.nodes.table.create({ aligns }, nodeRows);
  // 源文件本来就是补齐过的（比如用 Tabular 对齐过）就记住这个意图，保存时继续按等宽写回
  try {
    const want = renderTableMd(table, '', true);
    const have = lines.map((l) => l.replace(/\s+$/, '')).join(String.fromCharCode(10));
    if (want === have) table.attrs.aligned = true;
  } catch { }
  return table;
}

/* 把一段 GFM 表格原文渲染成 <table>（只读展示用）。
   原文仍然原样保存在 table_raw.raw 里，序列化时按原文写回，不动一个字符。 */
export function renderTableHTML(raw) {
  return mdBase.render(String(raw || ''));
}

/* ---------------- 序列化 ---------------- */

const wrap = (mark, text) => `${mark}${text}${mark}`;

/* markdown-it 会把 URL 里的中文等字符百分号编码（href/src 上），
   直接写回去就把中文路径写坏了，这里尽量还原；解不开就原样返回。 */
function safeDecodeUrl(u) {
  const str = String(u || '');
  if (!str) return str;
  try {
    const d = decodeURI(str);
    if (d.indexOf(' ') >= 0 || d.indexOf('(') >= 0 || d.indexOf(')') >= 0) return str;
    return d;
  } catch (e) { return str; }
}

/* 内联序列化：按 mark 逐层成组，而不是给每个文本节点各包一层标记。
   早先每个 text 都自己包 **，所以 **a *b* c** 会写成 **a ***b*** c**；
   加了 ==高亮== 之后 ==a *b* c== 更会炸成 ==a ====*b*==== c==。
   现在先按 mark 把相邻节点分组，同类 mark 只包一次。 */
const MARK_ORDER = ['link', 'highlight', 'strong', 'em', 'strike', 'code'];

function markOf(node, name) {
  for (const m of node.marks) if (m.type.name === name) return m;
  return null;
}

function leafMd(child, active) {
  if (child.isText) return child.text;
  if (child.type.name === 'hard_break') return '\n';
  if (child.type.name === 'wikilink') {
    const t = child.attrs.target || '';
    const a = child.attrs.alias ? '|' + child.attrs.alias : '';
    const h = child.attrs.anchor ? '#' + child.attrs.anchor : '';
    return '[[' + t + h + a + ']]';
  }
  if (child.type.name === 'math_inline') return '$' + (child.attrs.text || '') + '$';
  if (child.type.name === 'image') {
    // 图片外面包链接的情况交给 link 这一层的 applyMark 处理
    return '![' + (child.attrs.alt || '') + '](' + safeDecodeUrl(child.attrs.src)
      + (child.attrs.title ? ' "' + child.attrs.title + '"' : '') + ')';
  }
  return '';
}

function applyMark(name, inner, mark) {
  switch (name) {
    case 'strong': return '**' + inner + '**';
    case 'em': return '*' + inner + '*';
    case 'strike': return '~~' + inner + '~~';
    case 'highlight': return '==' + inner + '==';
    case 'code': return '`' + inner + '`';
    case 'link': {
      const title = mark && mark.attrs.title ? ' "' + mark.attrs.title + '"' : '';
      return '[' + inner + '](' + safeDecodeUrl(mark && mark.attrs.href) + title + ')';
    }
    default: return inner;
  }
}

function renderRun(kids, active) {
  // 取"第一个还带未展开 mark 的节点"的 mark 来分组，而不是按固定优先级全局挑。
  // 按全局优先级挑会把 ~~删 *斜*~~ 拆成 ~~删 ~~*~~斜~~*：删除线本该包住斜体那一段。
  let name = null;
  for (const k of kids) {
    const fresh = k.marks.filter((m) => active.indexOf(m.type.name) < 0).map((m) => m.type.name);
    if (!fresh.length) continue;
    fresh.sort((a, b) => MARK_ORDER.indexOf(a) - MARK_ORDER.indexOf(b));
    name = fresh[0];
    break;
  }
  if (!name) return kids.map((k) => leafMd(k, active)).join('');

  let out = '';
  let i = 0;
  while (i < kids.length) {
    const m0 = markOf(kids[i], name);
    const key = m0 ? JSON.stringify(m0.attrs || {}) : '';
    let j = i + 1;
    while (j < kids.length) {
      const mj = markOf(kids[j], name);
      if ((mj ? JSON.stringify(mj.attrs || {}) : '') !== key) break;
      j++;
    }
    const slice = kids.slice(i, j);
    out += key ? applyMark(name, renderRun(slice, active.concat([name])), m0) : renderRun(slice, active);
    i = j;
  }
  return out;
}

function inline(node) {
  const kids = [];
  node.forEach((child) => kids.push(child));
  return renderRun(kids, []);
}

/* 段落里如果有软换行，输出时保留换行 + 缩进 */
function paragraphText(node, indent) {
  let out = '';
  node.forEach((child) => {
    if (child.type.name === 'hard_break') { out += '\n' + ' '.repeat(indent); return; }
    out += inline({ forEach: (f) => f(child) });
  });
  return out;
}

/* 单元格内容：走 inline() 保住粗体/链接/行内代码，换行写成 <br>
   （GFM 表格里一个单元格只能占一行，多段/硬换行都压成 <br>） */
export function cellMd(cell) {
  const parts = [];
  cell.forEach((blk) => {
    if (blk.isTextblock) parts.push(inline(blk).replace(/\n/g, '<br>'));
    else parts.push(blk.textContent || '');
  });
  return parts.join('<br>').replace(/\|/g, '\\|');
}

function oneBlock(node, indent, ctx) {
  const pad = ' '.repeat(indent);
  switch (node.type.name) {
    case 'paragraph':
      return pad + inline(node);
    case 'heading':
      return pad + '#'.repeat(node.attrs.level) + ' ' + inline(node);
    case 'blockquote': {
      const inner = blocksOf(node, indent, ctx);
      return inner.split('\n').map((l) => (l.trim() ? pad + '> ' + l.trimStart() : pad + '>')).join('\n');
    }
    case 'code_block':
      return pad + '```' + (node.attrs.params || '') + '\n' + node.textContent + '\n' + pad + '```';
    case 'horizontal_rule':
      return pad + (node.attrs.markup || '---');
    case 'math_block':
      return pad + '$$' + String.fromCharCode(10) + (node.attrs.text || '') + String.fromCharCode(10) + pad + '$$';
    case 'table_raw':
      return node.attrs.raw;
    case 'table':
      return renderTableMd(node, pad, !!node.attrs.aligned);
    case 'bullet_list':
      return listBody(node, indent, ctx, (node.attrs.bullet || '-') + ' ');
    case 'ordered_list': {
      const start = node.attrs.order || 1;
      return listBody(node, indent, ctx, null, start, node.attrs.delim || '.');
    }
    default:
      return pad + node.textContent;
  }
}

function listBody(list, indent, ctx, bullet, startNum, delim) {
  const pad = ' '.repeat(indent);
  const out = [];
  let n = startNum || 1;
  const sep = delim || '.';
  list.forEach((item, _offset, index) => {
    const marker = bullet || `${n + index}${sep} `;
    const task = isTask(item) ? (item.attrs.checked ? '[x] ' : '[ ] ') : '';
    const first = item.firstChild;
    const rest = [];
    item.forEach((child, childOffset, i) => {
      if (i === 0) return;
      rest.push(child);
    });

    if (first && first.type.name === 'paragraph') {
      out.push(pad + marker + task + inline(first));
    } else {
      out.push((pad + marker + task).trimEnd());
      if (first) rest.unshift(first);
    }
    // 列表项里的其余块：正文空行后再缩进一级；子列表直接跟上一行（与手写习惯一致）
    for (const child of rest) {
      if (child.type.name === 'bullet_list' || child.type.name === 'ordered_list') {
        out.push(listBody(child, indent + IND, ctx,
          child.type.name === 'bullet_list' ? (child.attrs.bullet || '-') + ' ' : null,
          child.attrs.order || 1, child.attrs.delim || '.'));
      } else {
        out.push('');
        out.push(oneBlock(child, indent + IND, ctx));
      }
    }
  });
  return out.join('\n');
}

function blocksOf(node, indent, ctx) {
  const parts = [];
  node.forEach((child) => parts.push(oneBlock(child, indent, ctx)));
  return parts.join('\n\n');
}

export function serializeMarkdown(doc, opts) {
  const parts = [];
  doc.forEach((child) => parts.push(oneBlock(child, 0, {})));
  const body = parts.join('\n\n').replace(/\n{3,}/g, '\n\n').replace(/\s+$/, '');
  // 原文件结尾有没有换行要保留（不少文本最后一行没有换行符）
  const trailing = !opts || opts.trailingNewline !== false;
  return body + (trailing ? '\n' : '');
}

/* ---------------- 源码 ↔ 渲染 光标换算 ----------------
   两边的“文字”其实是同一批字符：源码多了 # * _ ` [ ](url) 这些记号。
   这里按源码从左到右扫一遍，记下「第 k 个正文字符结束后，在源码里是第几个字符」
   （plainMap[k] = 源码下标）。渲染态光标位置用 doc.textBetween 得到正文偏移，
   查这张表就是源码里的光标；反过来在表里二分就是正文偏移。 */
export function plainMap(md) {
  const n = md.length;
  const map = [0];
  let i = 0;
  const emitTo = (mdIdx) => { map.push(mdIdx); };
  while (i < n) {
    // 行首的块级记号
    if (i === 0 || md[i - 1] === '\n') {
      const rest = md.slice(i);
      const fence = rest.match(/^(```+|~~~+)[^\n]*\n?/);
      if (fence) {
        i += fence[0].length;
        while (i < n) {
          const lineEnd = md.indexOf('\n', i);
          const end = lineEnd === -1 ? n : lineEnd;
          if (/^\s*(```+|~~~+)\s*$/.test(md.slice(i, end))) {
            i = end;
            if (md[i] === '\n') i++;
            break;
          }
          for (let j = i; j < end; j++) emitTo(j + 1);
          i = end;
          if (md[i] === '\n') { emitTo(i + 1); i++; }
        }
        continue;
      }
      const h = rest.match(/^#{1,6} /); if (h) { i += h[0].length; continue; }
      const q = rest.match(/^>\s?/); if (q) { i += q[0].length; continue; }
      const sep = rest.match(/^\s*\|?(\s*:?-{2,}:?\s*\|)+\s*(:?-{2,}:?)?\s*\|?\n?/);
      if (sep) { i += sep[0].length; continue; }
      const li = rest.match(/^[ \t]*([-*+]|\d+[.)])[ \t]+/); if (li) { i += li[0].length; continue; }
    }
    const c = md[i];
    if (c === '\\' && i + 1 < n) { i += 2; emitTo(i); continue; }
    const two = md.slice(i, i + 2);
    if (two === '**' || two === '__' || two === '~~' || two === '==') { i += 2; continue; }
    if (c === '*' || c === '_' || c === '`' || c === '$' || c === '|') { i++; continue; }
    if (two === '![') {
      const m = md.slice(i).match(/^!\[[^\]]*\]\([^)]*\)/);
      if (m) { i += m[0].length; continue; }
    }
    if (c === '[') {
      if (md[i + 1] === '[') {
        const close = md.indexOf(']]', i + 2);
        if (close !== -1) { i = close + 2; continue; }
      }
      const m = md.slice(i).match(/^\[[^\]]*\]\([^)]*\)/);
      if (m) {
        // 链接：方括号里的字是正文，其余是记号
        const close = md.indexOf('](', i);
        for (let j = i + 1; j < close; j++) emitTo(j + 1);
        i += m[0].length;
        continue;
      }
    }
    i++; emitTo(i);
  }
  return map;
}

/* 源码光标下标 → 正文字符偏移 */
export function plainOffsetAt(md, caret) {
  const map = plainMap(md);
  let lo = 0, hi = map.length - 1;
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1;
    if (map[mid] <= caret) lo = mid; else hi = mid - 1;
  }
  return lo;
}
