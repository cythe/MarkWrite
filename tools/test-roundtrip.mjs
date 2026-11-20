/** md → PM doc → md，和原文逐字节比对 */
import fs from 'node:fs';
import path from 'node:path';
import { parseMarkdown, serializeMarkdown } from '../Resources/editor/src/md.js';

const dir = process.argv[2] || 'sample';
const files = fs.readdirSync(dir).filter((f) => f.endsWith('.md'));
let bad = 0;
for (const f of files) {
  const src = fs.readFileSync(path.join(dir, f), 'utf8');
  let out;
  try {
    out = serializeMarkdown(parseMarkdown(src), { trailingNewline: src.endsWith(String.fromCharCode(10)) });
  } catch (e) {
    console.log(`FAIL ${f}: ${e.message}`);
    bad++;
    continue;
  }
  if (out === src) { console.log(`ok   ${f}`); continue; }
  bad++;
  console.log(`DIFF ${f}`);
  const a = src.split('\n');
  const b = out.split('\n');
  let shown = 0;
  for (let i = 0; i < Math.max(a.length, b.length) && shown < 12; i++) {
    if (a[i] !== b[i]) {
      console.log(`   ${i + 1}: 原 ${JSON.stringify(a[i])}`);
      console.log(`   ${i + 1}: 新 ${JSON.stringify(b[i])}`);
      shown++;
    }
  }
}
console.log(bad ? `\n${bad}/${files.length} 个文件有差异` : `\n${files.length} 个文件逐字节一致`);
process.exit(bad ? 1 : 0);
