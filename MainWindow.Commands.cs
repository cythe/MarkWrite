using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    private List<CommandSpec>? _commands;

    /// <summary>
    /// 全部命令（命令面板 + 可配置键位的唯一来源）。
    /// 图标/键位文案要和菜单保持一致：菜单里显示的键位就是这里 Gesture 的原样文本。
    /// </summary>
    private List<CommandSpec> BuildCommands()
    {
        if (_commands != null) return _commands;

        void Later(Func<System.Threading.Tasks.Task> f) => _ = f();

        _commands = new List<CommandSpec>
        {
            // ---- 文件 ----
            new("file.new", "新建文档", "文件", "Ctrl+N", "xinjian new xj", "host", CreateNewTab, true),
            new("file.open", "打开文件…", "文件", "Ctrl+O", "dakai open", "host", ShowOpenDialog, true),
            new("file.newFromTemplate", "从模板新建…", "文件", null, "muban template xinjian", "host", ShowTemplatePicker, true),
            new("file.openFolder", "打开文件夹…", "文件", null, "dakai wenjianjia folder", "host",
                () => OpenFolder_Click(this, new RoutedEventArgs()), true),
            new("file.save", "保存", "文件", "Ctrl+S", "baocun save", "host", () => Later(() => SaveCurrentAsync(false)), true),
            new("file.saveAs", "另存为…", "文件", "Ctrl+Shift+S", "lingcunwei saveas", "host", () => Later(() => SaveCurrentAsync(true)), true),
            new("file.reload", "重新载入（丢弃本地修改）", "文件", null, "zhongxin reload", "host", () => Later(ReloadCurrentAsync), true),
            new("file.history", "历史版本…", "文件", null, "lishi history banben", "host", ShowHistory, true),
            new("file.trash", "打开系统回收站", "文件", null, "huishouzhan recycle trash", "host", ShellRecycle.OpenRecycleBin, true),
            new("file.images", "整理图片…（压缩 / 删无引用）", "文件", null, "zhengli tupian image assets organize", "host",
                () => _ = ShowImageAssetsAsync(), true),
            new("file.todo", "待办…", "文件", null, "daiban todo renwu", "host", ShowTodos, true),
            new("file.exportHtml", "导出 HTML…", "导出", null, "daochu export html", "host", () => Later(ExportHtmlAsync), true),
            new("file.exportPdf", "导出 PDF…", "导出", null, "daochu export pdf", "host", () => Later(ExportPdfAsync), true),
            new("file.exportWord", "导出 Word…", "导出", null, "daochu export word docx", "host", () => Later(ExportWordAsync), true),
            new("file.closeTab", "关闭标签", "文件", "Ctrl+W", "guanbi close tab", "host", () => Later(() => CloseTabAsync(_current)), true),
            new("file.openExternal", "在外部程序中打开…", "文件", null, "waibu external", "host", OpenExternally, true),
            new("file.quit", "退出", "文件", null, "tuichu quit exit", "host", Close, true),

            // ---- 编辑（菜单里的一组，面板也能搜）----
            new("edit.undo", "撤销", "编辑", "Ctrl+Z", "chexiao undo", "host", () => Send(new { cmd = "exec", op = "undo" }), true),
            new("edit.redo", "重做", "编辑", "Ctrl+Y", "zhongzuo redo", "host", () => Send(new { cmd = "exec", op = "redo" }), true),
            new("edit.selectAll", "全选", "编辑", "Ctrl+A", "quanxuan selectall", "host", () => Send(new { cmd = "exec", op = "selectAll" }), true),

            // ---- 导航 ----
            new("nav.searchFolder", "在目录中搜索…", "导航", "Ctrl+Shift+F / Ctrl+Alt+F", "sousuo search find", "host", ShowFolderSearch, true),
            new("nav.find", "在本文中查找", "导航", "Ctrl+F", "chazhao find", "editor", () => Send(new { cmd = "find" }), true),
            new("nav.replace", "在本文中查找并替换", "导航", "Ctrl+H", "tihuan replace", "editor", () => Send(new { cmd = "findReplace" }), true),
            new("nav.nextTab", "下一个标签", "导航", "Ctrl+Tab", "xiayige tab next", "host", () => CycleTab(1), false),
            new("nav.prevTab", "上一个标签", "导航", "Ctrl+Shift+Tab", "shangyige tab prev", "host", () => CycleTab(-1), false),
            new("nav.source", "显示 / 隐藏源码", "导航", "Ctrl+/", "yuanyuan source markdown", "editor", () => Send(new { cmd = "toggleSource" }), true),
            new("nav.palette", "命令面板…", "导航", "Ctrl+Shift+P", "mingling palette command", "host", ShowPalette, false),
            new("nav.shortcuts", "快捷键一览…", "导航", "F1", "kuaijiejian shortcut help", "host", ShowShortcuts, true),

            // ---- 视图 ----
            new("view.files", "侧栏：文件", "视图", null, "cebian wenjian sidebar files", "host", () => ShowSideMode("files"), true),
            new("view.outline", "侧栏：大纲", "视图", null, "cebian dagang sidebar outline", "host", () => ShowSideMode("outline"), true),
            new("view.links", "侧栏：链接", "视图", null, "cebian lianjie sidebar links", "host", () => ShowSideMode("links"), true),
            new("view.sidebar", "显示 / 隐藏侧栏", "视图", null, "cebian sidebar", "host", () => { ApplySidebarVisibility(!_settings.SidebarVisible); _settings.Save(); }, true),
            new("view.splitSame", "分屏：左右对照（同一文档）", "视图", null, "fenping split same duizhao", "host", SplitSameDoc, true),
            new("view.splitOther", "分屏：并排打开另一篇…", "视图", null, "fenping split other bingpai", "host", SplitOpenOther, true),
            new("view.splitOff", "分屏：关闭", "视图", null, "fenping split close off", "host", SplitOff, true),
            new("view.sourceToggle", "源码视图开关", "视图", null, "yuanyuan source", "host", () => Send(new { cmd = "toggleSource" }), false),
            new("view.fontUp", "放大字号", "视图", null, "fangda zihao fontsize bigger", "host", () => ChangeFontSize(1), true),
            new("view.fontDown", "缩小字号", "视图", null, "suoxiao zihao fontsize smaller", "host", () => ChangeFontSize(-1), true),
            new("view.fontReset", "重置字号", "视图", null, "chongzhi zihao fontsize reset", "host", () => ChangeFontSize(0), true),

            // ---- 段落 / 格式（插入类，走面板）----
            new("para.p", "正文", "段落", null, "zhengwen paragraph body", "host", () => Send(new { cmd = "toParagraph" }), true),
            new("para.h1", "一级标题", "段落", null, "h1 biaoti title", "host", () => InsertSnippet("# "), true),
            new("para.h2", "二级标题", "段落", null, "h2 biaoti title", "host", () => InsertSnippet("## "), true),
            new("para.h3", "三级标题", "段落", null, "h3 biaoti title", "host", () => InsertSnippet("### "), true),
            new("para.quote", "引用", "段落", null, "yinyong quote", "host", () => InsertSnippet("> "), true),
            new("para.ul", "无序列表", "段落", null, "wuxu list bullet", "host", () => InsertSnippet("- "), true),
            new("para.ol", "有序列表", "段落", null, "youxu list ordered", "host", () => InsertSnippet("1. "), true),
            new("para.task", "任务列表", "段落", null, "renwu task todo", "host", () => InsertSnippet("- [ ] "), true),
            new("para.hr", "分割线", "段落", null, "fengexian hr divider", "host", () => InsertSnippet("---\n\n"), true),
            new("para.table", "表格…", "段落", null, "biaoge table", "host", () => Send(new { cmd = "insertTable" }), true),
            new("para.code", "代码块", "段落", null, "daima code block", "host", () => InsertSnippet("```\n\n```\n\n"), true),
            new("para.math", "公式块", "段落", null, "gongshi math formula", "host", () => InsertSnippet("$$\n\n$$\n\n"), true),
            new("table.align", "表格等宽对齐（本文件）", "段落", null, "biaoge duiqi align tabular table", "host",
                () => Send(new { cmd = "alignTables", on = true }), true),
            new("para.mermaid", "Mermaid 图", "段落", null, "mermaid tu graph", "host", () => InsertSnippet("```mermaid" + Environment.NewLine + "graph LR" + Environment.NewLine + "  A --> B" + Environment.NewLine + "```" + Environment.NewLine + Environment.NewLine), true),
            new("para.image", "插入图片…", "段落", null, "tupian image insert", "host", () => Later(PickImageAsync), true),

            new("fmt.bold", "加粗", "格式", "Ctrl+B", "jiacu bold", "editor", () => Send(new { cmd = "format", mark = "**" }), true),
            new("fmt.italic", "斜体", "格式", "Ctrl+I", "xieti italic", "editor", () => Send(new { cmd = "format", mark = "*" }), true),
            new("fmt.strike", "删除线", "格式", "Ctrl+Shift+X", "shanchuxian strike", "editor", () => Send(new { cmd = "format", mark = "~~" }), true),
            new("fmt.highlight", "高亮", "格式", null, "gaoliang highlight", "editor", () => Send(new { cmd = "format", mark = "==" }), true),
            new("fmt.code", "行内代码", "格式", "Ctrl+E", "hangnei code inline", "editor", () => Send(new { cmd = "format", mark = "`" }), true),

            // ---- 设置 / 帮助 ----
            new("app.settings", "设置…", "设置", null, "shezhi settings preferences", "host", ShowSettings, true),
            new("app.keybindings", "键位设置…", "设置", null, "jianwei keybinding shortcut keys", "host", ShowKeybindings, true),
            new("app.about", "关于 MarkWrite", "帮助", null, "guanyu about", "host",
                () => InfoDialog("关于 MarkWrite",
                    "MarkWrite 1.0" + Environment.NewLine + Environment.NewLine +
                    "所见即所得 Markdown 编辑器：WPF + WebView2 + ProseMirror" + Environment.NewLine + Environment.NewLine +
                    "命令面板：Ctrl+Shift+P（记不住快捷键就搜命令）"), true),
        };
        return _commands;
    }

    private void ExecuteCommand(CommandSpec cmd)
    {
        try { cmd.Run(); }
        catch (Exception ex) { Toast("命令执行失败：" + ex.Message); }
    }

    /// <summary>键位：settings 里覆盖优先，空串表示「禁用这个命令的键位」</summary>
    private string? EffectiveGesture(CommandSpec cmd)
    {
        if (_settings.Keybindings != null && _settings.Keybindings.TryGetValue(cmd.Id, out var custom))
            return string.IsNullOrWhiteSpace(custom) ? null : custom;
        return cmd.Gesture;
    }
}
