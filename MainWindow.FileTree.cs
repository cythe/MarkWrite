using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Models;
using MarkWrite.Services;

namespace MarkWrite;

/// <summary>
/// 侧栏文件树的交互：单击选中、双击打开、右键文件菜单。
/// 放在单独的分部类里，免得 MainWindow.xaml.cs 继续膨胀。
/// </summary>
public partial class MainWindow
{
    // 右键当前命中的节点（菜单里所有动作都以它为目标）
    private FileNode? _ctxNode;

    private static FileNode? NodeOf(object src) =>
        (src as FrameworkElement)?.DataContext as FileNode;

    /* ---------------- 单击选中 / 双击打开 ---------------- */

    /// <summary>展开/收起一个目录节点（要先把对应的 TreeViewItem 找出来）</summary>
    private void SetStructureExpanded(FileNode node, bool expanded)
    {
        node.IsExpanded = expanded;
        if (FileTree.Items.Count == 0 || FileTree.Items[0] is not FileNode root) return;
        var chain = ChainToNode(root, node);
        if (chain == null) return;
        ItemsControl parent = FileTree;
        foreach (var item in chain)
        {
            (parent as FrameworkElement)?.UpdateLayout();
            if (parent.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem tvi) return;
            tvi.IsExpanded = expanded;
            tvi.UpdateLayout();
            parent = tvi;
        }
    }

    /// <summary>从任意命中元素往上找最近的 TreeViewItem</summary>
    private static TreeViewItem? NearestTreeItem(DependencyObject? src)
    {
        while (src != null)
        {
            if (src is TreeViewItem tvi) return tvi;
            src = src is Visual || src is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(src)
                : LogicalTreeHelper.GetParent(src);
        }
        return null;
    }

    /// <summary>从根到目标节点的链（按引用比较，用于展开/收起）</summary>
    private static List<FileNode>? ChainToNode(FileNode node, FileNode target)
    {
        if (ReferenceEquals(node, target)) return new List<FileNode> { node };
        foreach (var child in node.Children)
        {
            var sub = ChainToNode(child, target);
            if (sub != null) { sub.Insert(0, node); return sub; }
        }
        return null;
    }

    /* ---------------- 右键：选中命中的节点，并在鼠标位置弹菜单 ----------------
       不要再走 TreeView.ContextMenu + ContextMenuOpening：WPF 会用它自己的默认
       Placement 再开一次，菜单位置就跑到树左上角（用户看到“跑到 mdicon 上”）。
       这里直接 Handled = true，自己建菜单、自己定位置。 */

    private void FileTree_PreviewRightClick(object sender, MouseButtonEventArgs e)
    {
        _ctxNode = NodeOf(e.OriginalSource);
        if (_ctxNode == null) return;
        e.Handled = true;

        // 不能用 FileTree.ContainerFromElement：对嵌套的项它会返回最外层容器
        // （点 note-08.md 却把 mdicon 选中）。要从命中元素一路往上找最近的 TreeViewItem。
        if (NearestTreeItem(e.OriginalSource as DependencyObject) is TreeViewItem tvi)
            tvi.IsSelected = true;

        var n = _ctxNode;
        // 注意：不能用 ItemContainerStyle —— 它会把 MenuItem 的样式套到 Separator
        // 上（类型不匹配直接抛异常，程序就退出了）。逐项设置 Style 才安全。
        // 外框内边距跟主菜单保持一致（MenuStyle 默认 4）
        var cm = new ContextMenu { Style = (Style)FindResource("MenuStyle") };
        var itemStyle = (Style)FindResource("TreeMenuItem");
        var sepStyle = (Style)FindResource("MenuSepItem");
        MenuItem Sep() => new MenuItem { Style = sepStyle };
        MenuItem Item(string header, Action act)
        {
            var mi = MI(header, null, act);
            mi.Style = itemStyle;
            return mi;
        }

        // 位置自己算成绝对屏幕坐标（DIP）：Placement=MousePoint 在这种
        // “在 Preview 里开菜单”的场景会被 WPF 重新按目标控件摆放（跑到根节点上）
        var pt = PointToScreen(Mouse.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        cm.Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint;
        cm.HorizontalOffset = pt.X / dpi.DpiScaleX;
        cm.VerticalOffset = pt.Y / dpi.DpiScaleY;

        if (n.IsDir)
        {
            cm.Items.Add(Item("新建文件",  () => NewFileIn(n)));
            cm.Items.Add(Item("新建文件夹",  () => NewFolderIn(n)));
            cm.Items.Add(Sep());
        }
        else
        {
            cm.Items.Add(Item("打开",  () => _ = OpenPathAsync(n.Path!)));
            cm.Items.Add(Item("新窗口打开",  () => OpenInNewWindow(n.Path!)));
            cm.Items.Add(Sep());
        }

        cm.Items.Add(Item("重命名",  () => RenameNode(n)));
        cm.Items.Add(Item("复制文件路径",  () => CopyPath(n)));
        cm.Items.Add(Item("创建副本",  () => DuplicateNode(n)));
        cm.Items.Add(Sep());
        cm.Items.Add(Item("属性",  () => ShowProperties(n)));
        cm.Items.Add(Item("打开文件位置",  () => RevealInExplorer(n)));
        cm.Items.Add(Sep());
        cm.Items.Add(Item("删除",  () => DeleteNode(n)));

        // 等这次右键事件走完再开，避免同一次点击把它摆回默认位置
        Dispatcher.BeginInvoke(new Action(() => cm.IsOpen = true), System.Windows.Threading.DispatcherPriority.Background);
    }

    /* ---------------- 具体动作 ---------------- */

    private void OpenInNewWindow(string path)
    {
        try
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exe)) { Toast("拿不到程序路径"); return; }
            Process.Start(new ProcessStartInfo(exe, "\"" + path + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Toast("新窗口打开失败：" + ex.Message); }
    }

    private void CopyPath(FileNode n)
    {
        if (string.IsNullOrEmpty(n.Path)) return;
        try { Clipboard.SetText(n.Path!); Toast("已复制路径"); }
        catch (Exception ex) { Toast("复制失败：" + ex.Message); }
    }

    private void RevealInExplorer(FileNode n)
    {
        var p = n.Path;
        if (string.IsNullOrEmpty(p)) return;
        try
        {
            var args = n.IsDir ? "\"" + p + "\"" : "/select,\"" + p + "\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex) { Toast("打开失败：" + ex.Message); }
    }

    /// <summary>Windows 原生“属性”对话框</summary>
    private void ShowProperties(FileNode n)
    {
        var p = n.Path;
        if (string.IsNullOrEmpty(p)) return;
        try
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                lpVerb = "properties",
                lpFile = p,
                nShow = 5,                       // SW_SHOW
                fMask = SEE_MASK_INVOKEIDLIST,
            };
            if (!ShellExecuteEx(ref info)) Toast("打不开属性对话框");
        }
        catch (Exception ex) { Toast("属性失败：" + ex.Message); }
    }

    private void DeleteNode(FileNode n)
    {
        var p = n.Path;
        if (string.IsNullOrEmpty(p)) return;
        var kind = n.IsDir ? "文件夹" : "文件";
        var pick = AskDialog("移到回收站",
            $"把{kind}「{n.Name}」移到 Windows 回收站？" + Environment.NewLine + Environment.NewLine + p +
            Environment.NewLine + Environment.NewLine + "之后可以在系统回收站里还原（桌面、任何盘都能用）。",
            new[] { "取消", "移到回收站" }, defaultIndex: 0, cancelIndex: 0);
        if (pick != 1) return;
        try
        {
            var (ok, err) = ShellRecycle.MoveToRecycleBin(new[] { p! });
            if (!ok)
            {
                var forced = AskDialog("没能移到回收站",
                    "Windows 回收站拒绝了这次删除：" + (err ?? "未知原因") + Environment.NewLine + Environment.NewLine +
                    "（只读、被占用、或者文件太大超过了回收站配额。）" + Environment.NewLine + Environment.NewLine +
                    "要直接永久删除吗？",
                    new[] { "取消", "永久删除" }, defaultIndex: 0, cancelIndex: 0);
                if (forced != 1) return;
                if (n.IsDir) Directory.Delete(p!, true);
                else File.Delete(p!);
            }

            // 这个文件如果开着，把标签的连接断掉（内容还在，另存为可以救回来）
            var tab = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, p, StringComparison.OrdinalIgnoreCase));
            if (tab != null) { tab.FilePath = null; tab.Dirty = true; }

            ReloadTree();
            Toast(ok ? "已移入系统回收站" : $"已永久删除{kind}");
        }
        catch (Exception ex) { Toast("删除失败：" + ex.Message); }
    }

    private void DuplicateNode(FileNode n)
    {
        var p = n.Path;
        if (string.IsNullOrEmpty(p)) return;
        try
        {
            if (n.IsDir) { CopyDir(p!, UniquePath(p!, " - 副本")); }
            else
            {
                var target = UniquePath(p!, " - 副本");
                File.Copy(p!, target);
            }
            ReloadTree();
            Toast("已创建副本");
        }
        catch (Exception ex) { Toast("创建副本失败：" + ex.Message); }
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src))
            CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    /// <summary>a.md → "a - 副本.md"，重名再追加 (2)、(3)…</summary>
    private static string UniquePath(string path, string suffix)
    {
        var dir = Path.GetDirectoryName(path)!;
        var ext = Path.GetExtension(path);
        var stem = Path.GetFileNameWithoutExtension(path);
        var candidate = Path.Combine(dir, stem + suffix + ext);
        var i = 2;
        while (File.Exists(candidate) || Directory.Exists(candidate))
            candidate = Path.Combine(dir, stem + suffix + " (" + i++ + ")" + ext);
        return candidate;
    }

    private async void RenameNode(FileNode n)
    {
        var p = n.Path;
        if (string.IsNullOrEmpty(p)) return;
        if (!PromptText("重命名", n.Name, out var name)) return;
        name = name.Trim();
        if (name.Length == 0 || name == n.Name) return;

        // 只改名字，不允许输入路径分隔符
        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
        {
            Toast("名字里不能包含 \\ / : * ? 双引号 < > |");
            return;
        }

        var msg = await ApplyRenameAsync(p, n.IsDir, name);
        Toast(msg);
    }

    /// <summary>
    /// 执行重命名（不含对话框，方便别的入口复用/测试）。
    /// 除了改磁盘文件名和全库 [[双链]]，还要同步「编辑器里打开着的文档」——
    /// 只改磁盘的话，当前标签内容还是旧名字，正向链接面板就会显示「＋ 新建」。
    /// </summary>
    private async Task<string> ApplyRenameAsync(string p, bool isDir, string name)
    {
        // 先把编辑器里还没同步过来的内容取回来：scheduleSync 有 160ms 节流，
        // 不等这一下就重载，最后几十毫秒敲的字会丢。
        if (_editorTab != null && _current != null && ReferenceEquals(_editorTab, _current))
        {
            try { _current.Content = await GetContentAsync(); } catch { }
        }

        try
        {
            var dir = Path.GetDirectoryName(p)!;
            var target = Path.Combine(dir, name);
            if (File.Exists(target) || Directory.Exists(target)) return "同名文件已存在";

            var oldName = Path.GetFileNameWithoutExtension(p);
            var newName = Path.GetFileNameWithoutExtension(target);

            if (isDir) Directory.Move(p, target);
            else File.Move(p, target);

            // 开着的标签跟着改路径，否则保存会写回旧位置
            foreach (var tab in _tabs)
                if (string.Equals(tab.FilePath, p, StringComparison.OrdinalIgnoreCase))
                    tab.FilePath = target;

            var files = 0;
            var hits = 0;
            var linkHits = 0;
            var assetHitsTotal = 0;
            var assetFiles = 0;
            var failedWrites = 0;
            if (!isDir && !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
            {
                var root = _folderRoot ?? dir;
                var upd = LinkUpdater.RenameReferences(root, oldName, newName);
                files = upd.Files;
                hits = upd.Hits;
                linkHits = upd.Hits;
                failedWrites = upd.Failed;

                // doc-assets 模式：<旧名>.assets/ 目录跟着改名，并把引用一起改掉
                var assetsRenamed = false;
                var oldAssets = Path.Combine(dir, oldName + ".assets");
                var newAssets = Path.Combine(dir, newName + ".assets");
                if (Directory.Exists(oldAssets) && !Directory.Exists(newAssets))
                {
                    try
                    {
                        Directory.Move(oldAssets, newAssets);
                        assetsRenamed = true;
                        var assetHits = LinkUpdater.RenameAssetFolder(root, oldName + ".assets/", newName + ".assets/");
                        hits += assetHits.Hits;
                        assetHitsTotal = assetHits.Hits;
                        assetFiles = assetHits.Files;
                    }
                    catch (Exception ex) { Toast("图片目录改名失败：" + ex.Message); }
                }

                // 内存里的文档同样替换（保持脏标记不变：用户没动过就还是干净的）
                var needReload = false;
                foreach (var tab in _tabs)
                {
                    if (string.IsNullOrEmpty(tab.Content)) continue;
                    var next = LinkUpdater.ReplaceLinks(tab.Content, oldName, newName, out var local);
                    if (assetsRenamed)
                    {
                        next = LinkUpdater.ReplaceAssetPrefix(next, oldName + ".assets/", newName + ".assets/", out var ah);
                        local += ah;
                    }
                    if (local == 0) continue;
                    tab.Content = next;
                    if (ReferenceEquals(tab, _current)) needReload = true;
                }
                if (needReload && _current != null)
                {
                    var dirty = _current.Dirty;
                    var ratio = _current.ScrollRatio;
                    LoadTabIntoEditor(_current);
                    _current.Dirty = dirty;
                    _current.ScrollRatio = ratio;
                    RefreshLinks(_current);
                }
            }

            RebuildTabStrip();
            UpdateChrome();
            ReloadTree();

            if (linkHits > 0 || assetHitsTotal > 0)
            {
                var parts = new List<string>();
                if (linkHits > 0) parts.Add($"更新了 {files} 个文件里的 {linkHits} 处 [[双链]]");
                if (assetHitsTotal > 0) parts.Add($"更新了 {assetFiles} 个文件里的 {assetHitsTotal} 处图片链接");
                return "已重命名，并" + string.Join("、", parts) +
                       (failedWrites > 0 ? $"（{failedWrites} 个文件写入失败，可能只读）" : "");
            }
            return "已重命名";
        }
        catch (Exception ex)
        {
            return "重命名失败：" + ex.Message;
        }
    }

    private void NewFileIn(FileNode dirNode)
    {
        if (!PromptText("新建文件", "新建文档.md", out var name)) return;
        name = name.Trim();
        if (name.Length == 0) return;
        if (!Path.HasExtension(name)) name += ".md";
        try
        {
            var dir = dirNode.Path!;
            var path = Path.Combine(dir, name);
            if (File.Exists(path)) { Toast("同名文件已存在"); return; }
            File.WriteAllText(path, "# " + Path.GetFileNameWithoutExtension(name) + Environment.NewLine);
            ReloadTree();
            _ = OpenPathAsync(path);
        }
        catch (Exception ex) { Toast("新建文件失败：" + ex.Message); }
    }

    private void NewFolderIn(FileNode dirNode)
    {
        if (!PromptText("新建文件夹", "新建文件夹", out var name)) return;
        name = name.Trim();
        if (name.Length == 0) return;
        try
        {
            var path = Path.Combine(dirNode.Path!, name);
            if (Directory.Exists(path)) { Toast("同名文件夹已存在"); return; }
            Directory.CreateDirectory(path);
            ReloadTree();
        }
        catch (Exception ex) { Toast("新建文件夹失败：" + ex.Message); }
    }

    /// <summary>重建树并尽量把当前编辑的文件重新选中</summary>
    private void ReloadTree()
    {
        var root = _folderRoot;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;

        // 外部变化触发的刷新很频繁（每次保存都会来一次），要保住用户展开的目录，
        // 否则一保存树就全收起来了。
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var top in FileTree.ItemsSource as IEnumerable<FileNode> ?? Array.Empty<FileNode>())
            CollectExpanded(top, expanded);

        var active = _current?.FilePath;
        _activeNode = null;
        LoadFolder(root!);

        foreach (var top in FileTree.ItemsSource as IEnumerable<FileNode> ?? Array.Empty<FileNode>())
            ApplyExpanded(top, expanded);

        if (!string.IsNullOrEmpty(active)) SelectFileInTree(active!);
    }

    private static void CollectExpanded(FileNode node, HashSet<string> set)
    {
        if (node.IsDir && node.IsExpanded && !string.IsNullOrEmpty(node.Path)) set.Add(node.Path!);
        foreach (var c in node.Children) CollectExpanded(c, set);
    }

    private static void ApplyExpanded(FileNode node, HashSet<string> set)
    {
        if (node.IsDir && !string.IsNullOrEmpty(node.Path)) node.IsExpanded = set.Contains(node.Path!);
        foreach (var c in node.Children) ApplyExpanded(c, set);
    }

    /* ---------------- 通用输入框（新建/重命名用） ---------------- */

    private bool PromptText(string title, string initial, out string result)
    {
        result = "";

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");

        var win = new Window
        {
            Title = title,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 420,
            Height = 190,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Background = panelBrush,
            Foreground = fgBrush,
            FontFamily = FontFamily,
        };
        System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 40,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            Margin = new Thickness(0, 0, 0, 10),
        };
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var box = new TextBox
        {
            Text = initial,
            FontSize = 13,
            Padding = new Thickness(6, 5, 6, 5),
            BorderBrush = lineBrush,
            Background = (Brush)FindResource("SubBg"),
            Foreground = fgBrush,
            CaretBrush = fgBrush,
        };
        Grid.SetRow(box, 1);
        root.Children.Add(box);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        var tabStyle = (Style)FindResource("SideTab");
        var ok = new Button { Content = "确定", Width = 76, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0), Style = tabStyle, Foreground = (Brush)FindResource("Accent"), FontWeight = FontWeights.SemiBold };
        var cancel = new Button { Content = "取消", Width = 76, Height = 28, IsCancel = true, Style = tabStyle };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        var outer = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        };
        win.Content = outer;

        var picked = "";
        ok.Click += (_, _) => { picked = box.Text; win.DialogResult = true; };
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };

        if (win.ShowDialog() != true) return false;
        result = picked;
        return true;
    }

    /* ---------------- shell32 ---------------- */

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);
}
