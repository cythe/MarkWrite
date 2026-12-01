/** 探测各类 markdown 写法过一遍 parse→serialize 之后变成什么（用于写 README 的差异清单） */
import { parseMarkdown, serializeMarkdown } from '../Resources/editor/src/md.js';

const cases = {
  '引用式链接': '[示例][1]\n\n[1]: https://example.com\n',
  '脚注': '正文[^1]\n\n[^1]: 这是脚注\n',
  'mark 标签': '这里是 <mark>高亮</mark> 文本\n',
  'kbd 标签': '按 <kbd>Ctrl</kbd> 保存\n',
  'HTML 块': '<div class="x">\n原始 HTML\n</div>\n',
  '表格无空格': '|a|b|\n|-|-|\n|1|2|\n',
  '表格对齐行': '| 名称 | 数量 |\n|:--|--:|\n| a | 1 |\n',
  '紧凑列表': '- a\n- b\n* c\n+ d\n',
  '列表项多段落': '- a\n\n  续段\n- b\n',
  'Setext 标题': '标题一\n===\n\n标题二\n---\n',
  '硬换行': '第一行  \n第二行\n',
  '波浪围栏': '~~~js\nlet a = 1\n~~~\n',
  '下划线强调': '__粗__ 与 _斜_\n',
  '有序列表括号': '1) 甲\n2) 乙\n',
  '连续空行': '段落一\n\n\n\n段落二\n',
  '行内公式': '$a^2+b^2=c^2$\n',
  'URL 自动链接': '见 https://example.com 这个\n',
  '嵌套引用': '> 一层\n>\n> > 二层\n',
};

for (const [name, src] of Object.entries(cases)) {
  let out;
  try {
    out = serializeMarkdown(parseMarkdown(src), { trailingNewline: src.endsWith('\n') });
  } catch (e) {
    console.log(`\n### ${name}\n  抛错: ${e.message}`);
    continue;
  }
  const same = out === src;
  console.log(`\n### ${name}   ${same ? '逐字节一致' : '有变化'}`);
  if (!same) {
    console.log('  原 ' + JSON.stringify(src));
    console.log('  新 ' + JSON.stringify(out));
  }
}
