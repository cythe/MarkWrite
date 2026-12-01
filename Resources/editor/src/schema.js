/**
 * 文档 schema：在 prosemirror-markdown 自带 schema 的基础上加 task 列表。
 *
 * 只加一个属性（list_item.checked），不要自己另建 Schema —— 解析器和 schema 必须是
 * 同一个实例，否则命令会静默返回 false（这个坑在原型里踩过）。
 */
import { Schema } from 'prosemirror-model';
import { schema as base } from 'prosemirror-markdown';
import { tableNodes } from 'prosemirror-tables';

// 真表格：GFM 只有行列表格，所以禁用合并单元格相关的复杂属性，
// 但保留 alignment（:---: 那些），序列化时要写回去
const tn = tableNodes({
  tableGroup: 'block',
  cellContent: 'paragraph',
  cellAttributes: {
    alignment: {
      default: null,
      getFromDOM: (dom) => dom.getAttribute('data-align') || null,
      setDOMAttr: (value, attrs) => { if (value) attrs['data-align'] = value; },
    },
  },
});
const withTable = base.spec.nodes.addBefore('blockquote', 'table_raw', {
  group: 'block',
  atom: true,
  attrs: { raw: { default: '' } },
  parseDOM: [{ tag: 'div[data-table-raw]', getAttrs: (dom) => ({ raw: dom.getAttribute('data-raw') || '' }) }],
  toDOM: (node) => ['div', { class: 'table-raw', 'data-table-raw': '1', 'data-raw': node.attrs.raw }, node.attrs.raw],
});

// 列表标记字符要原样记住（"-" / "*" / "+"，有序列表的 "." 或 ")"），
// 不然用户写的 * 列表过一遍编辑器就全变成 - 了
// table 自己带 alignment 列表，序列化时用来写 |:---:| 那一行
// aligned：源码里是否按显示宽度补齐（类似 vim Tabular）。只是序列化选项，不改渲染。
tn.table = { ...tn.table, attrs: { aligns: { default: [] }, aligned: { default: false } } };
const withTableNodes = withTable.append(tn);

const withBullet = withTableNodes
  .update('bullet_list', { ...withTable.get('bullet_list'), attrs: { bullet: { default: '-' } } })
  .update('ordered_list', {
    ...withTable.get('ordered_list'),
    attrs: { order: { default: 1 }, delim: { default: '.' } },
  });

const taskListItem = {
  ...base.spec.nodes.get('list_item'),
  // null = 普通列表项；true / false = 任务项（序列化成 "- [x] " / "- [ ] "）
  attrs: { checked: { default: null } },
  toDOM(node) {
    if (node.attrs.checked == null) return ['li', 0];
    return ['li', { class: 'task', 'data-checked': node.attrs.checked ? 'true' : 'false' },
      ['input', { type: 'checkbox', checked: node.attrs.checked ? 'checked' : null, tabindex: '-1' }],
      ['div', { class: 'task-body' }, 0]];
  },
};

const nodes = withBullet
  .update('horizontal_rule', {
    ...withBullet.get('horizontal_rule'),
    attrs: { markup: { default: '---' } },
  })
  .update('image', { ...withBullet.get('image'), marks: 'link' })
  .update('list_item', taskListItem)
  .append({
  math_inline: { inline: true, group: 'inline', atom: true, attrs: { text: { default: '' } },
    parseDOM: [{ tag: 'span[data-math-inline]', getAttrs: (dom) => ({ text: dom.getAttribute('data-text') || '' }) }],
    toDOM: (node) => ['span', { 'data-math-inline': '1', 'data-text': node.attrs.text }] },
  wikilink: {
    inline: true,
    group: 'inline',
    atom: true,
    attrs: { target: { default: '' }, alias: { default: '' }, anchor: { default: '' } },
    parseDOM: [{ tag: 'span[data-wikilink]', getAttrs: (dom) => ({
      target: dom.getAttribute('data-target') || '',
      alias: dom.getAttribute('data-alias') || '',
      anchor: dom.getAttribute('data-anchor') || '',
    }) }],
    toDOM: (node) => ['span', {
      'data-wikilink': '1',
      'data-target': node.attrs.target,
      'data-alias': node.attrs.alias,
      'data-anchor': node.attrs.anchor,
    }, (node.attrs.alias || node.attrs.target) + (node.attrs.anchor ? '#' + node.attrs.anchor : '')],
  },
  math_block: { group: 'block', atom: true, attrs: { text: { default: '' } },
    parseDOM: [{ tag: 'div[data-math-block]', getAttrs: (dom) => ({ text: dom.getAttribute('data-text') || '' }) }],
    toDOM: (node) => ['div', { 'data-math-block': '1', 'data-text': node.attrs.text }] },
});

// GFM 删除线
const marks = base.spec.marks.addToEnd('strike', {
  parseDOM: [{ tag: 'del' }, { tag: 's' }],
  toDOM: () => ['del', 0],
// 高亮：markdown 没有标准写法，用 Obsidian/Typora 都在用的 ==文字==；
// 同时认 HTML 的 <mark>，粘贴网页内容时能直接变成高亮
}).addToEnd('highlight', {
  parseDOM: [{ tag: 'mark' }],
  toDOM: () => ['mark', { class: 'hl' }, 0],
});

export const schema = new Schema({ nodes, marks });

/* 视图里给任务项用的 class（渲染时不用 DOM 结构判断，直接用属性） */
export const isTask = (node) => node.type.name === 'list_item' && node.attrs.checked != null;
