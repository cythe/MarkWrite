using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    /* ===================== 历史版本 ===================== */

    private Window? _historyWindow;
    // 当前文档里的「脏」是不是由浏览历史造成的：这种变化不需要再提示保存
    private bool _historyPreview;

    private async void ShowHistory()
    {
        var tab = _current;
        if (tab?.FilePath == null) { Toast("这个标签还没有对应文件"); return; }
        if (_historyWindow != null) { _historyWindow.Activate(); return; }

        // 进入历史浏览之前问一次就够了：之后在版本之间来回翻，
        // 内容都来自磁盘，没必要每次再问（预览产生的「脏」是我们自己造的）
        if (tab.Dirty && !_historyPreview)
        {
            var decision = AskSaveBeforeHistory(tab.SafeName);
            if (decision == HistoryEnterDecision.Cancel) return;
            if (decision == HistoryEnterDecision.SaveFirst && !await SaveTabAsync(tab, false)) return;
        }

        var items = HistoryStore.ListSnapshots(tab.FilePath!, _folderRoot);
        if (items.Count == 0)
        {
            Toast("还没有历史版本（每次保存前会自动留一份）");
            return;
        }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");

        var win = new Window
        {
            Title = "历史版本",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 520,
            Height = 460,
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

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 标题栏
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "历史版本 · " + tab.SafeName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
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

        var status = new TextBlock
        {
            Text = "每次保存前自动留一份（最多 30 份）。点一条载入编辑器，确认后再 Ctrl+S 保存。",
            Foreground = mutedBrush,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 0, 14, 8),
        };
        Grid.SetRow(status, 1);
        root.Children.Add(status);

        var list = new ListBox
        {
            Margin = new Thickness(14, 0, 14, 10),
            Style = (Style)FindResource("PickerList"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        list.ItemTemplate = null;
        Grid.SetRow(list, 2);
        root.Children.Add(list);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 14, 12),
        };
        var openFolder = new Button
        {
            Content = "打开所在目录",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)FindResource("SideTab"),
        };
        var closeFooter = new Button
        {
            Content = "关闭",
            Width = 76,
            Height = 28,
            IsCancel = true,
            Style = (Style)FindResource("SideTab"),
        };
        footer.Children.Add(openFolder);
        footer.Children.Add(closeFooter);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        };

        // 列表：① 当前版本（磁盘） ② 本次会话里载入前的内容（只在内存） ③ 磁盘上的历史快照
        void FillList()
        {
            list.Items.Clear();

            void Row(string title, string sub, string tip, Action onClick)
            {
                var row = new StackPanel();
                row.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = fgBrush,
                });
                row.Children.Add(new TextBlock
                {
                    Text = sub,
                    FontSize = 11,
                    Foreground = mutedBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                var btn = new Button
                {
                    Content = row,
                    Style = (Style)FindResource("LinkRowBtn"),
                    ToolTip = tip,
                    Margin = new Thickness(0, 0, 0, 1),
                };
                btn.Click += (_, _) => onClick();
                list.Items.Add(btn);
            }

            // ① 当前版本（磁盘上的内容，也就是最近一次保存的结果）
            var savedAt = "—";
            var sizeText = "";
            try
            {
                var fi = new FileInfo(tab.FilePath!);
                if (fi.Exists)
                {
                    savedAt = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                    sizeText = fi.Length >= 1024 ? (fi.Length / 1024.0).ToString("0.0") + " KB" : fi.Length + " B";
                }
            }
            catch { }
            Row("当前版本（磁盘上）", savedAt + "   ·   " + sizeText + "   ·   点这里回到最新",
                "重新从磁盘载入，放弃编辑器里未保存的改动",
                () =>
                {
                    _historyPreview = false;
                    _ = ReloadCurrentAsync();
                    FillList();
                    status.Text = "已回到磁盘上的最新版本。";
                });

            // ② 磁盘上的历史快照（每次保存前自动留的那些）
            foreach (var h in HistoryStore.ListSnapshots(tab.FilePath!, _folderRoot))
            {
                var hit = h;
                Row(h.At.ToString("yyyy-MM-dd HH:mm:ss"),
                    (h.Size >= 1024 ? (h.Size / 1024.0).ToString("0.0") + " KB" : h.Size + " B")
                    + "   ·   " + Path.GetFileName(h.Path),
                    "载入这个版本到编辑器（不会立刻写盘）",
                    () =>
                    {
                        var text = HistoryStore.Read(hit);
                        if (text == null) { Toast("这个历史版本读不出来"); return; }
                        ApplyHistoryText(text, hit.At.ToString("MM-dd HH:mm:ss"));
                        FillList();
                        status.Text = "已载入 " + hit.At.ToString("MM-dd HH:mm:ss") +
                                      " 的版本；点最上面的「当前版本」可以回到磁盘上的最新内容。";
                    });
            }
        }
        FillList();

        closeBtn.Click += (_, _) => win.Close();
        closeFooter.Click += (_, _) => win.Close();
        openFolder.Click += (_, _) =>
        {
            try
            {
                var first = items[0];
                var dir = Path.GetDirectoryName(first.Path);
                if (dir != null) Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
            catch { }
        };
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closed += (_, _) => _historyWindow = null;

        _historyWindow = win;
        win.Show();
    }

    /// <summary>
    /// 把一段历史内容放进编辑器（当作未保存改动）。
    /// 替换之前把「编辑器当前内容」记进 _historySession（只放内存）——
    /// 这样能随时点回去，又不会每点一次就在 .history 里多一个文件。
    /// </summary>
    private void ApplyHistoryText(string text, string label, Action? afterLoad = null)
    {
        var tab = _current;
        if (tab == null) return;

        tab.Content = text;
        _historyPreview = true;
        tab.Dirty = true;
        if (ReferenceEquals(tab, _editorTab)) LoadTabIntoEditor(tab);
        RefreshLinks(tab);
        UpdateChrome();
        RebuildTabStrip();
        Toast("已载入 " + label + "；点列表第一条「当前版本」可回到磁盘上的最新内容");
        afterLoad?.Invoke();
    }

    private enum HistoryEnterDecision { SaveFirst, Discard, Cancel }

    /// <summary>
    /// 「进入历史版本前先保存？」——自绘窗口，跟主题一致（不用系统 MessageBox，
    /// 那个是浅色 Windows 风格，和四套主题都不搭）。
    /// </summary>
    private HistoryEnterDecision AskSaveBeforeHistory(string name)
    {
        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");

        var win = new Window
        {
            Title = "历史版本",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 460,
            SizeToContent = SizeToContent.Height,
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
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new TextBlock
        {
            Text = "这篇文档还有未保存的改动",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var body = new TextBlock
        {
            Text = "「" + name + "」进入历史版本后会载入旧内容。" + Environment.NewLine +
                   "先保存的话，当前内容会成为最新的一份历史；不保存就直接浏览，未保存的部分会丢。",
            Foreground = mutedBrush,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Margin = new Thickness(0, 0, 0, 18),
        };
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var tabStyle = (Style)FindResource("SideTab");
        var cancel = new Button { Content = "取消", Width = 76, Height = 28, IsCancel = true, Style = tabStyle };
        var discard = new Button
        {
            Content = "不保存",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0),
            Style = tabStyle,
        };
        var save = new Button
        {
            Content = "保存并浏览",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0),
            IsDefault = true,
            Style = tabStyle,
            Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold,
        };
        bar.Children.Add(cancel);
        bar.Children.Add(discard);
        bar.Children.Add(save);
        Grid.SetRow(bar, 2);
        root.Children.Add(bar);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
            // 和页面同色时 1px 边框几乎看不见，加一层柔和投影让它浮起来
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 22,
                ShadowDepth = 3,
                Opacity = 0.20,
                Color = Colors.Black,
            },
        };

        var result = HistoryEnterDecision.Cancel;
        cancel.Click += (_, _) => { result = HistoryEnterDecision.Cancel; win.Close(); };
        discard.Click += (_, _) => { result = HistoryEnterDecision.Discard; win.Close(); };
        save.Click += (_, _) => { result = HistoryEnterDecision.SaveFirst; win.Close(); };
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };

        win.ShowDialog();
        return result;
    }
}
