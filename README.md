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
- 表格目前整块原样存（`table_raw` 只读节点）
- 关掉 markdown-it 的反斜杠转义（否则公式里的 `\,` `\frac` 每过一遍少一批）
- 文件末尾有没有换行按原文保留

验收：`node tools/test-roundtrip.mjs` 与 `node tests/roundtrip-in-app.mjs` 都要求
`sample/*.md` 逐字节一致。

## 已迁移

- 文档模型 / 光标 / 选区 / 输入法 / 撤销 / 剪贴板：全部交给 ProseMirror
- 键位：回车（项末尾插在子树之后、空项逐层外退）、Tab / Shift-Tab、Ctrl+B/I、
  Ctrl+Z/Y、Ctrl+A、Shift+Enter 硬换行
- 输入规则：`#` 标题、`-` 列表、`1.` 有序列表、`>` 引用、``` 代码块
- 任务项：勾选框点击翻转、回车接着来一个未勾选项
- 粘贴 markdown：按块插入（不是一坨文本）
- 代码块高亮（hljs）
- 表格：真表格节点（prosemirror-tables），单元格可直接编辑，Tab / Shift+Tab 在单元格间跳，
  对齐方式按 `|:---:|` 那行保存；解析不出表格原文时才退回只读原文块
- 标题层级提示：光标在标题里时，左侧显示 H1..H6（decoration 加 `.caret[data-hx]`）
- 源码视图：`toggleSource` / `Ctrl+/` 在所见即所得和等宽源码之间切换，切换时按滚动比例保住位置
- 主题：四套配色（简约/夜间/纸张/日光）按 `ThemePalette.cs` 的颜色落成 CSS 变量，
  字号、页宽、正文字体、代码字体都跟宿主设置走
- 宿主协议：ready / load / change / stats / content / exec / format / insert / insertImage /
  setPrefs / scroll / outlineNow / mode

## 还没迁（按优先级）

1. 公式（KaTeX 行内 `$..$`、块级 `$$..$$`）与 Mermaid：现在按普通文本/代码块显示
2. 查找替换（`find` / `findReplace`）
3. 导出 HTML（`exportHtml`）、大纲点击跳转（`gotoBlock`）
4. 粘贴图片（`imagePaste` → 宿主落盘 → `insertImage` 已通，剪贴板图片事件未接）
5. 打印 / 导出 PDF 的样式细节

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
- 用户数据（配置、标签列表、WebView2 缓存）写在 `%LOCALAPPDATA%\MarkWrite`，
  不落在程序目录，所以整个文件夹可以随便挪

## 文件关联（不用 installer）

启动时会往 `HKCU\Software\Classes` 写一份登记（不需要管理员、不写 HKLM）：

```
HKCU\Software\Classes\MarkWrite.md\shell\open\command   ->  "…\MarkWrite.exe" "%1"
HKCU\Software\Classes\MarkWrite.md\DefaultIcon           ->  "…\MarkWrite.exe",0
HKCU\Software\Classes\Applications\MarkWrite.exe\...    ->  让"打开方式"里显示 MarkWrite
HKCU\Software\Classes\.md\OpenWithProgids\MarkWrite.md   ->  挂进 .md 的候选打开方式
```

所以 MarkWrite 会固定出现在 .md 的"打开方式"列表里；exe 被搬走以后，
下次启动会按新路径重新登记。

想把 MarkWrite 设成**默认**程序：菜单 `☰ → 文件 → 设为默认打开方式（.md）…`，
程序会唤起系统的"打开方式"对话框，用户勾上"始终使用此应用"就成。

> Win10/11 起默认程序是 `UserChoice` + 哈希保护的，**第三方程序不允许静默设置**，
> 只能登记候选 + 让用户点一次。这也是绿色版唯一稳妥的做法，别去改 UserChoice 的哈希。
