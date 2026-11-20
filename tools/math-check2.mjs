import { parser, parseMarkdown } from '../Resources/editor/src/md.js';
const md = '$$\na^2 + b^2 = c^2\n$$\n';
const toks = parser.tokenizer.parse(md, {});
console.log('tokens:', toks.map((t) => t.type + '/nest' + t.nesting).join(','));
try {
  const doc = parser.parse(md);
  console.log('direct doc:', JSON.stringify(doc.toJSON()).slice(0, 300));
} catch (e) { console.log('direct ERR', e.message); }
const doc2 = parseMarkdown(md);
console.log('pm doc:', JSON.stringify(doc2.toJSON()).slice(0, 300));
