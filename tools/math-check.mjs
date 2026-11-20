import { parser, parseMarkdown, serializeMarkdown } from '../Resources/editor/src/md.js';
console.log('has math_block token:', !!parser.tokens.math_block, 'has math_inline:', !!parser.tokens.math_inline);
const md = '$$\na^2 + b^2 = c^2\n$$\n';
try {
  const doc = parseMarkdown(md);
  doc.forEach((n) => console.log('node:', n.type.name, JSON.stringify(n.attrs)));
  console.log('out:', JSON.stringify(serializeMarkdown(doc, { trailingNewline: true })));
} catch (e) { console.log('ERR', e.message); }
