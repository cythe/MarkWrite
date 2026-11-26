using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    // 搜索窗口是非模态的：点一条结果后它留着，方便接着点别的
    private Window? _searchWindow;
    private string _lastSearchQuery = "";
    // 页面回「替换完成」时用它把处数带回来
    private Action<int>? _replaceDone;

    /* ===================== 全目录搜索 ===================== */

    /// <summary>搜索根：优先侧栏打开的文件夹，其次当前文件所在目录</summary>
    private string? SearchRoot()
    {
        if (!string.IsNullOrEmpty(_folderRoot) && Directory.Exists(_folderRoot)) return _folderRoot;
        if (_current?.FilePath is string p && Path.GetDirectoryName(p) is string d && Directory.Exists(d)) return d;
        return null;
    }

    private void ShowFolderSearch()
    {
        if (_searchWindow != null) { _searchWindow.Activate(); return; }
        var root = SearchRoot();
        if (root == null) { Toast("先打开一个文件夹或文件，才知道去哪搜"); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");

        var win = new Window
        {
            Title = "在目录中搜索",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 720,
            Height = 520,
            MinWidth = 480,
            MinHeight = 300,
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

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- 标题栏 ----
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "在目录中搜索",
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
        rootGrid.Children.Add(header);

        // ---- 搜索框 ----
        var bar = new Grid { Margin = new Thickness(14, 0, 14, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new TextBox
        {
            Text = _lastSearchQuery,
            FontSize = 13,
            Padding = new Thickness(7, 6, 7, 6),
            BorderBrush = lineBrush,
            Background = subBrush,
            Foreground = fgBrush,
            CaretBrush = fgBrush,
        };
        Grid.SetColumn(box, 0);
        bar.Children.Add(box);

        var includeTxt = new CheckBox
        {
            Content = "含 .txt",
            Foreground = mutedBrush,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            IsChecked = false,
        };
        Grid.SetColumn(includeTxt, 1);
        bar.Children.Add(includeTxt);
        Grid.SetRow(bar, 1);
        rootGrid.Children.Add(bar);

        // ---- 替换行 ----
        var replBar = new Grid { Margin = new Thickness(14, 0, 14, 8) };
        replBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        replBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var replBox = new TextBox
        {
            FontSize = 13,
            Padding = new Thickness(7, 6, 7, 6),
            BorderBrush = lineBrush,
            Background = subBrush,
            Foreground = fgBrush,
            CaretBrush = fgBrush,
            ToolTip = "替换成什么（留空 = 删掉匹配到的文字）；只作用于当前打开的这篇",
        };
        Grid.SetColumn(replBox, 0);
        replBar.Children.Add(replBox);

        var replaceBtn = new Button
        {
            Content = "本文件替换",
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)FindResource("SideTab"),
        };
        Grid.SetColumn(replaceBtn, 1);
        replBar.Children.Add(replaceBtn);
        Grid.SetRow(replBar, 2);
        rootGrid.Children.Add(replBar);

        // ---- 状态行 ----
        var status = new TextBlock
        {
            Text = "目录：" + root,
            Foreground = mutedBrush,
            FontSize = 11,
            Margin = new Thickness(15, 0, 14, 8),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetRow(status, 3);
        rootGrid.Children.Add(status);

        // ---- 结果列表 ----
        var results = new ListBox
        {
            Margin = new Thickness(14, 0, 14, 10),
            Style = (Style)FindResource("PickerList"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        results.ItemTemplate = null;   // PickerList 自带 {Binding} 模板，会把我们的行显示成类型名
        Grid.SetRow(results, 4);
        rootGrid.Children.Add(results);

        // ---- 底部 ----
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 14, 12),
        };
        var closeFooter = new Button
        {
            Content = "关闭",
            Width = 76,
            Height = 28,
            IsCancel = true,
            Style = (Style)FindResource("SideTab"),
        };
        footer.Children.Add(closeFooter);
        Grid.SetRow(footer, 5);
        rootGrid.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = rootGrid,
        };

        bool busy = false;
        async Task RunSearch()
        {
            var q = box.Text.Trim();
            if (q.Length == 0 || busy) return;
            busy = true;
            status.Text = "搜索中…";
            results.Items.Clear();
            List<SearchHit> hits;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var txt = includeTxt.IsChecked == true;
                hits = await Task.Run(() => FolderSearch.Search(root, q, false, txt));
                sw.Stop();
            }
            catch (Exception ex)
            {
                status.Text = "搜索失败：" + ex.Message;
                busy = false;
                return;
            }
            busy = false;
            status.Text = $"目录：{root}   ·   命中 {hits.Count} 条" +
                          (hits.Count >= 300 ? "（已截断，最多 300）" : "") +
                          $"   ·   {sw.ElapsedMilliseconds} ms";

            foreach (var h in hits)
            {
                var row = new StackPanel();
                var top = new StackPanel { Orientation = Orientation.Horizontal };
                top.Children.Add(new TextBlock
                {
                    Text = h.Title,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = fgBrush,
                });
                top.Children.Add(new TextBlock
                {
                    Text = "  第 " + h.Line + " 行",
                    FontSize = 11,
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                row.Children.Add(top);
                row.Children.Add(new TextBlock
                {
                    Text = h.Text,
                    FontSize = 11.5,
                    Foreground = mutedBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });

                var item = new Button
                {
                    Content = row,
                    Style = (Style)FindResource("LinkRowBtn"),
                    ToolTip = h.Path,
                    Margin = new Thickness(0, 0, 0, 1),
                };
                var hit = h;
                item.Click += (_, _) =>
                {
                    // 不关窗：点错了可以直接点下一条
                    status.Text = "已打开 " + hit.Title + "（第 " + hit.Line + " 行）";
                    _ = OpenSearchHitAsync(hit, q);
                };
                results.Items.Add(item);
            }
        }

        async Task RunReplace()
        {
            var q = box.Text.Trim();
            var repl = replBox.Text;
            if (q.Length == 0) { status.Text = "先在上面填要查找的内容"; box.Focus(); return; }
            if (repl == q) { status.Text = "替换内容和查找内容一样，不用换"; return; }
            if (_current == null || string.IsNullOrEmpty(_current.FilePath))
            {
                status.Text = "先打开一篇笔记，再替换（替换只作用于当前这篇）";
                return;
            }

            status.Text = "替换中…";
            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            _replaceDone = n => tcs.TrySetResult(n);
            Send(new { cmd = "replaceInDoc", find = q, replace = repl });
            var done = await Task.WhenAny(tcs.Task, Task.Delay(3000));
            if (done != tcs.Task) { _replaceDone = null; status.Text = "替换没有回应，再试一次"; return; }

            var n = tcs.Task.Result;
            var name = _current.SafeName;
            status.Text = n == 0
                ? $"「{name}」里没有「{q}」"
                : $"「{name}」已替换 {n} 处（未保存，Ctrl+S 落盘，Ctrl+Z 可整体撤销）";
            if (n > 0) Toast($"已替换 {n} 处");
        }

        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; _lastSearchQuery = box.Text.Trim(); await RunSearch(); }
        };
        win.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; win.Close(); }
        };
        replaceBtn.Click += async (_, _) => await RunReplace();
        closeBtn.Click += (_, _) => win.Close();
        closeFooter.Click += (_, _) => win.Close();
        win.Closed += (_, _) => _searchWindow = null;

        win.Loaded += async (_, _) =>
        {
            box.Focus();
            box.SelectAll();
            if (box.Text.Trim().Length > 0) await RunSearch();   // 上次搜过就直接把结果摆出来
        };

        _searchWindow = win;
        win.Show();
    }

    /// <summary>打开搜索命中的文件，并把光标落到命中的文字上</summary>
    private async Task OpenSearchHitAsync(SearchHit hit, string query)
    {
        await OpenPathAsync(hit.Path);
        await Task.Delay(250);
        Send(new { cmd = "gotoText", text = query });
    }
}
