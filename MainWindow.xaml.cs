using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Models;
using MarkWrite.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace MarkWrite;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly ObservableCollection<DocTab> _tabs = new();
    private readonly string? _startupFile;
    private DocTab? _current;
    private bool _ready;
    // 每次切换标签自增，用来判断"这次切换是不是已经被更新的操作取代了"
    private int _switchSeq;
    // 编辑器当前装着哪个标签、这次 load 的序号；用来丢弃旧文档迟到的消息
    private DocTab? _editorTab;
    private int _loadSeq;
    private readonly List<string> _pending = new();
    private string? _folderRoot;
    // 侧栏里当前高亮的文件节点（换文件时清掉上一个的 IsActive）
    private FileNode? _activeNode;
    private List<OutlineItem> _outline = new();
    // 大纲项 id → 那个可点的高亮块；滚正文时据此标出当前小节
    private readonly Dictionary<string, Border> _outlineBorders = new();
    private string? _outlineActiveId;
    private TaskCompletionSource<string>? _contentTcs;
    private TaskCompletionSource<string>? _exportTcs;
    private bool _forceClose;

    /* ---- 自动快照（崩溃恢复） ---- */
    private readonly RecoveryStore _recovery = new();
    // tabId → 上次写进快照的内容，避免同一份内容反复写盘
    private readonly Dictionary<string, string> _snapshotted = new();
    // 上次快照时间：大文档降频用
    private readonly Dictionary<string, DateTime> _snapshotAt = new();

    private string EditorDir => Path.Combine(AppContext.BaseDirectory, "Resources", "editor");

    public MainWindow()
    {
        InitializeComponent();
        var argv = Environment.GetCommandLineArgs();
        if (argv.Length > 1 && !argv[1].StartsWith("-", StringComparison.Ordinal) && File.Exists(argv[1]))
            _startupFile = argv[1];
        _tabs.CollectionChanged += (_, _) => RebuildTabStrip();
        Loaded += Window_Loaded;
        Closing += Window_Closing;
        StateChanged += (_, _) => UpdateMaxButton();
        SideSplitter.DragCompleted += (_, _) =>
        {
            _settings.SidebarWidth = Math.Clamp(SideCol.ActualWidth, 160, 520);
            _settings.Save();
        };
    }

    /* ===================== 启动 ===================== */

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // WebView2 进程启动最快也要一秒多：先让它跑起来，界面初始化在后面并行做
        _ = InitWebAsync();
        BootLog("InitWebAsync kicked, start UI init");
        RestoreWindow();
        ApplyTheme(_settings.Theme, notifyEditor: false);
        ShowSideMode(_settings.SidebarMode);
        // F1 = 快捷键一览（WebView2 里按键先到页面，F1 不拦，会在窗口级别冒上来）
        HookCommandHotkeys();
        // 便携版：没打开过文件夹就从 data/notes 起步（第一次运行自动建）
        if (string.IsNullOrEmpty(_settings.LastFolder))
        {
            try
            {
                Directory.CreateDirectory(Services.AppPaths.Notes);
                LoadFolder(Services.AppPaths.Notes);
            }
            catch { }
        }
        PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.F1) { ke.Handled = true; ShowShortcuts(); }
        };
        ApplySidebarVisibility(_settings.SidebarVisible);
        ShowWelcome(true);
        UpdateModeButton();
        BuildOutlinePanel();

        // 每 6 秒给脏文档拍一张快照（崩溃/断电后可恢复）
        var autosave = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        autosave.Tick += (_, _) => AutoSnapshot();
        autosave.Start();
        // 第一次用：先把图片存哪儿定下来（后面基本不会动）
        // 启动时要打开的文档放到后台做；如果这期间用户已经自己打开了别的文件，
        // 就不要再把界面抢回启动文件（之前"选了另一个文件，打开的却是 try-now.md"
        // 就是这个竞态：启动的 OpenPathAsync 比用户的操作后完成）
        // 顺序很重要：先把启动文件/上次会话的标签恢复出来，再检查崩溃快照。
        // 否则两者并发：会话恢复开一个 test.md，快照恢复又加一个 test.md，变成两个同文件标签。
        _ = StartupThenRecoveryAsync();
        BootLog("Window_Loaded end");

        // 首次运行的图片位置选择：等编辑器就绪、启动文档也加载完再弹，别把它挡在门外
        if (!_settings.FirstRunDone) _ = ShowFirstRunAfterReadyAsync();












        if (Environment.GetEnvironmentVariable("MW_TEST_UI") == "images")
            _ = Task.Delay(5000).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => _ = ShowImageAssetsAsync())));






    }

    /// <summary>首次运行的图片位置选择：等页面 ready（启动文档加载完）再弹模态框</summary>
    private async Task ShowFirstRunAfterReadyAsync()
    {
        for (var i = 0; i < 120 && !_ready; i++) await Task.Delay(50);   // 最多等 6 秒
        await Task.Delay(300);                                           // 让 load 先落地
        if (!_settings.FirstRunDone) ShowImageStorageFirstRun();
    }

    /* ===================== 自动快照 / 崩溃恢复 ===================== */

    /// <summary>把还在脏状态、且内容变过的标签写进快照目录</summary>
    private void AutoSnapshot()
    {
        if (_tabs.Count == 0) return;
        foreach (var t in _tabs.ToList())
        {
            if (!t.Dirty || string.IsNullOrEmpty(t.Content))
            {
                // 已经保存（或空文档）的标签没有恢复价值，顺手清掉旧快照
                _snapshotAt.Remove(t.Id);
                if (_snapshotted.Remove(t.Id)) _recovery.Remove(t.Id);
                continue;
            }
            if (_snapshotted.TryGetValue(t.Id, out var last) && last == t.Content) continue;

            // 大文档（>2MB）放宽到 30 秒一次：每次都要把整篇序列化成 JSON，太勤会把 UI 拖卡
            var now = DateTime.Now;
            if (t.Content.Length > 2_000_000 &&
                _snapshotAt.TryGetValue(t.Id, out var at) &&
                (now - at).TotalSeconds < 30) continue;

            var entry = new RecoveryEntry
            {
                TabId = t.Id,
                FilePath = t.FilePath,
                Title = t.SafeName,
                Content = t.Content,
                SavedAt = now,
            };
            _snapshotted[t.Id] = t.Content;
            _snapshotAt[t.Id] = now;
            // 序列化 + 写盘放到后台：主线程只挑一份字符串引用，卡顿不再落在输入上
            _ = Task.Run(() => _recovery.Save(entry));
        }
    }

    /// <summary>启动流程：先恢复启动文件/上次会话的标签，再检查崩溃快照</summary>
    private async Task StartupThenRecoveryAsync()
    {
        try
        {
            if (_startupFile != null) await OpenStartupFileAsync(_startupFile);
            else await RestoreSessionAsync();
        }
        catch (Exception ex) { MWLOG("启动恢复标签失败: " + ex); }
        await CheckRecoveryAsync();
    }

    /// <summary>启动时检查快照：内容与磁盘不一致（或文件已没了）才提示恢复</summary>
    private async Task CheckRecoveryAsync()
    {
        try { await CheckRecoveryCoreAsync(); }
        catch (Exception ex) { MWLOG("RECOVERY 失败: " + ex); }
    }

    private async Task CheckRecoveryCoreAsync()
    {
        // 恢复只针对「上次意外退出」的保险。如果现在还有别的 MarkWrite 窗口在跑，
        // 那些快照很可能就是它当前正在编辑的未保存标签（双击另一个文件开了新窗口），
        // 不是崩溃残留 —— 不弹框、也不清快照，留给那个窗口正常保存/关闭时处理。
        try
        {
            var others = System.Diagnostics.Process.GetProcessesByName("MarkWrite")
                .Count(pr => pr.Id != Environment.ProcessId);
            if (others > 0) { MWLOG("RECOVERY 跳过：还有 " + others + " 个 MarkWrite 实例在运行"); return; }
        }
        catch { }

        List<RecoveryEntry> all;
        try { all = _recovery.List(); } catch { return; }
        MWLOG("RECOVERY 快照数=" + all.Count);
        if (all.Count == 0) return;

        var candidates = all.Where(e =>
        {
            try
            {
                if (string.IsNullOrEmpty(e.FilePath) || !File.Exists(e.FilePath)) return true;
                return File.ReadAllText(e.FilePath, Encoding.UTF8) != e.Content;
            }
            catch { return true; }
        }).ToList();

        if (candidates.Count == 0) { _recovery.Clear(); return; }

        if (!ShowRecoveryDialog(candidates))
        {
            _recovery.Clear();
            return;
        }

        DocTab? first = null;
        var appliedExisting = false;
        foreach (var e in candidates)
        {
            var path = !string.IsNullOrEmpty(e.FilePath) && File.Exists(e.FilePath!) ? e.FilePath : null;
            // 同一个文件已经作为标签开着（启动文件 / 上次会话恢复出来的）→ 把快照内容
            // 灌回那个标签，不要再开第二个同名标签
            var same = path != null
                ? _tabs.FirstOrDefault(t => !string.IsNullOrEmpty(t.FilePath) &&
                    string.Equals(Path.GetFullPath(t.FilePath!), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                : null;
            if (same != null)
            {
                same.Content = e.Content;
                same.Dirty = true;
                appliedExisting = true;
                first ??= same;
            }
            else
            {
                var tab = new DocTab { FilePath = path, Content = e.Content, Dirty = true };
                _tabs.Add(tab);
                first ??= tab;
            }
        }
        _recovery.Clear();
        _snapshotted.Clear();
        if (first != null)
        {
            if (appliedExisting)
            {
                if (ReferenceEquals(first, _current)) LoadTabIntoEditor(first);
                else await SwitchToAsync(first);
                UpdateChrome();
            }
            else await SwitchToAsync(first);
        }
        Toast($"已恢复 {candidates.Count} 个未保存的文档");
    }

    /// <summary>恢复确认框（自绘，跟主题一致）：左边选文档，右边看「未保存版本 vs 磁盘」的逐行对比</summary>
    private bool ShowRecoveryDialog(List<RecoveryEntry> entries)
    {
        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");

        var win = new Window
        {
            Title = "恢复未保存的文档",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 940,
            Height = 620,
            MinWidth = 680,
            MinHeight = 420,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanResize,
            Background = panelBrush,
            Foreground = fgBrush,
            FontFamily = FontFamily,
        };
        System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 44,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- 标题栏 ----
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "恢复未保存的文档",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        });
        var closeBtn = new Button
        {
            Content = "✕",
            Width = 38,
            Height = 28,
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)FindResource("FlatBtn"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        Grid.SetColumn(closeBtn, 1);
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // ---- 主体：左列表 + 右 diff ----
        var body = new Grid { Margin = new Thickness(14, 0, 14, 10) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel();
        left.Children.Add(new TextBlock
        {
            Text = "这些文档有未保存的修改",
            Foreground = mutedBrush,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 6),
        });

        var ordered = entries.OrderByDescending(x => x.SavedAt).ToList();
        var list = new ListBox
        {
            Style = (Style)FindResource("PickerList"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = subBrush,
        };
        // PickerList 自带的 ItemTemplate 是 {Binding}，会把我们塞进去的 StackPanel 显示成
        // "System.Windows.Controls.StackPanel" —— 清掉本地覆盖，让条目内容原样显示
        list.ItemTemplate = null;
        foreach (var e in ordered)
        {
            var row = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
            row.Children.Add(new TextBlock
            {
                Text = e.Title,
                Foreground = fgBrush,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
            });
            row.Children.Add(new TextBlock
            {
                Text = (string.IsNullOrEmpty(e.FilePath) ? "（未曾保存到文件）" : e.FilePath!)
                       + "  ·  " + e.SavedAt.ToString("MM-dd HH:mm"),
                Foreground = mutedBrush,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            list.Items.Add(row);
        }
        left.Children.Add(list);
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        // 右侧对比区
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var diffHead = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        diffHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        diffHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        diffHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var diffTitle = new TextBlock
        {
            Text = "选择左边的一项，这里显示它和磁盘文件的差异",
            Foreground = mutedBrush,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var diffSummary = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        var foldToggle = new Button
        {
            Content = "全部展开",
            Height = 22,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(10, 0, 0, 0),
            FontSize = 11.5,
            Style = (Style)FindResource("FlatBtn"),
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(diffSummary, 1);
        Grid.SetColumn(foldToggle, 2);
        diffHead.Children.Add(diffTitle);
        diffHead.Children.Add(diffSummary);
        diffHead.Children.Add(foldToggle);
        Grid.SetRow(diffHead, 0);
        right.Children.Add(diffHead);

        var diffScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = subBrush,
            Padding = new Thickness(0),
        };
        var diffHost = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        diffScroll.Content = diffHost;
        Grid.SetRow(diffScroll, 1);
        right.Children.Add(diffScroll);

        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var mono = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
        var addBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
        var delBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x53, 0x4F));
        var addBg = new SolidColorBrush(Color.FromArgb(0x22, 0x2E, 0xA0, 0x43));
        var delBg = new SolidColorBrush(Color.FromArgb(0x22, 0xD9, 0x53, 0x4F));
        addBrush.Freeze(); delBrush.Freeze(); addBg.Freeze(); delBg.Freeze();

        var expandAll = false;
        var currentLines = new List<DiffLine>();

        TextBlock MakeLine(DiffLine l)
        {
            var lineText = new TextBlock
            {
                FontFamily = mono,
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                Padding = new Thickness(6, 0, 6, 0),
            };
            var prefix = l.Kind == DiffKind.Add ? "+ " : (l.Kind == DiffKind.Remove ? "− " : "  ");
            lineText.Inlines.Add(new Run(prefix)
            {
                Foreground = l.Kind == DiffKind.Add ? addBrush : (l.Kind == DiffKind.Remove ? delBrush : mutedBrush),
            });
            var no = l.Kind == DiffKind.Remove ? l.OldNo : l.NewNo;
            lineText.Inlines.Add(new Run(no.ToString().PadLeft(4) + " ")
            {
                Foreground = mutedBrush,
                FontSize = 11,
            });
            lineText.Inlines.Add(new Run(l.Text)
            {
                Foreground = l.Kind == DiffKind.Add ? addBrush : (l.Kind == DiffKind.Remove ? delBrush : fgBrush),
            });
            if (l.Kind == DiffKind.Add) lineText.Background = addBg;
            else if (l.Kind == DiffKind.Remove) lineText.Background = delBg;
            return lineText;
        }

        // 折叠条：点一下就地展开这一段（不重算 diff）
        TextBlock MakeFold(int count, List<DiffLine> hidden)
        {
            var fold = new TextBlock
            {
                Text = "⋯  折叠 " + count + " 行相同内容（点击展开）",
                FontFamily = mono,
                FontSize = 11.5,
                Foreground = mutedBrush,
                Background = subBrush,
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
            };
            fold.MouseLeftButtonUp += (_, _) =>
            {
                var at = diffHost.Children.IndexOf(fold);
                if (at < 0) return;
                diffHost.Children.RemoveAt(at);
                foreach (var l in hidden)
                    diffHost.Children.Insert(at++, MakeLine(l));
            };
            return fold;
        }

        void RenderDiff(RecoveryEntry? e)
        {
            diffHost.Children.Clear();
            currentLines.Clear();
            if (e == null) return;

            var disk = "";
            var hasFile = !string.IsNullOrEmpty(e.FilePath) && File.Exists(e.FilePath!);
            if (hasFile)
            {
                try { disk = File.ReadAllText(e.FilePath!, Encoding.UTF8); }
                catch { hasFile = false; }
            }

            diffTitle.Text = hasFile ? Path.GetFileName(e.FilePath!) : "（尚未保存为文件）";

            var lines = LineDiff.Compute(disk, e.Content);
            // 末尾那个空行是换行符造成的，别让它占一行
            if (lines.Count > 1 && lines[^1].Kind == DiffKind.Same && lines[^1].Text.Length == 0)
                lines.RemoveAt(lines.Count - 1);

            var sum = LineDiff.Summary(lines);
            diffSummary.Text = "+" + sum.Added + " 行   −" + sum.Removed + " 行";
            diffSummary.Foreground = sum.Added == 0 && sum.Removed == 0 ? mutedBrush : fgBrush;

            currentLines = lines;

            // 改动多的时候按「上下文 3 行」折起来，只留真正变动的地方
            var hunks = expandAll
                ? new List<LineDiff.Hunk> { new(false, 0, lines) }
                : LineDiff.BuildHunks(lines, 3);

            const int MaxRender = 1200;
            var shown = 0;
            foreach (var h in hunks)
            {
                if (shown >= MaxRender)
                {
                    diffHost.Children.Add(new TextBlock
                    {
                        Text = "…… 还有 " + (lines.Count - shown) + " 行未展开（恢复之后在编辑器里看）",
                        Foreground = mutedBrush,
                        FontSize = 11.5,
                        FontFamily = mono,
                        Margin = new Thickness(10, 4, 0, 0),
                    });
                    break;
                }
                if (h.IsFold)
                {
                    diffHost.Children.Add(MakeFold(h.FoldCount, h.Lines));
                    shown += h.FoldCount;
                    continue;
                }
                foreach (var l in h.Lines)
                {
                    diffHost.Children.Add(MakeLine(l));
                    shown++;
                }
            }
        }

        RecoveryEntry? CurrentEntry() =>
            list.SelectedIndex >= 0 && list.SelectedIndex < ordered.Count ? ordered[list.SelectedIndex] : null;

        list.SelectionChanged += (_, _) => RenderDiff(CurrentEntry());
        foldToggle.Click += (_, _) =>
        {
            expandAll = !expandAll;
            foldToggle.Content = expandAll ? "折叠相同行" : "全部展开";
            RenderDiff(CurrentEntry());
        };
        if (ordered.Count > 0) list.SelectedIndex = 0;

        // ---- 底栏 ----
        var footer = new Grid { Margin = new Thickness(14, 0, 14, 12) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(new TextBlock
        {
            Text = "恢复 = 作为「未保存」标签打开，不动磁盘文件；丢弃 = 清空这些快照。",
            Foreground = mutedBrush,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var tabStyle = (Style)FindResource("SideTab");
        var discard = new Button
        {
            Content = "丢弃",
            Width = 76,
            Height = 28,
            IsCancel = true,
            Margin = new Thickness(8, 0, 0, 0),
            Style = tabStyle,
        };
        var restore = new Button
        {
            Content = "恢复",
            Width = 76,
            Height = 28,
            IsDefault = true,
            Margin = new Thickness(8, 0, 0, 0),
            Style = tabStyle,
            Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold,
        };
        btns.Children.Add(discard);
        btns.Children.Add(restore);
        Grid.SetColumn(btns, 1);
        footer.Children.Add(btns);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        };

        var restoreIt = false;
        closeBtn.Click += (_, _) => win.Close();
        discard.Click += (_, _) => win.Close();
        restore.Click += (_, _) => { restoreIt = true; win.Close(); };
        win.ShowDialog();
        return restoreIt;
    }


    private void RestoreWindow()
    {
        if (_settings.WindowWidth > 400) Width = _settings.WindowWidth;
        if (_settings.WindowHeight > 300) Height = _settings.WindowHeight;
        if (_settings.WindowLeft is double wl && _settings.WindowTop is double wt)
        {
            var vLeft = SystemParameters.VirtualScreenLeft;
            var vTop = SystemParameters.VirtualScreenTop;
            var vRight = vLeft + SystemParameters.VirtualScreenWidth;
            var vBottom = vTop + SystemParameters.VirtualScreenHeight;
            if (wl >= vLeft - 50 && wl < vRight - 200 &&
                wt >= vTop - 50 && wt < vBottom - 150)
            {
                Left = wl;
                Top = wt;
            }
        }
        if (_settings.WindowMaximized) WindowState = WindowState.Maximized;
        SideCol.Width = new GridLength(Math.Max(0, _settings.SidebarWidth));
    }

    /// <summary>
    /// 清掉别的实例留下的独立数据目录（多开时兜底用的 inst-*）。只删一天以前的，
    /// 免得把正在运行的实例的目录删掉。
    /// </summary>
    private static void CleanupInstanceData(string userData)
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(userData, "inst-*"))
            {
                try
                {
                    if (DateTime.Now - Directory.GetLastWriteTime(dir) < TimeSpan.FromDays(1)) continue;
                    Directory.Delete(dir, true);
                }
                catch { /* 还在用就跳过 */ }
            }
        }
        catch { /* 目录读不了不影响启动 */ }
    }

    private async Task InitWebAsync()
    {
        BootLog("InitWebAsync enter");
        try
        {
            var userData = AppPaths.WebView2;
            Directory.CreateDirectory(userData);
            CleanupInstanceData(userData);

            BootLog("CreateAsync start");
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            BootLog("CreateAsync done");
            try
            {
                await Web.EnsureCoreWebView2Async(env);
            }
            catch (Exception)
            {
                // 多开时共用的用户数据目录可能被另一个实例锁着，这里退到本进程独立目录重试一次，
                // 而不是直接弹"WebView2 初始化失败"让用户没法开第二个窗口
                var alt = Path.Combine(userData, "inst-" + Environment.ProcessId);
                Directory.CreateDirectory(alt);
                var env2 = await CoreWebView2Environment.CreateAsync(null, alt);
                await Web.EnsureCoreWebView2Async(env2);
            }

            BootLog("EnsureCoreWebView2 done");
            var core = Web.CoreWebView2!;
            var st = core.Settings;
            st.AreDefaultContextMenusEnabled = false;
            st.IsStatusBarEnabled = false;
            st.AreBrowserAcceleratorKeysEnabled = false;
            st.IsZoomControlEnabled = false;
            st.IsPasswordAutosaveEnabled = false;
            st.IsGeneralAutofillEnabled = false;
            // 必须允许 WebView2 自己接住拖放：编辑区整个被 WebView2 的 HWND 盖住（airspace），
            // WPF 的 DragOver/Drop 只在侧栏、工具栏那种非 WebView2 区域才会触发。
            Web.AllowExternalDrop = true;

            var vhost = Environment.GetEnvironmentVariable("MW_VHOST") ?? "mw.localhost";
            core.SetVirtualHostNameToFolderMapping(vhost, EditorDir, CoreWebView2HostResourceAccessKind.Allow);
            core.AddWebResourceRequestedFilter("mw-img://*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResourceRequested;
            core.WebMessageReceived += OnWebMessage;
            core.NavigationStarting += (_, _) => BootLog("NavigationStarting");
            core.DOMContentLoaded += (_, _) => BootLog("DOMContentLoaded(host)");
            core.NavigationCompleted += (_, _) =>
            {
                BootLog("NavigationCompleted");
                ApplyWebBackground();
                // 页面加载完把键盘焦点交给编辑器，新建/打开文档后不用先点一下
                Dispatcher.BeginInvoke(new Action(() => Web.Focus()));
                // 排查编辑器前端问题时用：MarkWrite.exe --devtools 打开 DevTools
                if (Environment.GetCommandLineArgs().Contains("--devtools"))
                {
                    try { core.OpenDevToolsWindow(); } catch { }
                }
            };

            ApplyWebBackground();
            BootLog("Navigate");
            core.Navigate($"https://{vhost}/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show("WebView2 初始化失败：\n" + ex.Message +
                            "\n\n请确认系统已安装 Microsoft Edge WebView2 Runtime。",
                "MarkWrite", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = e.Request.Uri;
        if (!uri.StartsWith("mw-img://", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var idx = uri.IndexOf("local/", StringComparison.OrdinalIgnoreCase);
            var raw = idx >= 0 ? uri[(idx + 6)..] : uri["mw-img://".Length..];
            var path = Uri.UnescapeDataString(raw.TrimEnd('/'));
            if (!File.Exists(path))
            {
                e.Response = Web.CoreWebView2!.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            // 只允许当前文档目录 / 笔记根 / data 目录里的图片：页面（也就是任何 .md 内容）
            // 不能靠 mw-img://local/<绝对路径> 去加载磁盘上任意位置的文件
            if (!IsImagePathAllowed(path))
            {
                MWLOG("IMG 拒绝 " + path);
                e.Response = Web.CoreWebView2!.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                return;
            }
            var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            e.Response = Web.CoreWebView2!.Environment.CreateWebResourceResponse(
                stream, 200, "OK", "Content-Type: " + MimeOf(path));
        }
        catch
        {
            try { e.Response = Web.CoreWebView2!.Environment.CreateWebResourceResponse(null, 500, "Error", ""); } catch { }
        }
    }

    /// <summary>页面能读的图片范围：当前文档目录、笔记根、data、以及文档目录的 ../media</summary>
    private bool IsImagePathAllowed(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); } catch { return false; }

        var roots = new List<string>();
        if (_current?.FilePath is string cur && Path.GetDirectoryName(cur) is string d) roots.Add(d);
        if (!string.IsNullOrEmpty(_folderRoot)) roots.Add(_folderRoot!);
        roots.Add(AppPaths.Root);
        if (_current?.FilePath is string cur2 && Path.GetDirectoryName(cur2) is string d2)
            roots.Add(Path.Combine(Path.GetDirectoryName(d2) ?? d2, "media"));

        foreach (var r in roots)
        {
            if (string.IsNullOrEmpty(r)) continue;
            string rf;
            try { rf = Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar, '/'); } catch { continue; }
            if (full.Equals(rf, StringComparison.OrdinalIgnoreCase)) return true;
            if (full.StartsWith(rf + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
            if (full.StartsWith(rf + '/', StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string MimeOf(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" => "image/jpeg",
            ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            ".ico" => "image/x-icon",
            _ => "application/octet-stream",
        };
    }

    internal static System.Diagnostics.Stopwatch Boot = System.Diagnostics.Stopwatch.StartNew();
    internal static void BootLog(string msg)
    {
        try
        {
            var proc = DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime;
            MWLOG($"[boot {Boot.ElapsedMilliseconds,5}ms | proc {proc.TotalMilliseconds,5:0}ms] {msg}");
        }
        catch { }
    }

    private static void MWLOG(string msg)
    {
        try
        {
            AppPaths.Log(msg);
        }
        catch { }
    }

    /* ===================== 与编辑器通信 ===================== */

    private void Send(object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        if (!_ready || Web.CoreWebView2 == null) { _pending.Add(json); return; }
        try { Web.CoreWebView2.PostWebMessageAsJson(json); }
        catch { _pending.Add(json); }
    }

    private void FlushPending()
    {
        if (Web.CoreWebView2 == null) return;
        foreach (var json in _pending)
        {
            try { Web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
        }
        _pending.Clear();
    }

    private void SendPrefs()
    {
        Send(new
        {
            cmd = "setPrefs",
            theme = _settings.Theme,
            fontSize = _settings.FontSize,
            pageWidth = _settings.PageWidth,
            bookFont = _settings.BookFont,
            codeFont = _settings.CodeFont
        });
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(e.WebMessageAsJson); }
        catch { return; }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl)) return;
            var type = typeEl.GetString() ?? "";

            switch (type)
            {
                case "renderDone":
                    BootLog("doc rendered (page ms=" + (root.TryGetProperty("ms", out var rms) ? rms.ToString() : "?") + ")");
                    break;

                case "ready":
                    BootLog("page ready");
                    _ready = true;
                    FlushPending();
                    SendPrefs();
                    RefreshWikiCandidates();
        RefreshImageCandidates();
                    // 启动文件可能已经在 SwitchToAsync 里加载过了，别重复发一次 load
                    if (_current != null && _editorTab == null) LoadTabIntoEditor(_current);
                    BootLog("ready handled / load pushed");
                    break;

                case "change":
                    HandleChange(root);
                    break;

                case "splitClose":
                    _splitMode = "off";
                    _splitOtherPath = null;
                    break;

                case "splitState":
                    if (root.TryGetProperty("mode", out var sm))
                    {
                        _splitMode = sm.GetString() ?? "off";
                        if (_splitMode == "off") _splitOtherPath = null;   // 页面点 ✕ 关掉后，宿主别还惦记着那篇
                    }
                    break;

                case "replaceDone": {
                    var n = 0;
                    try { n = root.GetProperty("count").GetInt32(); } catch { }
                    _replaceDone?.Invoke(n);
                    _replaceDone = null;
                    break;
                }

                case "forwardLinks":
                    // 页面只在插入/删除 wikilink 节点时发这条，平时不会打扰
                    if (root.TryGetProperty("loadSeq", out var flSeq) && flSeq.TryGetInt32(out var fs2) && fs2 != _loadSeq) break;
                    if (_editorTab == null || !ReferenceEquals(_editorTab, _current)) break;
                    if (root.TryGetProperty("links", out var flEl) && flEl.ValueKind == JsonValueKind.Array)
                    {
                        var next = new List<string>();
                        foreach (var it in flEl.EnumerateArray())
                        {
                            var t = it.GetString();
                            if (!string.IsNullOrWhiteSpace(t)) next.Add(t);
                        }
                        if (!next.SequenceEqual(_forwardLinks))
                        {
                            _forwardLinks = next;
                            if (LinkList.Visibility == Visibility.Visible) BuildLinkPanel();
                        }
                    }
                    break;

                case "stats":
                    if (root.TryGetProperty("stats", out var st)) UpdateStats(st);
                    break;

                case "outlineNow":
                    if (root.TryGetProperty("outline", out var ol0)) ParseOutline(ol0);
                    break;

                case "scroll":
                    if (_current != null && root.TryGetProperty("ratio", out var rt) && rt.TryGetDouble(out var ratio))
                        _current.ScrollRatio = ratio;
                    break;

                case "content":
                    // 只有"当前这一篇"的内容回复才作数：切换过程中旧文档的回复迟到，
                    // 一旦用它去覆盖标签内容，就会出现"新标签显示旧文件"的问题
                    if (root.TryGetProperty("loadSeq", out var cseq) && cseq.TryGetInt32(out var cseqv) && cseqv != _loadSeq) break;
                    if (root.TryGetProperty("md", out var cm)) _contentTcs?.TrySetResult(cm.GetString() ?? "");
                    break;

                case "exportHtml":
                    if (root.TryGetProperty("html", out var eh)) _exportTcs?.TrySetResult(eh.GetString() ?? "");
                    break;

                case "shortcut":
                    if (root.TryGetProperty("key", out var keyEl)) HandleShortcut(keyEl.GetString() ?? "");
                    break;

                case "openLink":
                    if (root.TryGetProperty("href", out var hrefEl)) OpenExternal(hrefEl.GetString() ?? "");
                    break;

                case "openWiki":
                    if (root.TryGetProperty("target", out var wt))
                    {
                        var at = root.TryGetProperty("anchor", out var ae) ? (ae.GetString() ?? "") : "";
                        _ = OpenWikiAsync(wt.GetString() ?? "", at);
                    }
                    break;

                case "wikiHover": {
                    // 鼠标停在 [[x]] / [[x#y]] 上：把目标的预览内容发回页面，页面自己浮出来
                    var hid = root.TryGetProperty("id", out var hidEl) && hidEl.TryGetInt32(out var hv) ? hv : 0;
                    var hTarget = root.TryGetProperty("target", out var htEl) ? (htEl.GetString() ?? "") : "";
                    var hAnchor = root.TryGetProperty("anchor", out var haEl) ? (haEl.GetString() ?? "") : "";
                    var hPath = ResolveWikiPath(hTarget);
                    if (string.IsNullOrEmpty(hPath))
                        Send(new { type = "wikiPreview", id = hid, missing = true, title = hTarget, body = "" });
                    else
                        Send(new
                        {
                            type = "wikiPreview",
                            id = hid,
                            missing = false,
                            title = Path.GetFileNameWithoutExtension(hPath),
                            anchor = hAnchor,
                            body = Services.WikiPreview.Body(hPath, hAnchor),
                        });
                    break;
                }

                case "pickImage":
                    _ = PickImageAsync();
                    break;

                case "dropFiles":
                    // 页面接住拖放后把真实文件对象交回来（File 对象在 JS 里没有路径）
                    try
                    {
                        var dropped = e.AdditionalObjects
                            ?.Select(o => (o as Microsoft.Web.WebView2.Core.CoreWebView2File)?.Path)
                            .Where(p2 => !string.IsNullOrEmpty(p2))
                            .ToList() ?? new List<string?>();
                        foreach (var dp in dropped)
                        {
                            if (dp == null) continue;
                            if (IsMarkdownish(dp))
                            {
                                // 拖放偶尔会来两次（drag + drop 都冒泡上来），同一个文件别开两遍标签
                                if (_lastDropPath == dp && (DateTime.Now - _lastDropAt).TotalMilliseconds < 800) continue;
                                _lastDropPath = dp;
                                _lastDropAt = DateTime.Now;
                                _ = OpenDroppedFileAsync(dp);
                            }
                            else if (IsImageish(dp)) _ = DropImageFileAsync(dp);
                        }
                        MWLOG("DROP " + string.Join(" | ", dropped));
                    }
                    catch (Exception ex) { MWLOG("DROP 失败 " + ex.Message); }
                    break;

                case "dropFilesUnsupported":
                    Toast("这个版本的 WebView2 不支持拖入文件，请用「插入图片…」或 Ctrl+V");
                    break;

                case "confirm": {
                    // 页面里发起的确认（比如删表格）：用宿主的主题化 AskDialog，回答按 seq 回传
                    var seq = root.GetProperty("seq").GetInt32();
                    var msg = root.TryGetProperty("message", out var msgEl) ? (msgEl.GetString() ?? "") : "";
                    var btns = new[] { "取消", "确定" };
                    if (root.TryGetProperty("buttons", out var btnEl) && btnEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        var list = btnEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray();
                        if (list.Length > 0) btns = list;
                    }
                    var def = root.TryGetProperty("defaultIndex", out var defEl) && defEl.TryGetInt32(out var di) ? di : 0;
                    var answer = AskDialog("请确认", msg, btns, Math.Clamp(def, 0, btns.Length - 1), 0);
                    Send(new { cmd = "confirmAnswer", seq, index = answer });
                    break;
                }

                case "outlineActive":
                    if (root.TryGetProperty("pos", out var oaEl) && oaEl.TryGetInt32(out var oaPos))
                        ApplyOutlineActive(oaPos.ToString());
                    break;

                case "splitRatio":
                    if (root.TryGetProperty("ratio", out var ratioEl) && ratioEl.TryGetDouble(out var splitRatio))
                    {
                        _settings.SplitRatio = Math.Clamp(splitRatio, 0.2, 0.8);
                        _settings.Save();
                    }
                    break;

                case "imagePaste":
                    _ = HandleImagePasteAsync(root);
                    break;

                case "mode":
                    if (root.TryGetProperty("mode", out var mEl) && _current != null)
                        _current.Mode = mEl.GetString() == "source" ? "source" : "wysiwyg";
                    UpdateModeButton();
                    break;
            }
        }
    }

    private void HandleChange(JsonElement root)
    {
        if (_editorTab == null) return;
        // 迟到的消息（旧文档发完还没处理完就切走了）直接丢掉
        if (root.TryGetProperty("loadSeq", out var seqEl) && seqEl.TryGetInt32(out var seq) && seq != _loadSeq) return;
        if (root.TryGetProperty("md", out var mdEl))
        {
            var md = mdEl.GetString() ?? "";
            if (md != _editorTab.Content)
            {
                _editorTab.Content = md;
                _editorTab.Dirty = true;
                UpdateChrome();
            }
        }
        if (root.TryGetProperty("stats", out var st)) UpdateStats(st);
        if (root.TryGetProperty("outline", out var ol)) ParseOutline(ol);
    }

    private void UpdateStats(JsonElement st)
    {
        try
        {
            StatWords.Text = "字数 " + st.GetProperty("words").GetInt32();
            StatLines.Text = "行 " + st.GetProperty("lines").GetInt32();
            StatChars.Text = "字符 " + st.GetProperty("chars").GetInt32();
        }
        catch { }
    }

    private void ParseOutline(JsonElement arr)
    {
        var list = new List<OutlineItem>();
        try
        {
            foreach (var e in arr.EnumerateArray())
            {
                list.Add(new OutlineItem
                {
                    Level = e.GetProperty("level").GetInt32(),
                    Text = e.GetProperty("text").GetString() ?? "",
                    Id = e.GetProperty("id").GetString() ?? ""
                });
            }
        }
        catch { }
        _outline = list;
        BuildOutlinePanel();
    }

    private void HandleShortcut(string key)
    {
        switch (key)
        {
            case "s": _ = SaveCurrentAsync(false); break;
            case "shift+s": _ = SaveCurrentAsync(true); break;
            case "o": ShowOpenDialog(); break;
            case "n": CreateNewTab(); break;
            case "w": _ = CloseTabAsync(_current); break;
            case "p": _ = ExportPdfAsync(); break;
            case "shift+f": ShowFolderSearch(); break;
            case "shift+t": ShowTodos(); break;
            case "f1": ShowShortcuts(); break;
            case "tabNext": CycleTab(1); break;
            case "tabPrev": CycleTab(-1); break;
        }
    }

    /// <summary>按顺序切换标签，首尾循环（Ctrl+Tab / Ctrl+Shift+Tab）</summary>
    private void CycleTab(int delta)
    {
        if (_tabs.Count < 2) return;
        var idx = _current == null ? -1 : _tabs.IndexOf(_current);
        if (idx < 0) idx = 0;
        var next = ((idx + delta) % _tabs.Count + _tabs.Count) % _tabs.Count;
        _ = SwitchToAsync(_tabs[next]);
    }

    private void OpenExternal(string href)
    {
        if (string.IsNullOrWhiteSpace(href)) return;
        try
        {
            var url = href.Trim();
            if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                return;
            }
            if (File.Exists(url))
            {
                var full = "file:///" + url.Replace("\\", "/");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true });
            }
        }
        catch { }
    }

    private string? _lastDropPath;
    private DateTime _lastDropAt;

    /// <summary>拖 .md 进来：开标签并把结果写进日志（偶发问题要靠日志定位）</summary>
    private async Task OpenDroppedFileAsync(string path)
    {
        try
        {
            await OpenPathAsync(path);
            MWLOG("DROP-OPEN " + path + " → 当前标签=" + (_current?.FilePath ?? "null") +
                  " 长度=" + (_current?.Content?.Length ?? -1));
        }
        catch (Exception ex)
        {
            MWLOG("DROP-OPEN 失败 " + path + " " + ex.Message);
            Toast("打开拖进来的文件失败：" + ex.Message);
        }
    }

    private async Task DropImageFileAsync(string path)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            var (rel, name) = await SaveImageAsync(bytes, Path.GetExtension(path), Path.GetFileName(path));
            var docDir = _current?.FilePath != null
                ? (Path.GetDirectoryName(_current.FilePath) ?? "") : (_folderRoot ?? "");
            Send(new { cmd = "insertImage", path = rel, docDir });
            Toast("已插入图片 " + name);
        }
        catch (Exception ex) { Toast("图片保存失败：" + ex.Message); }
    }

    /// <summary>把一张图片落到当前笔记的图片目录，返回 (相对路径, 文件名)。粘贴/拖拽/选文件共用。</summary>
    private async Task<(string Rel, string Name)> SaveImageAsync(byte[] bytes, string ext, string? suggestName = null)
    {
        var docDir = _current?.FilePath != null
            ? (Path.GetDirectoryName(_current.FilePath) ?? "")
            : (_folderRoot ?? "");
        var noteName = _current?.FilePath != null
            ? Path.GetFileNameWithoutExtension(_current.FilePath)
            : "未命名";
        var (imgDir, prefix) = ImageStore.Resolve(_current?.FilePath, docDir,
            _settings.ImageStoreMode, noteName);
        Directory.CreateDirectory(imgDir);

        if (string.IsNullOrEmpty(ext)) ext = ".png";
        if (!ext.StartsWith('.')) ext = "." + ext;
        ext = ext.ToLowerInvariant();

        // 拖进来的文件尽量保留原名，重名就加序号
        var stem = string.IsNullOrWhiteSpace(suggestName)
            ? "img_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
            : Path.GetFileNameWithoutExtension(suggestName);
        var name = stem + ext;
        var n = 2;
        while (File.Exists(Path.Combine(imgDir, name)))
            name = stem + "-" + (n++) + ext;

        await File.WriteAllBytesAsync(Path.Combine(imgDir, name), bytes);
        return (prefix + name, name);
    }

    private async Task HandleImagePasteAsync(JsonElement root)
    {
        try
        {
            var dataUrl = root.GetProperty("dataUrl").GetString() ?? "";
            var comma = dataUrl.IndexOf(',');
            if (comma < 0) return;

            // data:image/png;base64,...  → 用真实类型决定扩展名（以前一律存成 .png，粘 jpeg 名字是假的）
            var head = dataUrl[..comma];
            var ext = ".png";
            if (head.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var type = head[11..];
                var semi = type.IndexOf(';');
                if (semi > 0) type = type[..semi];
                ext = type.ToLowerInvariant() switch
                {
                    "jpeg" or "jpg" => ".jpg",
                    "gif" => ".gif",
                    "webp" => ".webp",
                    "bmp" => ".bmp",
                    "svg+xml" => ".svg",
                    _ => ".png",
                };
            }

            var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            // 拖进来的文件带原名（重名由 SaveImageAsync 加 -2/-3）；截图粘贴没名字就用时间戳
            var suggest = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            var (rel, name) = await SaveImageAsync(bytes, ext, suggest);
            Send(new { cmd = "insertImage", path = rel, docDir = _current?.FilePath != null
                ? (Path.GetDirectoryName(_current.FilePath) ?? "") : (_folderRoot ?? "") });
            Toast("已插入图片 " + name);
        }
        catch (Exception ex)
        {
            Toast("图片保存失败：" + ex.Message);
        }
    }

    /// <summary>右键菜单"插入 → 图像"：选图 → 复制到文档旁边的 assets/ → 回插相对路径</summary>
    private async Task PickImageAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "插入图片",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        var docDir = _current?.FilePath != null
            ? (Path.GetDirectoryName(_current.FilePath) ?? "")
            : (_folderRoot ?? "");
        var noteName = _current?.FilePath != null
            ? Path.GetFileNameWithoutExtension(_current.FilePath)
            : "未命名";
        var (imgDir, prefix) = ImageStore.Resolve(_current?.FilePath, docDir,
            _settings.ImageStoreMode, noteName);
        Directory.CreateDirectory(imgDir);

        foreach (var f in dlg.FileNames)
        {
            try
            {
                var name = "img_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + Path.GetExtension(f);
                File.Copy(f, Path.Combine(imgDir, name), true);
                Send(new { cmd = "insertImage", path = prefix + name, docDir = docDir });
                await Task.Delay(150);
            }
            catch (Exception ex)
            {
                Toast("插入图片失败：" + ex.Message);
            }
        }
    }

    /* ===================== 拖文件进来打开 ===================== */

    private static bool IsMarkdownish(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".md" or ".markdown" or ".mdown" or ".txt";
    }

    private static bool IsImageish(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg";
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        var ok = paths.Any(p => Directory.Exists(p) || (File.Exists(p) && (IsMarkdownish(p) || IsImageish(p))));
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        // 拖一个文件夹 = 打开这个文件夹（侧栏切到「文件」）
        var dir = paths.FirstOrDefault(Directory.Exists);
        if (dir != null)
        {
            LoadFolder(dir);
            ShowSideMode("files");
            ApplySidebarVisibility(true);
            _settings.Save();
            var first = Directory.EnumerateFiles(dir, "*.md", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (first != null) await OpenPathAsync(first);
            return;
        }

        // 图片：复制到当前笔记的图片目录，再按图片语法插到光标处
        foreach (var f in paths.Where(p => File.Exists(p) && IsImageish(p)))
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(f);
                var (rel, name) = await SaveImageAsync(bytes, Path.GetExtension(f), Path.GetFileName(f));
                var docDir = _current?.FilePath != null
                    ? (Path.GetDirectoryName(_current.FilePath) ?? "") : (_folderRoot ?? "");
                Send(new { cmd = "insertImage", path = rel, docDir });
                Toast("已插入图片 " + name);
            }
            catch (Exception ex) { Toast("图片保存失败：" + ex.Message); }
        }

        foreach (var f in paths.Where(p => File.Exists(p) && IsMarkdownish(p)))
            await OpenPathAsync(f);
        if (paths.Any(p => File.Exists(p) && !IsMarkdownish(p) && !IsImageish(p)))
            Toast("只支持拖入 .md / .markdown / .txt、图片或文件夹");
    }

    /* ===================== 双链（[[笔记]]）与反向链接 ===================== */

    /// <summary>
    /// 把当前目录里的笔记名发给页面，供 [[ 自动补全用。
    /// 扫描放后台：笔记库上千篇时同步 EnumerateFiles 会把 UI 卡住。
    /// </summary>
    private async void RefreshWikiCandidates()
    {
        if (!_ready) return;
        var root = _folderRoot ?? (_current?.FilePath is string p ? Path.GetDirectoryName(p) : null);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            Send(new { cmd = "wikiCandidates", items = Array.Empty<object>() });
            return;
        }
        List<object> items;
        try { items = await Task.Run(() => ScanNoteNames(root)); }
        catch (Exception ex) { MWLOG("WIKI 扫描失败: " + ex.Message); return; }
        Send(new { cmd = "wikiCandidates", items });
    }

    /// <summary>
    /// 把当前笔记能用到的图片发给页面，供 ![ 补全用：
    /// 笔记目录本身、assets/（递归两层）、&lt;笔记名&gt;.assets/。路径都是相对笔记目录的，
    /// 和 ImageStore 写进 markdown 的形态一致，补全插进去就能直接渲染。
    /// </summary>
    private async void RefreshImageCandidates()
    {
        if (!_ready) return;
        var docPath = _current?.FilePath;
        var root = docPath != null ? Path.GetDirectoryName(docPath) : _folderRoot;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            Send(new { cmd = "imageCandidates", items = Array.Empty<object>() });
            return;
        }
        var noteName = docPath != null ? Path.GetFileNameWithoutExtension(docPath) : null;
        List<object> items;
        try { items = await Task.Run(() => ScanImagePaths(root!, noteName)); }
        catch (Exception ex) { MWLOG("IMG 扫描失败: " + ex.Message); return; }
        Send(new { cmd = "imageCandidates", items });
    }

    private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg" };

    private static List<object> ScanImagePaths(string root, string? noteName)
    {
        var found = new List<(string Rel, string Name, string Size, string Url)>();
        var dirs = new List<string> { root };
        var shared = Path.Combine(root, "assets");
        if (Directory.Exists(shared)) dirs.Add(shared);
        if (!string.IsNullOrEmpty(noteName))
        {
            var own = Path.Combine(root, noteName + ".assets");
            if (Directory.Exists(own)) dirs.Add(own);
        }

        foreach (var dir in dirs)
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly); }
            catch { continue; }
            foreach (var f in files)
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (Array.IndexOf(ImageExts, ext) < 0) continue;
                long size = 0;
                try { size = new FileInfo(f).Length; } catch { }
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                var human = size >= 1024 * 1024
                    ? (size / 1048576.0).ToString("0.0") + " MB"
                    : Math.Max(1, size / 1024) + " KB";
                found.Add((rel, Path.GetFileName(f), human,
                    "mw-img://local/" + Uri.EscapeDataString(Path.GetFullPath(f))));
            }
        }

        found.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        return found.Select(x => (object)new { rel = x.Rel, name = x.Name, size = x.Size, url = x.Url }).ToList();
    }

    private static List<object> ScanNoteNames(string root)
    {
        var items = new List<object>();
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            };
            foreach (var f in Directory.EnumerateFiles(root, "*.*", opts))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".md" && ext != ".markdown" && ext != ".mdown") continue;
                var rel = Path.GetRelativePath(root, f);
                if (rel.StartsWith("assets" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                if (rel.StartsWith(HistoryStore.DirName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                var dir = Path.GetDirectoryName(rel);
                items.Add(new
                {
                    name = Path.GetFileNameWithoutExtension(f),
                    dir = string.IsNullOrEmpty(dir) ? "" : dir.Replace('\\', '/'),
                });
                if (items.Count >= 2000) break;
            }
        }
        catch { }
        return items;
    }

    private List<(string Path, string Title, int Line)> _backlinks = new();

    /// <summary>当前目录（或打开的文件夹）里，所有指向 name 的 [[name]] / [[name|别名]] / [[name#标题]]</summary>
    private static List<(string Path, string Title, int Line)> ScanBacklinks(string dir, string name)
        => WikiIndex.FindBacklinks(dir, name);

    /* ===================== 链接面板：正向 + 反向 ===================== */

    private void SideLinks_Click(object sender, RoutedEventArgs e) { ShowSideMode("links"); _settings.Save(); }

    private List<string> _forwardLinks = new();

    /// <summary>重新算当前文档的正向链接，并后台扫目录里的反向链接</summary>
    private async void RefreshLinks(DocTab tab)
    {
        _forwardLinks = ScanForwardLinks(tab.Content);
        _backlinks = new List<(string Path, string Title, int Line)>();
        BuildLinkPanel();
        if (tab.FilePath == null) return;

        var dir = Path.GetDirectoryName(tab.FilePath) ?? _folderRoot ?? "";
        var name = Path.GetFileNameWithoutExtension(tab.FilePath);
        var self = tab.FilePath;
        var list = await Task.Run(() => ScanBacklinks(dir, name)
            .Where(x => !string.Equals(Path.GetFullPath(x.Path), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase))
            .ToList());
        if (!ReferenceEquals(_current, tab)) return;
        _backlinks = list;
        BuildLinkPanel();
    }

    private void BuildLinkPanel()
    {
        LinkList.Items.Clear();

        LinkList.Items.Add(SectionHeader("正向链接 (" + _forwardLinks.Count + ")"));
        if (_forwardLinks.Count == 0)
        {
            LinkList.Items.Add(MutedLine("（这篇没有指向别的笔记）"));
        }
        else
        {
            foreach (var target in _forwardLinks)
            {
                var exists = ResolveWikiPath(target) != "";
                var t = target;
                LinkList.Items.Add(LinkRow(
                    text: t + (exists ? "" : "   ＋ 新建"),
                    tooltip: exists ? t : "还没有这篇，点一下就在当前目录建一个同名 .md 并打开",
                    onClick: () => { if (exists) _ = OpenWikiAsync(t, ""); else _ = CreateWikiNoteAsync(t); },
                    muted: !exists));
            }
        }

        LinkList.Items.Add(SectionHeader("反向链接 (" + _backlinks.Count + ")"));
        if (_backlinks.Count == 0)
        {
            LinkList.Items.Add(MutedLine("（没有别的笔记链接到这篇）"));
            return;
        }
        foreach (var item in _backlinks)
        {
            var path = item.Path;
            LinkList.Items.Add(LinkRow(
                text: item.Title + "  ·  第 " + item.Line + " 行",
                tooltip: path,
                onClick: () => _ = OpenPathAsync(path),
                muted: false));
        }
    }

    private TextBlock SectionHeader(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)FindResource("FgMuted"),
        Margin = new Thickness(6, 14, 6, 4)
    };

    private TextBlock MutedLine(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = (Brush)FindResource("FgMuted"),
        Margin = new Thickness(8, 2, 8, 6)
    };

    private Button LinkRow(string text, string tooltip, Action onClick, bool muted)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Foreground = (Brush)FindResource(muted ? "FgMuted" : "Fg"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        var btn = new Button
        {
            Content = tb,
            Style = (Style)FindResource("LinkRowBtn"),
            Margin = new Thickness(0, 0, 0, 1),
            ToolTip = tooltip,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    /// <summary>把 [[目标]] 解析成实际文件路径（找不到返回空串）</summary>
    private string ResolveWikiPath(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return "";
        var bases = new List<string>();
        if (_current?.FilePath != null)
        {
            var d = Path.GetDirectoryName(_current.FilePath);
            if (!string.IsNullOrEmpty(d)) bases.Add(d);
        }
        if (!string.IsNullOrEmpty(_folderRoot)) bases.Add(_folderRoot);
        foreach (var b in bases)
        {
            foreach (var n in new[] { target + ".md", target + ".markdown", target })
            {
                try
                {
                    var p = Path.GetFullPath(Path.Combine(b, n));
                    // 只认 base 目录里面的文件：[[../../../secret]] 这类不该被解析出去
                    if (!IsInsideDir(p, b)) continue;
                    if (File.Exists(p)) return p;
                }
                catch { /* 路径非法 */ }
            }
        }
        var want = Path.GetFileNameWithoutExtension(target);
        foreach (var b in bases)
        {
            try
            {
                if (!Directory.Exists(b)) continue;
                var hit = Directory.EnumerateFiles(b, "*.md", SearchOption.AllDirectories)
                    .FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), want, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            catch { /* 忽略 */ }
        }
        return "";
    }

    /// <summary>点 [[目标]]：在当前文件所在目录、再在打开的文件夹里找同名 .md 打开</summary>
    private async Task OpenWikiAsync(string target, string anchor)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            Toast("链接目标为空");
            return;
        }
        var found = ResolveWikiPath(target);

        if (found.Length == 0)
        {
            Toast("找不到 [[ " + target + " ]] 对应的文件");
            return;
        }

        await OpenPathAsync(found);
        if (!string.IsNullOrWhiteSpace(anchor))
        {
            // 等页面把文档装好再跳标题
            await Task.Delay(250);
            Send(new { cmd = "gotoBlock", id = anchor });
        }
    }

    /// <summary>
    /// 正向链接里「未创建」的条目：在侧栏根目录（没有就用当前文件所在目录）建一个同名 .md 并打开。
    /// 只给侧栏那行「＋ 新建」用 —— 正文里点一个没建过的 [[链接]] 不应该悄悄建文件。
    /// </summary>
    private async Task CreateWikiNoteAsync(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        var root = !string.IsNullOrEmpty(_folderRoot)
            ? _folderRoot!
            : (_current?.FilePath is string cur ? Path.GetDirectoryName(cur) : null);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            Toast("没有可用的目录，无法新建 [[ " + target + " ]]");
            return;
        }

        var name = Path.GetFileNameWithoutExtension(target);
        foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
        if (string.IsNullOrWhiteSpace(name)) { Toast("链接目标不能当文件名"); return; }

        var path = Path.GetFullPath(Path.Combine(root, name + ".md"));
        try
        {
            if (!File.Exists(path))
                await File.WriteAllTextAsync(path, "# " + name + "\n", new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Toast("新建失败：" + ex.Message);
            return;
        }

        await OpenPathAsync(path);
        // 新文件不在原来的树里：重建一次再选中，否则侧栏看不到它
        if (_folderRoot != null) { LoadFolder(_folderRoot); SyncSidebarToFile(path); }
        Toast("已新建 " + name + ".md");
    }

    /// <summary>path 是否在 dir 之内（按目录分隔符判断，避免 C:\a 匹配到 C:\ab）</summary>
    private static bool IsInsideDir(string path, string dir)
    {
        try
        {
            var p = Path.GetFullPath(path);
            var d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, '/');
            return p.Equals(d, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(d + '/', StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>当前文档里所有 [[...]] 目标（正向链接），给宿主做统计用</summary>
    private static List<string> ScanForwardLinks(string md)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(md)) return list;
        var i = 0;
        while (true)
        {
            var a = md.IndexOf("[[", i, StringComparison.Ordinal);
            if (a < 0) break;
            var b = md.IndexOf("]]", a + 2, StringComparison.Ordinal);
            if (b < 0) break;
            var body = md.Substring(a + 2, b - a - 2);
            var bar = body.IndexOf('|');
            if (bar >= 0) body = body.Substring(0, bar);
            var hash = body.IndexOf('#');
            if (hash >= 0) body = body.Substring(0, hash);
            body = body.Trim();
            if (body.Length > 0 && !list.Contains(body)) list.Add(body);
            i = b + 2;
        }
        return list;
    }

    /* ===================== 标签 ===================== */

    private void CreateNewTab()
    {
        // 设了默认模板就按模板建（模板里的 {{title}}/{{date}} 会替换掉）
        if (!string.IsNullOrWhiteSpace(_settings.DefaultTemplate))
        {
            NewNoteFromTemplate(_settings.DefaultTemplate);
            return;
        }
        var tab = new DocTab { Root = _folderRoot };
        _tabs.Add(tab);
        _ = SwitchToAsync(tab);
    }

    private void NewTab_Click(object sender, RoutedEventArgs e) => CreateNewTab();

    private readonly SemaphoreSlim _switchLock = new(1, 1);

    private async Task SwitchToAsync(DocTab? tab)
    {
        if (tab == null) return;
        var seq = ++_switchSeq;
        await _switchLock.WaitAsync();
        try
        {
            // 排队期间又有人切了别的标签：这次就不做了，免得把界面拉回旧文件
            if (seq != _switchSeq) return;

            var saveTarget = _editorTab;
            if (saveTarget != null && saveTarget != tab)
            {
                var md = await GetContentAsync();
                // 等内容的这段时间里可能又切了别的标签；那就让新的那次去存
                if (seq != _switchSeq) return;
                saveTarget.Content = md;
                MWLOG("SAVE tab=" + saveTarget.SafeName + " len=" + md.Length);
            }

            // 取旧内容可能等了最多 800ms，期间可能又点了别的文件
            if (seq != _switchSeq) return;

            _current = tab;
            RebuildTabStrip();
            UpdateChrome();
            ShowWelcome(false);
            LoadTabIntoEditor(tab);
            ApplyTabRoot(tab);
        }
        finally
        {
            _switchLock.Release();
        }
    }

    /// <summary>恢复上次打开的标签（文件已经不存在的就不恢复）</summary>
    private async Task RestoreSessionAsync()
    {
        List<string> files;
        try { files = (_settings.LastOpenFiles ?? new List<string>()).Where(File.Exists).Take(20).ToList(); }
        catch { return; }
        if (files.Count == 0) return;

        foreach (var f in files)
        {
            try { await OpenPathAsync(f); } catch (Exception ex) { MWLOG("RESTORE 打开失败 " + f + " " + ex.Message); }
        }
        if (_tabs.Count == 0) return;
        var idx = Math.Clamp(_settings.LastActiveIndex, 0, _tabs.Count - 1);
        if (idx > 0) await SwitchToAsync(_tabs[idx]);
    }

    private async Task OpenStartupFileAsync(string path)
    {
        var seq = _switchSeq;
        await OpenPathAsync(path, seq);
    }

    private void LoadTabIntoEditor(DocTab tab)
    {
        var dir = tab.FilePath != null
            ? (Path.GetDirectoryName(tab.FilePath) ?? "")
            : (_folderRoot ?? "");

        _editorTab = tab;
        _loadSeq++;
        MWLOG("LOAD seq=" + _loadSeq + " tab=" + tab.SafeName + " path=" + (tab.FilePath ?? "(new)") + " len=" + (tab.Content == null ? -1 : tab.Content.Length));
        Send(new
        {
            cmd = "load",
            loadSeq = _loadSeq,
            md = tab.Content,
            docDir = dir,
            mode = tab.Mode,
            scrollRatio = tab.ScrollRatio,
            focus = true
        });
        UpdateModeButton();
        // 换文档就刷新 [[ 补全的候选（根目录可能跟着变）
        RefreshWikiCandidates();
        RefreshImageCandidates();
        Dispatcher.BeginInvoke(new Action(() => Web.Focus()));
        RefreshLinks(tab);
        ReapplySplit();   // 分屏开着的话，把右侧内容跟当前标签对齐
    }

    private async Task<string> GetContentAsync()
    {
        if (!_ready || Web.CoreWebView2 == null) return _editorTab?.Content ?? _current?.Content ?? "";
        _contentTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(new { cmd = "getContent" });
        var tcs = _contentTcs;
        var done = await Task.WhenAny(tcs.Task, Task.Delay(800));
        if (done == tcs.Task) return tcs.Task.Result;
        return _editorTab?.Content ?? _current?.Content ?? "";
    }

    private async Task<bool> SaveCurrentAsync(bool saveAs)
    {
        if (_current == null) return false;
        return await SaveTabAsync(_current, saveAs);
    }

    private async Task<bool> SaveTabAsync(DocTab tab, bool saveAs)
    {
        if (tab == _editorTab) tab.Content = await GetContentAsync();

        if (saveAs || string.IsNullOrEmpty(tab.FilePath))
        {
            var dlg = new SaveFileDialog
            {
                Filter = "Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*",
                FileName = tab.FilePath != null ? Path.GetFileName(tab.FilePath) : "未命名.md",
                DefaultExt = ".md"
            };
            if (dlg.ShowDialog() != true) return false;
            tab.FilePath = dlg.FileName;
        }

        // 保存前先看磁盘有没有被别人（另一个编辑器、脚本、同步盘）改过
        if (File.Exists(tab.FilePath) && HasDiskConflict(tab) && !saveAs)
        {
            var pick = AskDialog("文件已被外部修改",
                "这个文件在磁盘上已经被别的地方修改过了：" + Environment.NewLine + tab.FilePath + Environment.NewLine + Environment.NewLine +
                "可能是另一个编辑器（Typora / VS Code / 记事本）、另一个 MarkWrite 窗口，或者同步工具改的。" + Environment.NewLine + Environment.NewLine +
                "覆盖会用编辑器里的内容替换磁盘版本；取消的话，建议先「另存为」保住你这份。",
                new[] { "取消", "覆盖磁盘" }, defaultIndex: 1, cancelIndex: 0);
            if (pick != 1) { Toast("已取消保存：文件在别处被改过"); return false; }
        }

        // 覆盖之前先把磁盘上的旧内容存一份历史（内容没变就不存）
        if (!saveAs)
        {
            try
            {
                var old = await File.ReadAllTextAsync(tab.FilePath!, Encoding.UTF8);
                if (old != tab.Content) HistoryStore.SaveSnapshot(tab.FilePath!, old, _settings.HistoryKeep);
            }
            catch { }
        }

        try
        {
            await File.WriteAllTextAsync(tab.FilePath!, tab.Content, new UTF8Encoding(false));
            try
            {
                var fi2 = new FileInfo(tab.FilePath!);
                tab.DiskMtime = fi2.LastWriteTimeUtc;
                tab.DiskSize = fi2.Length;
            }
            catch { }
            tab.Dirty = false;
            _historyPreview = false;
            // 已经落盘，快照没用了
            _recovery.Remove(tab.Id);
            _snapshotted.Remove(tab.Id);
            _settings.PushRecent(tab.FilePath!);
            _settings.Save();
            RebuildTabStrip();
            UpdateChrome();
            Toast("已保存 " + tab.SafeName);
            return true;
        }
        catch (Exception ex)
        {
            InfoDialog("保存失败", "没能写入文件：" + Environment.NewLine + ex.Message + Environment.NewLine + Environment.NewLine +
                       "可以试试「另存为」到别的位置。");
            return false;
        }
    }

    /* ===================== 打开文件的大小 / 类型闸门 ===================== */

    // 实测（见提交说明）：编辑器性能随文档线性变差 ——
    //   1 MB → 打开 2.9s，单次输入 15ms，每次同步序列化 86ms
    //   5 MB → 打开 11.5s，单次输入 77ms，序列化 387ms（已经明显卡）
    //   10 MB → 打开 21s，单次输入 503ms（不可用）
    // 所以：>10MB 直接拒绝，2~10MB 先问一句，二进制文件一律拒绝。
    private const long RejectOverBytes = 10L * 1024 * 1024;
    private const long WarnOverBytes = 2L * 1024 * 1024;

    /// <summary>能不能打开这个文件（大小 / 二进制）；interactive=false 时不弹框，只返回原因</summary>
    private bool TryAcceptFile(string path, bool interactive, out string reason)
    {
        reason = "";
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { reason = "文件不存在"; return false; }

            if (fi.Length > RejectOverBytes)
            {
                reason = $"文件太大（{FormatSize(fi.Length)}）。这里只放笔记类文本，" +
                         "超过 10 MB 打开会很慢甚至假死，建议用别的工具打开。";
                if (interactive) Toast("文件太大，没有打开：" + FormatSize(fi.Length));
                return false;
            }

            // 二进制检测：前 8 KB 里出现 NUL 基本就不是文本
            using (var fs = File.OpenRead(path))
            {
                var buf = new byte[8192];
                var n = fs.Read(buf, 0, buf.Length);
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] == 0)
                    {
                        reason = "看起来是二进制文件（不是 Markdown / 文本），不打开。";
                        if (interactive) Toast("这是二进制文件，没有打开");
                        return false;
                    }
                }
            }

            if (fi.Length > WarnOverBytes && interactive)
            {
                var pick = AskDialog("文件比较大",
                    "这个文件有 " + FormatSize(fi.Length) + "，打开和输入都会变慢（内部是全量渲染 + 全量序列化）。" + Environment.NewLine + Environment.NewLine +
                    "建议拆成多个小文件（比如按章节）；坚持打开的话可能要等几秒。",
                    new[] { "取消", "继续打开" }, defaultIndex: 0, cancelIndex: 0);
                if (pick != 1) { reason = "用户取消"; return false; }
            }
            return true;
        }
        catch (Exception ex)
        {
            reason = "读取失败：" + ex.Message;
            return false;
        }
    }

    private static string FormatSize(long bytes)
        => bytes >= 1024 * 1024 ? (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB"
         : bytes >= 1024 ? (bytes / 1024.0).ToString("0") + " KB"
         : bytes + " B";

    /// <summary>
    /// 磁盘上的文件是不是在我们读取/保存之后又被改过（mtime 或大小变了）。
    /// 只用于「保存前提醒」，不做自动合并 —— 文本合并交给用户决定。
    /// </summary>
    private static bool HasDiskConflict(DocTab tab)
    {
        if (string.IsNullOrEmpty(tab.FilePath) || tab.DiskMtime == null) return false;
        try
        {
            var fi = new FileInfo(tab.FilePath);
            if (!fi.Exists) return true;
            return fi.LastWriteTimeUtc != tab.DiskMtime.Value || fi.Length != tab.DiskSize;
        }
        catch { return false; }
    }

    /// <summary>从磁盘重新载入当前文档（丢弃编辑器里的改动）</summary>
    /// <summary>用系统默认程序（另一个编辑器）打开当前文件 —— 方便对照/大文件</summary>
    private void OpenExternally()
    {
        var path = _current?.FilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) { Toast("没有可打开的文件"); return; }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { Toast("打开失败：" + ex.Message); }
    }

    private async Task ReloadCurrentAsync()
    {
        var tab = _current;
        if (tab?.FilePath == null) { Toast("这个标签还没有对应文件"); return; }
        try
        {
            var text = await File.ReadAllTextAsync(tab.FilePath, Encoding.UTF8);
            var fi = new FileInfo(tab.FilePath);
            tab.Content = text;
            tab.DiskMtime = fi.Exists ? fi.LastWriteTimeUtc : null;
            tab.DiskSize = fi.Exists ? fi.Length : 0;
            tab.Dirty = false;
            if (ReferenceEquals(tab, _editorTab)) LoadTabIntoEditor(tab);
            RefreshLinks(tab);
            UpdateChrome();
            RebuildTabStrip();
            Toast("已从磁盘重新载入");
        }
        catch (Exception ex) { Toast("重新载入失败：" + ex.Message); }
    }

    private async Task OpenPathAsync(string path, int? startupSeq = null)
    {
        // startupSeq：启动时那次打开。如果在这期间用户已经自己打开了别的文件，就不抢界面。
        // （不能用 _switchSeq 比对：新建空白标签/欢迎页也会让它变，结果启动文件被悄悄丢掉）
        if (startupSeq.HasValue && _tabs.Any(t => t.FilePath != null)) return;
        try { path = Path.GetFullPath(path); } catch { /* 路径非法则保持原样 */ }
        // 大小 / 二进制闸门：启动那次不弹框（免得一开机就顶个对话框），只记一句话
        if (!TryAcceptFile(path, startupSeq == null, out var why))
        {
            MWLOG("OPEN 拒绝 " + path + " 原因=" + why);
            if (startupSeq == null) Toast(why);
            return;
        }
        var existing = _tabs.FirstOrDefault(t => t.FilePath != null &&
            string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { await SwitchToAsync(existing); return; }

        // 同一个文件在另一个 MarkWrite 里开着？抢不到锁就问一句（启动那次不打断）
        if (!FileLockStore.TryAcquire(path))
        {
            var who = FileLockStore.DescribeHolder(path);
            MWLOG("LOCK 被占用 " + path + " " + who);
            var pickLock = AskDialog("文件已在另一个窗口打开",
                "这个文件正被另一个 MarkWrite 窗口打开着：" + Environment.NewLine + Environment.NewLine + path +
                (who != null ? Environment.NewLine + "（对方 " + who + "）" : "") + Environment.NewLine + Environment.NewLine +
                "两个窗口同时改同一个文件，后保存的会把前一个覆盖掉。" + Environment.NewLine +
                "建议在那个窗口里关掉它，或者在这里只查看不改。",
                new[] { "取消", "仍然打开" }, defaultIndex: 0, cancelIndex: 0);
            if (pickLock != 1) return;
        }

        try
        {
            var content = await File.ReadAllTextAsync(path, Encoding.UTF8);
            if (startupSeq.HasValue && _switchSeq != startupSeq.Value) return;
            var fi = new FileInfo(path);
            var tab = new DocTab
            {
                FilePath = path,
                Content = content,
                DiskMtime = fi.Exists ? fi.LastWriteTimeUtc : null,
                DiskSize = fi.Exists ? fi.Length : 0,
                // 文件在当前侧栏根下就沿用这个根（保留用户展开的目录），否则用它自己的目录
                Root = !string.IsNullOrEmpty(_folderRoot) && IsUnder(path, _folderRoot!)
                    ? _folderRoot
                    : (Path.GetDirectoryName(path) ?? _folderRoot),
            };
            _tabs.Add(tab);
            await SwitchToAsync(tab);
            RefreshWikiCandidates();
        RefreshImageCandidates();
            _settings.PushRecent(path);
            _settings.Save();
        }
        catch (Exception ex)
        {
            InfoDialog("打开失败", ex.Message);
        }
    }

    private void ShowOpenDialog()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Markdown (*.md;*.markdown;*.mdown;*.txt)|*.md;*.markdown;*.mdown;*.txt|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;
        var files = dlg.FileNames;
        _ = Task.Run(async () =>
        {
            foreach (var f in files) await Dispatcher.InvokeAsync(async () => await OpenPathAsync(f)).Task.Unwrap();
        });
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e) => ShowOpenDialog();

    private async Task CloseTabAsync(DocTab? tab)
    {
        if (tab == null) return;
        if (tab.Dirty)
        {
            var pick = AskDialog("有未保存的修改",
                $"「{tab.SafeName}」还有没保存的改动。",
                new[] { "取消", "不保存", "保存" }, defaultIndex: 2, cancelIndex: 0);
            if (pick == 0) return;
            if (pick == 2 && !await SaveTabAsync(tab, false)) return;
        }

        var idx = _tabs.IndexOf(tab);
        var wasCurrent = tab == _current;
        if (!string.IsNullOrEmpty(tab.FilePath)) FileLockStore.Release(tab.FilePath!);
        _tabs.Remove(tab);
        _recovery.Remove(tab.Id);
        _snapshotted.Remove(tab.Id);

        if (!wasCurrent) return;

        _current = null;
        if (_tabs.Count == 0)
        {
            ShowWelcome(true);
            UpdateChrome();
            _outline = new List<OutlineItem>();
            BuildOutlinePanel();
            UpdateStatsZero();
        }
        else
        {
            await SwitchToAsync(_tabs[Math.Min(idx, _tabs.Count - 1)]);
        }
    }

    private async void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is DocTab t) await CloseTabAsync(t);
    }

    private void RebuildTabStrip()
    {
        TabPanel.Children.Clear();
        foreach (var t in _tabs)
        {
            var active = t == _current;
            var bd = new Border
            {
                CornerRadius = new CornerRadius(5, 5, 0, 0),
                Padding = new Thickness(10, 3, 5, 3),
                Margin = new Thickness(0, 0, 3, 0),
                Background = active ? (Brush)FindResource("AppBg") : Brushes.Transparent,
                BorderBrush = active ? (Brush)FindResource("Line") : Brushes.Transparent,
                BorderThickness = new Thickness(1, 1, 1, 0),
                Cursor = Cursors.Hand,
                Tag = t
            };

            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            // 绑 Title 而不是拷一份字符串：DocTab.Dirty 变化会触发 PropertyChanged，
            // 标签文字（含 ● 未保存标记）立刻更新，不用等用户切一次标签重建标签栏
            var titleText = new TextBlock
            {
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = active ? (Brush)FindResource("Fg") : (Brush)FindResource("FgMuted"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 190
            };
            titleText.SetBinding(TextBlock.TextProperty,
                new System.Windows.Data.Binding(nameof(DocTab.Title)) { Source = t });
            sp.Children.Add(titleText);

            var close = new Button
            {
                Content = "\u2715",
                FontSize = 10,
                Width = 18,
                Height = 16,
                Margin = new Thickness(6, 0, 0, 0),
                Style = (Style)FindResource("FlatBtn"),
                Tag = t
            };
            close.Click += CloseTab_Click;
            sp.Children.Add(close);

            bd.Child = sp;
            bd.MouseLeftButtonUp += (s, args) =>
            {
                if (s is Border b && b.Tag is DocTab dt && dt != _current) _ = SwitchToAsync(dt);
            };
            TabPanel.Children.Add(bd);
        }
    }

    /* ===================== 外观 ===================== */

    private void UpdateChrome()
    {
        if (_current == null)
        {
            TitleText.Text = "未命名";
            DirtyText.Text = "";
            return;
        }
        TitleText.Text = _current.SafeName;
        DirtyText.Text = _current.Dirty ? "\u25CF" : "";
    }

    private void UpdateStatsZero()
    {
        StatWords.Text = "字数 0";
        StatLines.Text = "行 0";
        StatChars.Text = "字符 0";
    }

    private void ApplyTheme(string theme, bool notifyEditor = true)
    {
        _settings.Theme = theme;
        var p = ThemePalette.Get(theme);
        SetBrush("AppBg", p.Bg);
        SetBrush("PanelBg", p.Panel);
        SetBrush("SubBg", p.Sub);
        SetBrush("Fg", p.Fg);
        SetBrush("FgMuted", p.FgMuted);
        SetBrush("Line", p.Line);
        SetBrush("Accent", p.Accent);
        SetBrush("AccentSoft", p.AccentSoft);
        SetBrush("HoverBg", p.Hover);
        // 滚动条滑块跟着主题走（半透明，不用系统默认的灰白块）
        SetBrush("ScrollThumb", WithAlpha(p.FgMuted, 0x4D));
        SetBrush("ScrollThumbHover", WithAlpha(p.FgMuted, 0x8C));

        // 选中色统一：打开右键菜单/切走焦点时 TreeViewItem 会改用
        // InactiveSelectionHighlightBrushKey，颜色就变浅，看起来像"选中丢了"。
        // 把活动和非活动两套键都指向同一个主题色。
        if (Application.Current != null)
        {
            // 有焦点：实心强调色 + 反色文字；失去焦点（弹菜单/切走）：淡一点
            var activeBg = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.Accent));
            var activeFg = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.IsDark ? "#101216" : "#FFFFFF"));
            var idleBg = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.AccentSoft));
            var idleFg = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.Fg));
            Application.Current.Resources[SystemColors.HighlightBrushKey] = activeBg;
            Application.Current.Resources[SystemColors.HighlightTextBrushKey] = activeFg;
            Application.Current.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = idleBg;
            Application.Current.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = idleFg;
        }

        StatTheme.Text = ThemePalette.DisplayName(theme);
        ApplyWebBackground();
        if (notifyEditor) Send(new { cmd = "setTheme", theme = theme });
        RebuildTabStrip();
        BuildOutlinePanel();
        SyncSideTabStyles();
    }

    /// <summary>给 #RRGGBB 加上透明度，得到 #AARRGGBB</summary>
    private static string WithAlpha(string hex, byte alpha)
    {
        var h = hex.TrimStart('#');
        if (h.Length == 8) h = h.Substring(2);
        return "#" + alpha.ToString("X2") + h;
    }

    private void SetBrush(string key, string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(c);
        Resources[key] = brush;
        // 独立 Window / popup 不在主窗口的可视树里，DynamicResource 查不到主窗口资源，
        // 所以同步一份到应用级，保证对话框里的悬停色、强调色也能取到
        if (Application.Current != null) Application.Current.Resources[key] = brush;
    }

    private void ApplyWebBackground()
    {
        if (Web.CoreWebView2 == null) return;
        var p = ThemePalette.Get(_settings.Theme);
        var c = (Color)ColorConverter.ConvertFromString(p.Bg);
        try { Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, c.R, c.G, c.B); } catch { }
    }

    private void ApplySidebarVisibility(bool visible)
    {
        _settings.SidebarVisible = visible;
        SidePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SideSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // 显示时才允许拖：范围 160–520（MaxWidth 在 XAML 里），隐藏时 MinWidth 归零好收起
        SideCol.MinWidth = visible ? 160 : 0;
        SideCol.Width = visible
            ? new GridLength(Math.Clamp(_settings.SidebarWidth, 160, 520))
            : new GridLength(0);
        SidebarToggleBtn.Foreground = visible ? (Brush)FindResource("Accent") : (Brush)FindResource("FgMuted");
    }

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        ApplySidebarVisibility(!_settings.SidebarVisible);
        _settings.Save();
    }

    private void ShowWelcome(bool show)
    {
        WelcomeLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Web.Visibility = show ? Visibility.Hidden : Visibility.Visible;
    }

    private void ShowSideMode(string mode)
    {
        _settings.SidebarMode = mode;
        var files = mode == "files";
        var outline = mode == "outline";
        var links = mode == "links";
        FileTree.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        OutlineList.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;
        LinkList.Visibility = links ? Visibility.Visible : Visibility.Collapsed;
        OpenFolderBtn.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        SyncSideTabStyles();
    }

    private void SyncSideTabStyles()
    {
        var mode = _settings.SidebarMode;
        void Style(Button b, bool on)
        {
            b.Foreground = (Brush)FindResource(on ? "Accent" : "FgMuted");
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        Style(FilesTabBtn, mode != "outline" && mode != "links");
        Style(OutlineTabBtn, mode == "outline");
        Style(LinksTabBtn, mode == "links");
    }

    private void SideFiles_Click(object sender, RoutedEventArgs e) { ShowSideMode("files"); _settings.Save(); }
    private void SideOutline_Click(object sender, RoutedEventArgs e) { ShowSideMode("outline"); _settings.Save(); }

    private void UpdateModeButton()
    {
        var src = _current?.Mode == "source";
        ModeBtn.Content = src ? "隐藏源码" : "显示源码";
    }

    private void ModeBtn_Click(object sender, RoutedEventArgs e) => Send(new { cmd = "toggleSource" });

    private void UpdateMaxButton()
    {
        MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    /* ===================== 侧栏 ===================== */

    private void BuildOutlinePanel()
    {
        OutlineList.Items.Clear();
        _outlineBorders.Clear();
        if (_outline.Count == 0)
        {
            OutlineList.Items.Add(new TextBlock
            {
                Text = "（当前文档没有标题）",
                Foreground = (Brush)FindResource("FgMuted"),
                FontSize = 12,
                Margin = new Thickness(8, 10, 8, 8)
            });
            return;
        }

        foreach (var item in _outline)
        {
            var tb = new TextBlock
            {
                Tag = item.Level >= 3 ? "muted" : null,
                Text = item.Text,
                FontSize = item.Level == 1 ? 13.5 : (item.Level == 2 ? 13 : 12.5),
                FontWeight = item.Level <= 2 ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = item.Level >= 3 ? (Brush)FindResource("FgMuted") : (Brush)FindResource("Fg"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            var bd = new Border
            {
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(Math.Min(item.Level - 1, 4) * 13, 0, 0, 1),
                CornerRadius = new CornerRadius(5),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Child = tb
            };
            var id = item.Id;
            bd.MouseLeftButtonUp += (_, _) =>
            {
                if (!string.IsNullOrEmpty(id)) Send(new { cmd = "gotoBlock", id = id });
            };
            bd.MouseEnter += (_, _) => bd.Background = (Brush)FindResource("HoverBg");
            bd.MouseLeave += (_, _) => bd.Background = id == _outlineActiveId
                ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            _outlineBorders[id] = bd;
            if (id == _outlineActiveId) bd.Background = (Brush)FindResource("AccentSoft");
            OutlineList.Items.Add(bd);
        }
    }

    /// <summary>滚正文时高亮当前小节（页面按 viewport 顶部算出来发过来）</summary>
    private void ApplyOutlineActive(string id)
    {
        if (id == _outlineActiveId) return;
        _outlineActiveId = id;
        foreach (var kv in _outlineBorders)
        {
            var on = kv.Key == id;
            kv.Value.Background = on ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            var tb = kv.Value.Child as TextBlock;
            if (tb != null)
                tb.Foreground = on ? (Brush)FindResource("Accent")
                                   : (Brush)FindResource(kv.Value.Tag as string == "muted" ? "FgMuted" : "Fg");
        }
        if (id != null && _outlineBorders.TryGetValue(id, out var active))
            active.BringIntoView();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择要浏览的文件夹" };
        if (_settings.LastFolder != null && Directory.Exists(_settings.LastFolder))
            dlg.InitialDirectory = _settings.LastFolder;
        if (dlg.ShowDialog() != true) return;
        LoadFolder(dlg.FolderName);
        ShowSideMode("files");
        ApplySidebarVisibility(true);
        _settings.Save();
    }

    /// <summary>
    /// 打开文件时把它所在目录同步到侧栏"文件"树里：
    /// 换了目录才重建树（同目录不动，保留展开状态和滚动位置），
    /// 再把当前文件在树里选中并滚到可见处。
    /// </summary>
    /// <summary>
    /// 侧栏跟着「当前标签」走：每个标签记着自己的根目录，切过去就把侧栏切到那里。
    /// 关掉这个标签后，下一个标签被激活，侧栏自然会回到它自己的目录 —— 不再出现
    /// 「文件在 A、侧栏停在 B」的割裂。
    /// </summary>
    private void ApplyTabRoot(DocTab tab)
    {
        try
        {
            var want = tab.Root;
            if (string.IsNullOrEmpty(want) && !string.IsNullOrEmpty(tab.FilePath))
            {
                want = !string.IsNullOrEmpty(_folderRoot) && IsUnder(tab.FilePath!, _folderRoot!)
                    ? _folderRoot
                    : Path.GetDirectoryName(tab.FilePath!);
                tab.Root = want;
            }

            if (!string.IsNullOrEmpty(want) && Directory.Exists(want) &&
                !string.Equals(want, _folderRoot, StringComparison.OrdinalIgnoreCase))
            {
                LoadFolder(want!);
                // 侧栏开着就切到「文件」页，让用户直接看到这个目录；关着就不硬弹出来
                if (_settings.SidebarVisible) ShowSideMode("files");
            }

            if (!string.IsNullOrEmpty(tab.FilePath)) SelectFileInTree(tab.FilePath!);
        }
        catch { /* 侧栏同步失败不该影响打开文件 */ }
    }

    private void SyncSidebarToFile(string path)
    {
        if (_current == null) return;
        ApplyTabRoot(_current);
    }

    /// <summary>path 是否在 root 目录之下（不含 root 本身）</summary>
    private static bool IsUnder(string path, string root)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var baseDir = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>在文件树里高亮到指定文件，只展开它所在的那条路径（不碰别的分支）</summary>
    private void SelectFileInTree(string path)
    {
        if (FileTree.Items.Count == 0) return;
        if (FileTree.Items[0] is not FileNode root) return;

        var chain = FindChain(root, path);
        if (_activeNode != null) { _activeNode.IsActive = false; _activeNode = null; }
        if (chain == null || chain.Count == 0) return;
        _activeNode = chain[chain.Count - 1];
        _activeNode.IsActive = true;

        ItemsControl parent = FileTree;
        for (var i = 0; i < chain.Count; i++)
        {
            // 展开后子项的容器是延迟生成的，得先让这一层重新布局再取容器
            (parent as FrameworkElement)?.UpdateLayout();
            if (parent is ItemsControl ic) ic.ApplyTemplate();
            if (parent.ItemContainerGenerator.ContainerFromItem(chain[i]) is not TreeViewItem tvi)
            {
                MWLOG("SelectFileInTree: 取不到容器 i=" + i + " name=" + chain[i].Name);
                return;
            }
            if (i == chain.Count - 1)
            {
                tvi.IsSelected = true;
                tvi.BringIntoView();
                return;
            }
            if (!tvi.IsExpanded) { tvi.IsExpanded = true; }
            tvi.UpdateLayout();
            parent = tvi;
        }
    }

    /// <summary>从树根到目标文件的节点链（含两端），找不到返回 null</summary>
    private static List<FileNode>? FindChain(FileNode node, string path)
    {
        if (!node.IsDir && string.Equals(node.Path, path, StringComparison.OrdinalIgnoreCase))
            return new List<FileNode> { node };
        foreach (var child in node.Children)
        {
            var sub = FindChain(child, path);
            if (sub != null) { sub.Insert(0, node); return sub; }
        }
        return null;
    }

    /// <summary>侧栏底部小栏：显示当前目录名，点击弹出目录操作</summary>
    private void UpdateFolderBar()
    {
        if (FolderBarText == null) return;
        if (string.IsNullOrEmpty(_folderRoot))
        {
            FolderBarText.Text = "未打开目录";
            FolderBar.ToolTip = "点击：打开目录 / 最近使用的目录";
            return;
        }
        var name = System.IO.Path.GetFileName(_folderRoot!.TrimEnd('\\', '/'));
        FolderBarText.Text = string.IsNullOrEmpty(name) ? _folderRoot! : name;
        FolderBar.ToolTip = _folderRoot + "\n点击：打开目录 / 最近使用的目录 / 在资源管理器中显示";
    }

    private void FolderBar_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu
        {
            PlacementTarget = FolderBar,
            Placement = PlacementMode.Top,
            Style = (Style)FindResource("MenuStyle"),
        };

        // 1. 打开目录
        cm.Items.Add(MI("打开目录…", null, () => OpenFolder_Click(this, new RoutedEventArgs())));

        // 2. 在资源管理器中显示（当前目录）
        var show = MI("在资源管理器中显示", null, () =>
        {
            var target = _folderRoot;
            if (string.IsNullOrEmpty(target) || !Directory.Exists(target))
            {
                var file = _current?.FilePath;
                target = file != null ? System.IO.Path.GetDirectoryName(file) : null;
            }
            if (string.IsNullOrEmpty(target) || !Directory.Exists(target)) { Toast("还没有可显示的目录"); return; }
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Toast("打开资源管理器失败：" + ex.Message); }
        });
        show.IsEnabled = !string.IsNullOrEmpty(_folderRoot) || _current?.FilePath != null;
        cm.Items.Add(show);

        // 3. 最近使用的目录：直接平铺，最多 5 个；还有更多就给一个"…"
        var recents = _settings.RecentFolders.Where(Directory.Exists).ToList();
        if (recents.Count > 0)
        {
            cm.Items.Add(new Separator());
            cm.Items.Add(new MenuItem { Header = "最近使用的目录", IsEnabled = false, FontSize = 11 });
            foreach (var p in recents.Take(5))
                cm.Items.Add(MI(System.IO.Path.GetFileName(p.TrimEnd('\\', '/')) + "    " + p, null, () => OpenRecentFolder(p)));
            if (recents.Count > 5)
                cm.Items.Add(MI("更多目录…", null, ShowRecentFolderPicker));
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { cm.IsOpen = true; }
            catch (Exception ex) { Toast("打开目录菜单失败：" + ex.Message); }
        }), DispatcherPriority.Background);
    }

    /// <summary>切换到一个最近用过的目录（会顶到最近列表最前面）</summary>
    private void OpenRecentFolder(string path)
    {
        if (!Directory.Exists(path)) { Toast("目录不存在：" + path); return; }
        LoadFolder(path);          // LoadFolder 里已经 PushRecentFolder + 刷新底栏
        ShowSideMode("files");
        _settings.Save();
    }

    /// <summary>最近目录超过 5 个时，"更多目录…"打开的完整列表</summary>
    private void ShowRecentFolderPicker()
    {
        var folders = _settings.RecentFolders.Where(Directory.Exists).ToList();
        if (folders.Count == 0) { Toast("还没有最近使用的目录"); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");

        // 自绘标题栏：系统的 ToolWindow 标题栏是浅色的，跟主题对不上
        var win = new Window
        {
            Title = "最近使用的目录",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 560,
            Height = 420,
            MinWidth = 380,
            MinHeight = 260,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanResize,
            Background = panelBrush,
            Foreground = fgBrush,
            FontFamily = FontFamily,
        };
        System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 44,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        var outer = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
        };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- 标题栏 ----
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "最近使用的目录",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        };
        var closeBtn = new Button
        {
            Content = "✕",
            Width = 38,
            Height = 28,
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)FindResource("FlatBtn"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        closeBtn.Click += (_, _) => win.Close();
        Grid.SetColumn(closeBtn, 1);
        header.Children.Add(title);
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // ---- 列表 ----
        var list = new ListBox
        {
            Style = (Style)FindResource("PickerList"),
            ItemsSource = folders,
            Margin = new Thickness(10, 0, 10, 0),
            SelectedIndex = 0,
        };
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        // ---- 底部按钮 ----
        var tabStyle = (Style)FindResource("SideTab");
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 14, 12),
        };
        var openBtn = new Button
        {
            Content = "打开",
            Width = 76,
            Height = 28,
            IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0),
            Style = tabStyle,
            Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold,
        };
        var cancelBtn = new Button
        {
            Content = "取消",
            Width = 76,
            Height = 28,
            IsCancel = true,
            Style = tabStyle,
        };
        buttons.Children.Add(openBtn);
        buttons.Children.Add(cancelBtn);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        outer.Child = root;
        win.Content = outer;

        void Confirm()
        {
            if (list.SelectedItem is string p) { win.Tag = p; win.DialogResult = true; }
        }
        openBtn.Click += (_, _) => Confirm();
        list.MouseDoubleClick += (_, _) => Confirm();

        if (win.ShowDialog() == true && win.Tag is string chosen) OpenRecentFolder(chosen);
    }

    private void LoadFolder(string root)
    {
        _folderRoot = root;
        if (_current != null) _current.Root = root;   // 显式换目录：这篇也跟着换，免得切回来又跳
        _settings.LastFolder = root;
        _settings.PushRecentFolder(root);
        UpdateFolderBar();
        var node = new FileNode { Name = Path.GetFileName(root.TrimEnd('\\', '/')), Path = root, IsDir = true, IsExpanded = true };
        FillNode(node, 0);
        FileTree.ItemsSource = new[] { node };
        RefreshWikiCandidates();
        RefreshImageCandidates();
        PrewarmSearchCache(root);
        StartWatchingFolder(root);   // 外部增删改名（含从系统回收站恢复）自动刷新树
    }

    /// <summary>后台把目录里的笔记读进 TextCache：这样第一次搜也不用等冷盘</summary>
    private static void PrewarmSearchCache(string root)
    {
        try
        {
            var files = Directory.EnumerateFiles(root, "*.*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            }).Where(f =>
            {
                if (f.Contains(Path.DirectorySeparatorChar + HistoryStore.DirName + Path.DirectorySeparatorChar)) return false;
                var ext = Path.GetExtension(f).ToLowerInvariant();
                return ext is ".md" or ".markdown" or ".mdown" or ".txt";
            });
            _ = TextCache.PrewarmAsync(files);
        }
        catch { }
    }

    private void FillNode(FileNode node, int depth)
    {
        if (node.Path == null || depth > 6) return;
        try
        {
            foreach (var dir in Directory.GetDirectories(node.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(".") || name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                var child = new FileNode { Name = name, Path = dir, IsDir = true };
                node.Children.Add(child);
                FillNode(child, depth + 1);
            }
            var exts = new[] { ".md", ".markdown", ".mdown", ".txt" };
            foreach (var f in Directory.GetFiles(node.Path)
                         .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                node.Children.Add(new FileNode { Name = Path.GetFileName(f), Path = f, IsDir = false });
            }
        }
        catch { }
    }

    /// <summary>单击只选中（交给 TreeView 默认行为），双击才打开；目录双击折叠/展开</summary>
    private void FileNode_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FileNode n) return;
        if (e.ClickCount < 2) return;         // 单击不处理，保持“选中”
        e.Handled = true;
        if (n.IsDir) { SetStructureExpanded(n, !n.IsExpanded); return; }
        if (n.Path != null) _ = OpenPathAsync(n.Path);
    }

    /* ===================== 菜单 ===================== */

    private MenuItem MI(string header, string? gesture, Action action)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => action();
        return mi;
    }

    private MenuItem Group(string header, params object[] items)
    {
        var mi = new MenuItem { Header = header };
        foreach (var i in items) mi.Items.Add(i);
        return mi;
    }

    private void MenuBtn_Click(object sender, RoutedEventArgs e)
    {
        var cm = BuildMenu();
        cm.IsOpen = true;
    }

    private ContextMenu BuildMenu()
    {
        var cm = new ContextMenu
        {
            PlacementTarget = MenuBtn,
            Placement = PlacementMode.Bottom,
            Style = (Style)FindResource("MenuStyle")
        };

        // 菜单项一律从命令注册表取（标题 / 键位 / 动作），这里只决定「放哪、怎么分组」。
        // 以前菜单和面板各写一份，改了一处另一处漂移（Ctrl+N 就这么漂过）。
        cm.Items.Add(Group("文件",
            Cmd("file.new"),
            Cmd("file.newFromTemplate"),
            Cmd("file.open"),
            Cmd("file.openFolder"),
            new Separator(),
            Cmd("file.save"),
            Cmd("file.saveAs"),
            Cmd("file.reload"),
            Cmd("file.history"),
            Cmd("file.trash"),
            Cmd("file.images"),
            Cmd("file.todo"),
            Cmd("file.openExternal"),
            new Separator(),
            Group("导出",
                Cmd("file.exportHtml"),
                Cmd("file.exportPdf"),
                Cmd("file.exportWord")),
            new Separator(),
            Cmd("file.closeTab"),
            Cmd("file.quit")));

        var recent = _settings.RecentFiles.Where(File.Exists).Take(8).ToList();
        if (recent.Count > 0)
        {
            var items = recent.Select(p => (object)MI(Path.GetFileName(p), null, () => _ = OpenPathAsync(p))).ToArray();
            cm.Items.Add(Group("最近打开", items));
        }

        cm.Items.Add(Group("编辑",
            Cmd("edit.undo"),
            Cmd("edit.redo"),
            new Separator(),
            Cmd("nav.find"),
            Cmd("nav.replace"),
            Cmd("nav.searchFolder"),
            new Separator(),
            Cmd("edit.selectAll")));

        cm.Items.Add(Group("段落",
            Cmd("para.h1"),
            Cmd("para.h2"),
            Cmd("para.h3"),
            Cmd("para.p"),
            new Separator(),
            Cmd("para.quote"),
            Cmd("para.ul"),
            Cmd("para.ol"),
            Cmd("para.task"),
            Cmd("para.code"),
            Cmd("para.table"),
            Cmd("para.math"),
            Cmd("para.mermaid"),
            Cmd("para.hr")));

        cm.Items.Add(Group("格式",
            Cmd("fmt.bold"),
            Cmd("fmt.italic"),
            Cmd("fmt.strike"),
            Cmd("fmt.highlight"),
            Cmd("fmt.code")));

        cm.Items.Add(Group("视图",
            Cmd("nav.source"),
            Cmd("view.sidebar", _settings.SidebarVisible ? "隐藏侧栏" : "显示侧栏"),
            new Separator(),
            Cmd("view.fontUp"),
            Cmd("view.fontDown"),
            Cmd("view.fontReset"),
            new Separator(),
            Cmd("view.splitSame"),
            Cmd("view.splitOther"),
            Cmd("view.splitOff")));

        var themeMenu = new MenuItem { Header = "主题" };
        foreach (var name in ThemePalette.Names)
        {
            var cur = string.Equals(_settings.Theme, name, StringComparison.OrdinalIgnoreCase);
            var label = (cur ? "✓  " : "     ") + ThemePalette.DisplayName(name);
            themeMenu.Items.Add(MI(label, null, () => { ApplyTheme(name); _settings.Save(); }));
        }
        cm.Items.Add(themeMenu);

        cm.Items.Add(Group("设置",
            Cmd("app.settings"),
            Cmd("app.keybindings")));

        cm.Items.Add(Group("帮助",
            Cmd("nav.palette"),
            Cmd("nav.shortcuts"),
            Cmd("app.about")));

        return cm;
    }

    /// <summary>按命令 id 生成菜单项：标题 / 键位 / 动作都来自注册表，键位可被设置覆盖</summary>
    private MenuItem Cmd(string id, string? label = null)
    {
        var cmd = BuildCommands().First(c => c.Id == id);
        return MI(label ?? cmd.Title, EffectiveGesture(cmd), () => ExecuteCommand(cmd));
    }

    private void InsertSnippet(string text) => Send(new { cmd = "insert", text = text });

    private void ChangeFontSize(int delta)
    {
        _settings.FontSize = delta == 0 ? 16 : Math.Clamp(_settings.FontSize + delta, 12, 26);
        SendPrefs();
        _settings.Save();
        Toast("字号 " + _settings.FontSize);
    }

    /* ===================== 字体 ===================== */

    /// <summary>系统里真正装了才放进菜单，避免选到不存在的族名又默默回退</summary>
    private static readonly HashSet<string> InstalledFonts = Fonts.SystemFontFamilies
        .Select(f => f.Source)
        .Where(s => !string.IsNullOrWhiteSpace(s))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] BookFontChoices =
    {
        "Microsoft YaHei UI", "Microsoft YaHei", "等线", "DengXian", "SimSun", "宋体",
        "KaiTi", "楷体", "FangSong", "仿宋", "SimHei", "黑体",
        "Source Han Sans SC", "思源黑体", "LXGW WenKai", "霞鹜文楷",
        "Noto Sans SC", "Segoe UI", "Georgia"
    };

    private static readonly string[] CodeFontChoices =
    {
        "Cascadia Code", "Cascadia Mono", "Consolas", "JetBrains Mono", "Fira Code",
        "Source Code Pro", "Sarasa Mono SC", "更纱黑体 Mono SC", "Courier New"
    };

    private void ApplyFont(string which, string? family)
    {
        if (which == "book") _settings.BookFont = family;
        else _settings.CodeFont = family;
        SendPrefs();
        _settings.Save();
        Toast((which == "book" ? "正文字体 " : "代码字体 ") + (family ?? "默认"));
    }

    private MenuItem BuildFontMenu(string which, string[] choices, string? current)
    {
        var menu = new MenuItem { Header = which == "book" ? "正文字体" : "代码字体" };
        menu.Items.Add(MI((string.IsNullOrEmpty(current) ? "✓  " : "    ") + "默认（跟随主题）", null,
            () => ApplyFont(which, null)));
        foreach (var name in choices.Where(InstalledFonts.Contains).Distinct())
        {
            var cur = string.Equals(current, name, StringComparison.OrdinalIgnoreCase);
            menu.Items.Add(MI((cur ? "✓  " : "    ") + name, null, () => ApplyFont(which, name)));
        }
        return menu;
    }

    /* ===================== 窗口按钮 ===================== */

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        FileLockStore.ReleaseAll();   // 退出时把「正在打开」的登记清掉
        if (_forceClose) { SaveWindowState(); return; }

        var dirty = _tabs.Where(t => t.Dirty).ToList();
        if (dirty.Count > 0)
        {
            var pick = AskDialog("有未保存的文档",
                $"还有 {dirty.Count} 个文档没保存。",
                new[] { "取消", "不保存退出", "全部保存" }, defaultIndex: 2, cancelIndex: 0);
            if (pick == 0) { e.Cancel = true; return; }
            if (pick == 2)
            {
                e.Cancel = true;
                foreach (var t in dirty)
                {
                    if (!await SaveTabAsync(t, false)) return;
                }
                _forceClose = true;
                Close();
                return;
            }
            // 选择了「不保存」：这些内容用户不要了，快照一并清掉，别下次启动再弹
            foreach (var t in dirty)
            {
                _recovery.Remove(t.Id);
                _snapshotted.Remove(t.Id);
            }
        }
        SaveWindowState();
    }

    /// <summary>记下这次开着哪些文件，下次启动恢复（未命名 / 没路径的标签不记）</summary>
    private void SaveSession()
    {
        try
        {
            var files = new List<string>();
            var activeIdx = 0;
            foreach (var t in _tabs)
            {
                if (string.IsNullOrEmpty(t.FilePath)) continue;
                if (ReferenceEquals(t, _current)) activeIdx = files.Count;
                files.Add(t.FilePath!);
            }
            _settings.LastOpenFiles = files.Take(20).ToList();
            _settings.LastActiveIndex = Math.Min(activeIdx, Math.Max(0, files.Count - 1));
        }
        catch { }
    }

    private void SaveWindowState()
    {
        try
        {
            SaveSession();
            _settings.WindowWidth = RestoreBounds.Width;
            _settings.WindowHeight = RestoreBounds.Height;
            _settings.WindowLeft = RestoreBounds.Left;
            _settings.WindowTop = RestoreBounds.Top;
            _settings.WindowMaximized = WindowState == WindowState.Maximized;
            _settings.Save();
        }
        catch { }
    }

    /* ===================== 导出 ===================== */

    private async Task<string> GetRenderedHtmlAsync()
    {
        if (!_ready || Web.CoreWebView2 == null) return "";
        _exportTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(new { cmd = "exportHtml" });
        var tcs = _exportTcs;
        var done = await Task.WhenAny(tcs.Task, Task.Delay(1500));
        return done == tcs.Task ? tcs.Task.Result : "";
    }

    private async Task ExportHtmlAsync()
    {
        if (_current == null) { Toast("没有打开的文档"); return; }
        var dlg = new SaveFileDialog
        {
            Filter = "HTML 文件 (*.html)|*.html",
            FileName = Path.GetFileNameWithoutExtension(_current.SafeName) + ".html"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var body = await GetRenderedHtmlAsync();

            // 大于 2MB 的图片先问一句要不要压缩（压缩只影响导出的 HTML，不动磁盘原图）
            var imgPaths = System.Text.RegularExpressions.Regex
                .Matches(body, @"mw-img://local/([^""'\s>]+)")
                .Select(m => Uri.UnescapeDataString(m.Groups[1].Value))
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            // 有没整理过的图（没有 -min 后缀且不小）就先提醒：整理过再导出体积差很多
            var unopt = imgPaths
                .Where(p => !Path.GetFileNameWithoutExtension(p).EndsWith("-min", StringComparison.OrdinalIgnoreCase))
                .Where(p => { try { return new FileInfo(p).Length > 300 * 1024; } catch { return false; } })
                .ToList();
            if (unopt.Count > 0)
            {
                var pick = AskDialog("有 " + unopt.Count + " 张图片还没整理",
                    "这些图片没压缩过，直接导出会让 HTML 变得很大。" + Environment.NewLine +
                    "「先整理图片」可以压缩或清掉没有引用的图，改完再导出。",
                    new[] { "直接导出", "先整理图片" }, 1, 0);
                if (pick == 1)
                {
                    await ShowImageAssetsAsync();
                    body = await GetRenderedHtmlAsync();
                    imgPaths = System.Text.RegularExpressions.Regex
                        .Matches(body, @"mw-img://local/([^""'\s>]+)")
                        .Select(m => Uri.UnescapeDataString(m.Groups[1].Value))
                        .Where(File.Exists)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }

            var compressed = await AskCompressLargeImagesAsync(imgPaths);
            if (compressed == null) { Toast("已取消导出"); return; }
            var overrides = compressed.ToDictionary(
                kv => kv.Key,
                kv => "data:" + kv.Value.Mime + ";base64," + Convert.ToBase64String(kv.Value.Bytes),
                StringComparer.OrdinalIgnoreCase);

            var html = Exporter.BuildHtmlDocument(body, _settings.Theme, _settings.FontSize, _settings.PageWidth, EditorDir,
                dlg.FileName, overrides);
            await File.WriteAllTextAsync(dlg.FileName, html, new UTF8Encoding(false));
            Toast("已导出 " + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex)
        {
            InfoDialog("导出 HTML 失败", ex.Message);
        }
    }

    private async Task ExportPdfAsync()
    {
        if (_current == null) { Toast("没有打开的文档"); return; }
        if (Web.CoreWebView2 == null) { Toast("编辑器尚未就绪"); return; }

        var dlg = new SaveFileDialog
        {
            Filter = "PDF 文件 (*.pdf)|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(_current.SafeName) + ".pdf"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Send(new { cmd = "printMode", on = true });
            await Task.Delay(250);                 // 等页面把编辑态样式摘掉再打印

            // 打印设置：留出页边距、打印背景色（代码块/引用底色和主题才会跟屏幕一致）
            var ps = Web.CoreWebView2.Environment.CreatePrintSettings();
            ps.MarginTop = 0.6;      // 单位：英寸，约 15mm
            ps.MarginBottom = 0.55;
            ps.MarginLeft = 0.5;
            ps.MarginRight = 0.5;
            ps.ShouldPrintBackgrounds = true;
            ps.ShouldPrintHeaderAndFooter = false;   // 页眉页脚交给 CSS 的 @page，系统那套字太丑
            ps.ScaleFactor = 1.0;

            var ok = await Web.CoreWebView2.PrintToPdfAsync(dlg.FileName, ps);
            Send(new { cmd = "printMode", on = false });
            Toast(ok ? "已导出 " + Path.GetFileName(dlg.FileName) : "PDF 导出失败");
        }
        catch (Exception ex)
        {
            Send(new { cmd = "printMode", on = false });
            InfoDialog("导出 PDF 失败", ex.Message);
        }
    }

    private async Task ExportWordAsync()
    {
        if (_current == null) { Toast("没有打开的文档"); return; }
        var dlg = new SaveFileDialog
        {
            Filter = "Word 文档 (*.docx)|*.docx",
            FileName = Path.GetFileNameWithoutExtension(_current.SafeName) + ".docx"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var md = await GetContentAsync();
            var baseDir = _current?.FilePath != null ? Path.GetDirectoryName(_current.FilePath) : _folderRoot;

            // 和 HTML 一样：超过 2MB 的图先问要不要压缩（docx 里塞原图会大到没法发）
            var docPaths = System.Text.RegularExpressions.Regex
                .Matches(md, @"!\[[^\]]*\]\(([^)\s]+)")
                .Select(m => DocxExporter.ResolveImageForUi(m.Groups[1].Value, baseDir))
                .Where(p => p != null && File.Exists(p))
                .Select(p => p!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var unoptDoc = docPaths
                .Where(p => !Path.GetFileNameWithoutExtension(p).EndsWith("-min", StringComparison.OrdinalIgnoreCase))
                .Where(p => { try { return new FileInfo(p).Length > 300 * 1024; } catch { return false; } })
                .ToList();
            if (unoptDoc.Count > 0)
            {
                var pick = AskDialog("有 " + unoptDoc.Count + " 张图片还没整理",
                    "这些图片没压缩过，直接导出会让 docx 变得很大。" + Environment.NewLine +
                    "「先整理图片」可以压缩或清掉没有引用的图，改完再导出。",
                    new[] { "直接导出", "先整理图片" }, 1, 0);
                if (pick == 1)
                {
                    await ShowImageAssetsAsync();
                    md = await GetContentAsync();
                    docPaths = System.Text.RegularExpressions.Regex
                        .Matches(md, @"!\[[^\]]*\]\(([^)\s]+)")
                        .Select(m => DocxExporter.ResolveImageForUi(m.Groups[1].Value, baseDir))
                        .Where(p => p != null && File.Exists(p))
                        .Select(p => p!)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }

            var compressed = await AskCompressLargeImagesAsync(docPaths);
            if (compressed == null) { Toast("已取消导出"); return; }

            DocxExporter.Export(md, dlg.FileName, baseDir, compressed);
            Toast("已导出 " + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex)
        {
            InfoDialog("导出 Word 失败", ex.Message);
        }
    }

    /* ===================== 轻提示 ===================== */

    private DateTime _toastAt;

    private async void Toast(string text)
    {
        _toastAt = DateTime.Now;
        var stamp = _toastAt;
        StatChars.Text = text;
        await Task.Delay(2400);
        if (stamp != _toastAt) return;
        if (_current == null) { StatChars.Text = "字符 0"; return; }
        var md = _current.Content;
        StatChars.Text = "字符 " + md.Count(c => !char.IsWhiteSpace(c));
    }
}

public class OutlineItem
{
    public int Level { get; set; }
    public string Text { get; set; } = "";
    public string Id { get; set; } = "";
}
