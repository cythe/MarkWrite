# MarkWrite（ProseMirror 内核迁移）

这是 `<repo>` 的迁移分支：外壳（WPF + WebView2、标签、侧栏、文件、
导出、设置）整套沿用，**只把编辑内核从自研 contenteditable 换成 ProseMirror**。

换内核的原因写在旧仓库的提交里：光标跑位、按方向键失焦、列表退层吞兄弟项、粘贴停在源码
态、编号被改成 3 …… 这些 bug 都出在"DOM 选区和自研模型互相纠偏"这个交界面上，改一个冒
一个。ProseMirror 的设计前提就是"模型是唯一真值、DOM 只是投影"，这些行为是它的默认。

## 跑起来

```
npm install                 # 编辑器侧依赖（prosemirror-*、markdown-it、esbuild）
npm run build               # Resources/editor/src/*.js → Resources/editor/app.bundle.js
dotnet build -c Release     # 应用本体（.NET 10 + WebView2）
```

改完前端一定要跑 `npm run build` **再** `dotnet build`：WebView2 加载的是输出目录里的
`app.bundle.js`，只跑前者不跑后者，应用里还是旧代码。

## 结构

```
Resources/editor/
  index.html        页面骨架
  styles.css        文书排版（正文/列表/代码/引用/任务项）
  app.bundle.js     打包产物（esbuild 生成，别手改）
  src/schema.js     PM schema：段落/标题/列表/任务项/代码/引用/分割线/表格(只读)/行内标记
  src/md.js         markdown 进出：解析 markdown-it，序列化自己写
  src/main.js       视图、键位、输入规则、宿主协议
  vendor/           hljs / KaTeX / Mermaid（离线）
tools/
  build-editor.mjs    打包
  test-roundtrip.mjs  md → PM → md 逐字节比对（不起浏览器）
tests/
  roundtrip-in-app.mjs 同样的比对，但在真机 WebView2 里跑
  cdp-click-repro.mjs  真鼠标/真键盘复现（点换项、按键、粘贴、量缩进）
```

## markdown 保真规则（改这里前先看）

- 一级缩进 **4 个空格**
- 列表标记字符原样保留：`-` / `*` / `+`，有序列表的 `.` 或 `)`
- 有序列表编号取节点 `order` 属性顺延，不重排已有编号
- 任务项 `- [x] ` / `- [ ] `，勾选状态存在 `list_item.checked`
- 表格是真表格节点（prosemirror-tables），序列化时统一成 `| a | b |` 这种两侧带空格的写法
- 关掉 markdown-it 的反斜杠转义（否则公式里的 `\,` `\frac` 每过一遍少一批）
- 文件末尾有没有换行按原文保留

验收：`node tools/test-roundtrip.mjs` 与 `node tests/roundtrip-in-app.mjs` 都要求
`sample/*.md` 逐字节一致。

## markdown 往返差异（保存后哪些写法会变）

MarkWrite 不保留原文：每次保存都是「解析 → 编辑 → 重新序列化」。
绝大多数写法逐字节不变，下面这些会被规整 —— 都是**有意**的取舍，不是 bug：

| 你写的 | 保存后变成 | 说明 |
|---|---|---|
| `[示例][1]` + `[1]: https://…` | `[示例](https://example.com)` | 引用式链接转行内，链接定义块消失 |
| `正文[^1]` + `[^1]: 注释` | `正文[^1](注释)` | 不认脚注语法，会变成怪链接 —— **不建议在 MarkWrite 里写脚注** |
| `<mark>高亮</mark>` | `==高亮==` | 渲染一致，源码变了；反向的 `==…==` 原样保留 |
| 紧凑表格 `\|a\|b\|`（竖线两边不空格） | `\| a \| b \|` | 单元格两侧补空格；分隔行统一成 `:---` / `---:` / `:---:` |
| `- a` / `* b` / `+ c` 混排 | 三种标记之间各插一个空行 | 不同标记是不同列表节点，序列化时分段输出 |
| 列表项第二段缩进 2 空格 | 缩进 4 空格 | 本项目的缩进约定就是 4 空格 |
| Setext 标题（文字下一行全是 `===` 或 `---`） | `# 标题` | Setext 转 ATX |
| 三个波浪线做围栏 | 三个反引号 | 围栏字符统一 |
| `__粗__` / `_斜_` | `**粗**` / `*斜*` | 强调标记统一成星号 |
| 连续多个空行 | 压成一个空行 | 空行不承载语义 |
| 段内换行 | 保留成裸换行（一个 \n） | CommonMark 里裸换行是「软换行」（GitHub 渲染成空格），MarkWrite 读回来按换行显示 |
| 行尾两个空格的硬换行 | 两个空格被去掉，只剩换行 | 显示效果不变，但和别处预览可能不同 |

逐字节不变的：行内 HTML（`<kbd>`、`<div>` 之类的整块 HTML）、行内/块公式、裸 URL 自动链接、
嵌套引用、有序列表的 `1)` 分隔符、围栏代码块内容。

随时可以复跑这份清单：`node tools/probe-roundtrip.mjs`（改了 `md.js` 之后尤其要跑）。

## 已迁移

- 文档模型 / 光标 / 选区 / 输入法 / 撤销 / 剪贴板：全部交给 ProseMirror
- 键位：回车（项末尾插在子树之后、空项逐层外退）、Tab / Shift-Tab、Ctrl+B/I、
  Ctrl+Z/Y、Ctrl+A、Shift+Enter 硬换行
- 输入规则：`#` 标题、`-` 列表、`1.` 有序列表、`>` 引用、``` 代码块
- 任务项：勾选框点击翻转、回车接着来一个未勾选项
- 粘贴 markdown：按块插入（不是一坨文本）
- 代码块高亮（hljs）
- 表格：真表格节点（prosemirror-tables），单元格可直接编辑，Tab / Shift+Tab 在单元格间跳，
  对齐方式按 `|:---:|` 那行保存；解析不出表格原文时才退回只读原文块。
  表格里右键有菜单，按「动词 × 行列」排成矩阵：

      插入   上方行 下方行 │ 左侧列 右侧列
      移动   上移   下移   │ 左移   右移
      删除   删行          │ 删列
      ───────────────────────────────
      对齐   左 中 右
      ───────────────────────────────
      删除表格        ← 危险色，先弹确认

  表头行不能上插/上移/删行，最后一行的「下移」、只有一列时的移动/删除都会置灰并给 tooltip。
  列宽可以拖（把鼠标放在单元格右边缘，出现强调色竖条时拖动，最小 56px）——
  **宽度只在本次会话有效**：GFM 表格里没有列宽语法，保存再打开会按内容重新排。
  （想要「记住列宽」只能另存一份边车文件，会破坏「一个 md 就是全部数据」，所以没做。）
- 标题层级提示：光标在标题里时，左侧显示 H1..H6（decoration 加 `.caret[data-hx]`）
- 源码视图：`toggleSource` / `Ctrl+/` 在所见即所得和等宽源码之间切换，切换时按滚动比例保住位置
- 主题：四套配色（简约/夜间/纸张/日光）按 `ThemePalette.cs` 的颜色落成 CSS 变量，
  字号、页宽、正文字体、代码字体都跟宿主设置走
- 宿主协议：ready / load / change / stats / content / exec / format / insert / insertImage /
  setPrefs / scroll / outlineNow / mode / replaceInDoc / replaceDone / forwardLinks
- 多光标：`Ctrl + 左键` 加/取消一个插入点（`Esc` 清空，普通点击自动收起）。
  打字、Backspace、Delete、Enter 同步到所有光标，一个事务一次撤销。
  中文走输入法上屏后再同步（compositionend 后用 diff 算出上屏文字补到其它光标），
  撤销/重做也是一组。额外光标画在文档之外的浮层里（`plugin view()` + `coordsAtPos`），
  不碰 ProseMirror 的 DOM —— 用 decoration 画会打断中文组词（见「界面约定」下的说明）。

## 还没做（按优先级）

1. 双链后续：`[[` 自动补全、未创建条目一键新建、反向链接缓存（现在每次切文档全量扫目录）
2. HTML 原生支持：静态 HTML 原样节点 + 可选渲染预览，动态部分只保存不执行
3. 真剪贴板图片粘贴（`imagePaste` → 宿主落盘 → `insertImage` 链路已通，没实机验过）
5. 导出 PDF 的样式细节 / 大文件（数 MB）性能

## 自动快照 / 崩溃恢复

- 有未保存修改的标签，每 6 秒把内容写一份到 `data\temp\recovery\<tabId>.json`
  （先写 `.tmp` 再替换，断电不会留下半截文件）。
- 正常保存、关闭标签、选择“不保存退出”时，对应快照立刻删除。
- 启动时若发现「快照内容 ≠ 磁盘内容」或文件已不在，弹「恢复未保存的文档」：
  左边选文档，右边是**逐行对比**（红 = 磁盘上的、绿 = 未保存的），右上角 `+N 行 −M 行`。
  改动旁边只留 3 行上下文，中间的相同内容折成「⋯ 折叠 N 行相同内容」，
  点一下就地展开；右上角「全部展开 / 折叠相同行」一键切换。
  对比用 Myers 行级 diff（`Services/LineDiff.cs`），行数超 2 万时退化成"只展示首尾差异块"，
  单文件最多渲染 1200 行，避免大文件卡住启动。
  恢复 = 作为**未保存**的标签打开（不动磁盘文件），丢弃 = 清空快照。
- 所以异常退出（崩溃、断电、任务管理器结束进程）最多丢 6 秒的编辑量。

## 版本历史

- 每次保存前，把磁盘上的旧内容存一份到 `data\history\<目录哈希>\`：
  `<文件名>.<yyyyMMdd-HHmmss>.md`（笔记旁边老的 `.history/` 只读兼容，不再往里写）。
- 保留份数在「设置」里配（默认 30，0 = 不限）；内容没变不重复存；单份上限 8 MB。
- 入口：文件菜单 → 「历史版本…」。列表第一条固定是「当前版本（磁盘上）」，点它回到最新；
  其余是磁盘快照，点一条载入编辑器（当作未保存改动，确认后 Ctrl+S）。
- 搜索 / 反向链接 / [[ 补全 / 预热都会跳过 `.history/` 和 `data\cache`。

## 设置

☰ 菜单 → 「设置…」，目前包含：

- 主题（四套，即时生效）
- 字体：正文 / 代码，各自从系统已安装的字体里选（「默认」= 跟随主题）
- 正文字号（12–26）
- 每个文件保留的历史版本数（0 = 不限）
- 图片存放位置：
  1. 笔记旁的 `assets/`（默认）
  2. 笔记旁的 `<笔记名>.assets/`（一篇一个目录，便于整体搬走）

（自定义固定目录已去掉：便携版里链接一律是相对路径，绝对路径会把「拷走整个文件夹」弄坏。）

图片位置**第一次启动时会问一次**，选完写 `FirstRunDone`，以后不再打扰；
点「以后再说」则先按 assets 走，下次启动再问。

三种进图方式，落点都是上面那个目录：
- 粘贴（Ctrl+V 截图/剪贴板里的图片，按真实类型存成 png/jpg/gif/webp）
- 拖拽（从资源管理器把图片拖进**编辑区**也行；保留原文件名，重名自动加 -2、-3…）
- 菜单「段落 → 插入图片…」（可选多张）

## 界面约定（改 UI 前先看）

主题统一、风格统一、操作习惯统一 —— 新增任何界面都按下面这套来，不要各写一套：

1. **窗口**：`WindowStyle=None` + `WindowChrome(CaptionHeight=44)` 自绘标题栏（标题 + 右上角 ✕，
   ✕ 要 `WindowChrome.SetIsHitTestVisibleInChrome(btn, true)`）；外框 1px `Line` 色，
   和页面同色时加一层 `DropShadowEffect`。
2. **弹框**：一律 `AskDialog(标题, 说明, 按钮[], 默认按钮, 取消按钮)` / `InfoDialog(标题, 说明)`，
   **禁止 `MessageBox`**（浅色 Windows 风格和四套主题不搭）。按钮固定用 `SideTab` 样式，
   主按钮加 `Foreground=Accent` + `SemiBold`；Esc = 取消，Enter = 默认按钮。
3. **列表行**：一律 `LinkRowBtn` 样式的 `Button`（`Border + MouseLeftButtonUp` 命中不稳、
   UIA/读屏点不到）。列表容器用 `PickerList`，自定义行内容时记得 `list.ItemTemplate = null;`。
4. **按钮**：普通操作用 `SideTab`（高 28、横向 padding 12），图标/关闭用 `FlatBtn`。
5. **滚动条**：样式定义在 `App.xaml`（Application 级），独立窗口自动继承；
   不要把 `ThinScrollBar` 往 `MainWindow.Resources` 里放 —— 那样历史/设置/搜索窗口会退回系统粗滚动条。
6. **文案**：按钮写「点了会做什么」（显示源码 / 隐藏源码），不写状态名。

## 多窗口 / 跨进程冲突

- 打开文件时先"占锁"：锁文件放在 `data\cache\locks\<路径哈希>.lock`（独占打开），
  旁边的 `.info` 记着 pid + 时间。不往笔记目录里放任何东西。
- 同一个文件已经在另一个 MarkWrite 窗口里开着 → 弹「文件已在另一个窗口打开」，
  可选「取消」或「仍然打开」；提示里会写对方 pid 和时间。
- 保存前仍然比对 `mtime/size`：磁盘被别人（另一个窗口、Typora、VS Code、同步工具）改过就弹
  「文件已被外部修改」，选「覆盖磁盘」才写。**这是最后一道闸，锁只是提前告知。**
- 关标签 / 退出程序会释放锁；进程崩了句柄也会随之释放，不会留死锁（`.lock` 残留能重新抢到）。

## 模板（新建笔记套骨架）

「文件 → 从模板新建…」（也能在命令面板搜「模板」）；设置里可以指定 **Ctrl+N 默认套哪个模板**。

内置五套：空白 / 日记 / 会议记录 / 读书笔记 / 周报。自定义模板：把 `.md` 放进
`data\setting	emplates`（窗口里「打开模板文件夹」直达），列表会自动出现，
文件名就是模板名。

变量（新建时替换）：

    {{title}}            模板名或标题（保存成文件后不会回填，是「建的时候」的值）
    {{date}}             2026-11-30
    {{time}}             16:01
    {{datetime}}         2026-11-30 16:01
    {{weekday}}          星期一
    {{date:yyyy/MM/dd}}  自定义 .NET 格式，date/time/datetime 都支持
    {{cursor}}           新建后光标落在这里（页面侧 setCursor）

实现：`Services/TemplateStore.cs`（读模板 + 变量替换 + 光标偏移）、`MainWindow.Templates.cs`
（新建、模板选择窗口、设置里的默认模板）。新建出的标签是未保存状态（`Dirty=true`），
第一次 `Ctrl+S` 才落盘、定文件名。

## 分屏

视图 → 分屏（也能在 `Ctrl+Shift+P` 里搜「分屏」）：

- **左右对照（同一文档）**：右边是只读镜像，打字时实时跟随（140ms 节流），左侧滚动按比例带动右侧。
- **并排打开另一篇…**：挑一个 md，右侧只读显示，滚动独立、带自己的标题和关闭按钮。
- **关闭**：或点右侧标题栏的 ✕。
- **比例可拖**：中间那条竖线能拖动（悬停才亮强调色），范围 20%–80%，**双击恢复 50%**。
  比例存进设置 `SplitRatio`，下次开分屏沿用；窗口缩放时按比例重算，不会挤成一条缝。
- **侧栏也能拖**：侧栏和正文之间那条 5px 的缝，悬停变强调色，宽度夹在 160–520 之间，
  存 `SidebarWidth`。

实现：页面里再挂一个只读的 ProseMirror 视图（`#side`），排版复用同一套 CSS
（`#editor …` 规则统一改到 `.pm-doc`，两个视图都带这个 class）。宿主只发
`{cmd:'split', mode:'same'|'other'|'off', md, title}`；切标签时宿主会重新送一遍
（`ReapplySplit`），右侧内容跟着当前标签走。

**右侧是有意只读的**：两个可编辑视图同时改同一份文档，撤销栈、脏标记、保存语义都会打架。
将来要做「两边都能编辑」，得先引入独立的文档 state 和各自的保存通道。
## 大纲

侧栏「大纲」列出全部标题（按级别缩进），**点一下跳到那一节**，并把目标标题放在视口
**视口 25% 处**（略高于四分之一，不头重脚轻）：首节因为顶到头只能贴顶，末尾那种没内容的标题只能到底——浏览器夹边即可。
滚正文时当前小节会自动高亮（viewport 顶部最后扫过的那个标题），
并把它滚进大纲列表的可见区。

实现：页面在滚动时按 `coordsAtPos` 算「顶部标题」，只有变化时才发
`{type:'outlineActive', pos}`（80ms 节流，打字/滚动都不额外扫全文）；
宿主按 pos 找到对应的大纲项，套 `AccentSoft` 底色 + `Accent` 文字。

## 命令面板与键位

`Ctrl+Shift+P` 打开命令面板：输入中文、拼音首字母（`daiban` → 待办）、英文别名或键位都能搜到，
↑↓ 选、Enter 执行、Esc 关闭；面板里显示每条命令当前的键位。

- **命令注册表**（`MainWindow.Commands.cs` 的 `BuildCommands()`）是唯一真源：面板、键位编辑、
  系统热键注册都从它读，不会再出现「菜单写着 Ctrl+N 但没人实现」。
- **冷门功能不再占全局键**：待办、导出 PDF/Word/HTML、历史版本、回收站、插入类（标题/表格/代码块/
  公式/图片）、侧栏切换都只在面板里跑，键位为「（无）」。
- **宿主命令的键位注册成系统热键**（`RegisterHotKey`，仅在窗口激活时）：这样中文输入法抢不走
  `Ctrl+Shift+F` 这类组合；注册失败（被别人占用）会写进 `%TEMP%\mw-debug.log` 的 `HOTKEYS` 行。
- **可配置**：设置 → 键位 →「编辑键位…」，点「修改」后按新组合（Backspace 清空 = 不用键位，
  Esc 取消），冲突当场标红；保存后立即重新注册。存在 `settings.json` 的 `Keybindings`（命令 id → 键位）。
- 编辑器内部的键（加粗/斜体/撤销/查找等 `Kind=editor`）不注册系统热键 —— 它们需要编辑器选区上下文，
  仍走页面 keymap，键位在面板里可见但暂不可改。

## 快捷键一览

`F1` 或 ☰ → 帮助 → 快捷键…：主题化窗口，按「文件 / 编辑 / 格式 / 视图 / 导航 / 输入」分组列出，
每条一行「说明 —— 键位」（键位用等宽字体画成小键帽），顶部有过滤框（输入「标签」「Ctrl」都能筛）。

- 菜单里的键位**直接从 `BuildMenu()` 实时取**（MenuItem.InputGestureText），菜单改了这里自动跟着变，
  不用维护第二份清单；
- 编辑器里那些不在菜单上的键（多光标、`==高亮==`、`[[双链]]`、表格里的 Tab…）写在
  `MainWindow.Shortcuts.cs` 的 `EditorShortcuts()` 静态表里，改 keymap 时记得同步；
- 两处重复的条目会去重：同名保留键位写得最全的那条，被包含的（`Ctrl+B` ⊂ `Ctrl+B / Ctrl+I`）丢掉。
- **`Ctrl+Shift+F` 会被中文输入法当成简繁切换吃掉**（页面收不到 keydown），所以目录搜索用
  `RegisterHotKey` 注册成系统热键（只在窗口激活时注册），并额外提供 `Ctrl+Alt+F` 作为备选；
  菜单和一览里都写成「Ctrl+Shift+F / Ctrl+Alt+F」。

## 双链悬停预览

鼠标停在 `[[x]]` / `[[x#y]]` 上 250ms，浮出目标笔记的内容：

- `[[x]]` → 目标笔记开头几行（跳过 YAML frontmatter 和第一个标题）；
- `[[x#y]]` → **y 那个标题下面的内容**（到下一个同级或更高级标题为止），不是笔记开头；
- 标题匹配忽略空格和常见中英文标点差异（`小节 一` 与 `小节一` 视为同一个）；
- 目标不存在 → 「还没有这篇笔记（点一下可以新建）」；
- 面板贴在链接下方，空间不够就翻到上方；鼠标移开 220ms 后消失，滚动 / Esc / 点击也会收起。

宿主侧：页面发 `{type:'wikiHover', id, target, anchor}`，宿主用 `ResolveWikiPath` 找文件、
`WikiPreview.Body` 摘正文（按 mtime+长度缓存），回 `{type:'wikiPreview', id, missing, title, anchor, body}`。

## 待办聚合

「文件 → 待办…」（`Ctrl+Shift+T`）：扫当前目录里所有 `- [ ]` / `- [x]`（也认 `*`、`+`、
缩进和 `>` 引用里的），按文件分组列出，点勾直接写回文件。

- 只认行首（允许缩进 / 引用前缀）的列表项；`1. [ ]` 这种编号列表不算待办。
- 写回时**优先读磁盘内容**（只有该标签有未保存改动时才用编辑器里的那份），
  所以勾一下不会顺带把整个文件重新序列化。
- 行号对不上（文件在别处改过）时会按待办文字全文再找一遍；仍找不到就提示重新扫描。
- 恢复后如果是当前标签，编辑器内容也跟着换掉并清脏标记 —— 否则下次保存会把刚勾的覆盖回去。
- 「隐藏已完成」只看未完成项；「第 N 行」按钮跳到对应位置。

## 回收站（用 Windows 自带的）

文件树右键「删除」= 送进 **Windows 回收站**（`SHFileOperation` + `FOF_ALLOWUNDO`），
还原在系统回收站里做（资源管理器 → 回收站）。程序不再在笔记目录里建 `.trash`。

- 任何位置都能用：桌面、任意盘、已打开文件夹之外 —— 不再需要"先打开所在文件夹"。
- 拒绝的情况（只读 / 被占用 / 超过回收站配额）会弹主题化对话框说明原因，
  并给一次「直接永久删除」的选择。
- ☰ → 文件 → 打开系统回收站：直接调起 `explorer.exe shell:RecycleBinFolder`。
- 为什么不用自建回收站：默认把 `.trash` 建在笔记目录，删桌面文件就会在桌面多一个
  隐藏目录（用户实测踩到），而且桌面/别的盘都得各来一份。

## 导出

**HTML：完全自包含**，一个文件拷到任何机器都能直接看
- 图片转成 `data:image/…;base64`（单张 >12MB 才回退成 `file://` 路径）
- 样式内嵌；公式字体只留 woff2 一条并内联成 `data:font/woff2`（woff/ttf 两条 src 删掉，
  否则体积翻三倍）；没有公式就整段不引 katex
- 代码高亮 CSS 按主题二选一，只在该文档有 hljs 时才带
- 打印样式：`@page` 16mm/14mm 边距；`pre/table/blockquote/.md-image` 整块不跨页，
  标题不落在页底

**PDF**：走 WebView2 `PrintToPdf`，打印设置里显式给了 0.6/0.55/0.5 英寸页边距、
打开背景色打印（代码块/引用底色才跟屏幕一致）、关掉系统页眉页脚。

**Word (.docx)**：手写 OOXML，不依赖 Office
- 图片：`![](…相对路径)` 独立成行时嵌入 `word/media/imageN.*`，按 PNG/JPEG/GIF 头读尺寸，
  超过版心宽度等比缩；找不到的图片退化成 `[alt]` 文本，不报错
- 支持标题 / 段落 / 粗斜体删除线行内代码 / 引用 / 列表（含任务项）/ 代码块 / 表格 / 分隔线

## 安全边界（打开别人的 .md 时）

- 编辑器页面加了 CSP：`default-src 'self'`、`connect-src 'none'` —— 页面不能联外网，
  所以 `.md` 里写外链图片 / 脚本请求，程序不会替它去访问外部服务器（实测 fetch 被拒）。
- `mw-img://` 只允许「当前文档目录 / 笔记根 / `data` / 文档目录的 `../media`」里的图片；
  别的绝对路径一律 403（防止一份 .md 靠 `mw-img://local/C:/...` 去读磁盘上任意文件）。
- `[[...]]` 解析结果必须落在笔记根或当前文档目录内，`[[../../../secret]]` 不会被解析出去。
- 原始 HTML 在编辑器里当纯文本显示（`<img onerror=...>` 不执行，实测 `window.__xss` 恒为 0）。
- 文件关联脚本只写 HKCU，不碰 HKLM，不复制文件。

## 绿色版发布（portable）

不做 installer，直接发一个文件夹：

```bash
dotnet publish -c Release -r win-x64 --self-contained false -o dist/MarkWrite-portable
```

产物是 `dist/MarkWrite-portable/`（约 13 MB），整个文件夹打包成 zip 发出去即可：

- `MarkWrite.exe` + `.dll`：.NET 10 运行时**需要用户机器自备**（Win11 一般有；
  要免依赖就加 `--self-contained true`，体积会到 70 MB 左右）
- `Resources/editor/`：前端（app.bundle.js、vendor、styles.css、index.html），
  必须跟 exe 一起待在 exe 同级目录下，否则 WebView2 打不开
- WebView2 Runtime：Win10/11 自带 Evergreen，一般不用管
- **便携**：所有用户数据都在 exe 同级的 `data\` 下（`notes/ setting/ history/ cache/ logs/ temp/`），
  不写 `%LOCALAPPDATA%`；整个文件夹拷到 U 盘就能在别的机器上用。唯一的外部写入是
  `install.cmd` 登记的那条 HKCU 文件关联。exe 目录不可写时才退回 `%LOCALAPPDATA%\MarkWrite`。
- 发布包瘦身：Release 不生成 pdb、不带依赖库的 `.xml`；`Resources/editor/vendor` 里
  曾经误带了一份嵌套的 `vendor/vendor`（4.8 MB 重复），已删除。当前 91 个文件 / 7.7 MB。

## 文件关联（脚本，不用 installer）

程序**不写注册表**。关联由发布包里的脚本负责，`packaging/` 里的文件会在
`dotnet publish` 时自动复制到发布目录：

- `install.cmd` → 只登记 `HKCU\Software\Classes` 下三项（ProgID / Applications /
  `.md\OpenWithProgids`），并在结尾告诉用户怎么自己设默认；不代为设置
- `uninstall.cmd` → 删掉这三项；如果 `.md` 的默认程序正好是 MarkWrite，
  连 `FileExts\.md\UserChoice` 一起删掉（复位），不会留下"双击没反应"的残留

只写 HKCU，不需要管理员。Win10/11 的默认程序是 `UserChoice` + 哈希保护，
第三方程序不能静默设置，最后一步要用户在系统弹窗里点一次。

`.ps1` 必须存成 **UTF-8 with BOM**：Windows PowerShell 5.1 读无 BOM 的 UTF-8
会按 ANSI 解析，中文注释里的引号/花括号会直接把脚本解析炸掉。
