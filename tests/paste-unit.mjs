/** 纯 node 里验证"粘贴一段列表插进段落"应该产生什么结构（不起浏览器） */
import { EditorState, TextSelection } from 'prosemirror-state';
import { Slice } from 'prosemirror-model';
import { parseMarkdown, serializeMarkdown } from '../Resources/editor/src/md.js';

const base = parseMarkdown('正文一\n');
const pasted = parseMarkdown('1. 一\n    * 甲\n    * 乙\n2. 二\n');

for (const [label, slice] of [
  ['closed(0,0)', new Slice(pasted.content, 0, 0)],
  ['open(1,1)', new Slice(pasted.content, 1, 1)],
  ['doc.slice', pasted.slice(0, pasted.content.size)],
]) {
  const st = EditorState.create({ doc: base });
  const tr = st.tr.setSelection(TextSelection.atEnd(st.doc));
  tr.replaceSelection(slice);
  console.log('---', label);
  console.log('  doc:', tr.doc.toString());
  console.log('  md :', JSON.stringify(serializeMarkdown(tr.doc, { trailingNewline: true })));
}
