import { parser } from '../Resources/editor/src/md.js';
const md = '$$\na^2 + b^2 = c^2\n$$\n';
const toks = parser.tokenizer.parse(md, {});
console.log(toks.map((t) => t.type + '(' + t.nesting + ',' + (t.block ? 'blk' : 'inline') + ')').join(' '));
console.log('handler keys:', Object.keys(parser.tokens).filter((k) => k.startsWith('math')));
