using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Models;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    private Window? _todoWindow;

    /// <summary>待办聚合：扫当前文件夹里所有 - [ ]，按文件分组，勾选直接写回文件</summary>
    private void ShowTodos()
    {
        if (_todoWindow != null) { _todoWindow.Activate(); return; }
        var root = SearchRoot();
        if (root == null) { Toast("先打开一个文件夹或文件，才知道去哪找待办"); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var accentBrush = (Brush)FindResource("Accent");
        var subBrush = (Brush)FindResource("SubBg");

        var win = new Window
        {
            Title = "待办",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 700,
            Height = 560,
            MinWidth = 460,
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

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 标题栏
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "待办",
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
        layout.Children.Add(header);

        var status = new TextBlock
        {
            Foreground = mutedBrush,
            FontSize = 11,
            Margin = new Thickness(15, 0, 14, 8),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetRow(status, 1);
        layout.Children.Add(status);

        var scroller = new ScrollViewer
        {
            Margin = new Thickness(10, 0, 10, 8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var host = new StackPanel();
        scroller.Content = host;
        Grid.SetRow(scroller, 2);
        layout.Children.Add(scroller);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 14, 12),
        };
        var refreshBtn = new Button
        {
            Content = "重新扫描",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Style = (Style)FindResource("SideTab"),
        };
        var hideDone = new CheckBox
        {
            Content = "隐藏已完成",
            Foreground = mutedBrush,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        var closeFooter = new Button
        {
            Content = "关闭",
            Width = 76,
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true,
            Style = (Style)FindResource("SideTab"),
        };
        footer.Children.Add(hideDone);
        footer.Children.Add(refreshBtn);
        footer.Children.Add(closeFooter);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = layout,
        };

        List<TodoItem> items = new();
        bool busy = false;

        // 勾选/取消：写回文件（打开着的标签走它自己的内容，避免把未保存的改动冲掉）
        async Task ToggleAsync(TodoItem item, bool done, CheckBox box)
        {
            if (busy) { box.IsChecked = item.Done; return; }
            busy = true;
            try
            {
                var tab = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, item.Path, StringComparison.OrdinalIgnoreCase));

                // 只有「有未保存改动」的标签才用编辑器里的内容；否则一律读磁盘，
                // 这样勾一下待办不会顺带把整个文件重新序列化（缩进/表格空格这些会被规整）。
                string content;
                if (tab != null && ReferenceEquals(tab, _current) && tab.Dirty) content = await GetContentAsync();
                else if (tab != null && tab.Dirty) content = tab.Content ?? "";
                else content = File.ReadAllText(item.Path);

                var line = FindLineNumber(content, item.Line, item.Text);
                if (line < 0)
                {
                    Toast("这条待办在文件里已经变了，重新扫描一下");
                    await RefreshAsync();
                    return;
                }

                var next = TodoScanner.ToggleInText(content, line, done);
                if (next == content) return;

                File.WriteAllText(item.Path, next, new UTF8Encoding(false));
                TextCache.Invalidate(item.Path);

                if (tab != null)
                {
                    tab.Content = next;
                    if (ReferenceEquals(tab, _current))
                    {
                        // 编辑器里那份也要跟着变，否则下次保存会把刚勾的这一下覆盖回去
                        var ratio = tab.ScrollRatio;
                        LoadTabIntoEditor(tab);
                        tab.ScrollRatio = ratio;
                    }
                    tab.Dirty = false;
                }

                var idx = items.IndexOf(item);
                if (idx >= 0) items[idx] = item with { Done = done, Line = line };
                UpdateCounts();

                // 分组的「N 项未完成」和已完成样式要跟着变：重建一次，并保住滚动位置
                var offset = scroller.VerticalOffset;
                Render();
                scroller.ScrollToVerticalOffset(offset);
            }
            catch (Exception ex)
            {
                Toast("写回失败：" + ex.Message);
                box.IsChecked = item.Done;
            }
            finally { busy = false; }
        }

        void UpdateCounts()
        {
            var topen = items.Count(i => !i.Done);
            status.Text = $"目录：{root}   ·   未完成 {topen} 项 / 共 {items.Count} 项";
        }

        void Render()
        {
            host.Children.Clear();
            var showDone = hideDone.IsChecked != true;
            foreach (var group in items.Where(i => showDone || !i.Done)
                         .GroupBy(i => i.Path)
                         .OrderBy(g => g.First().Rel, StringComparer.OrdinalIgnoreCase))
            {
                var rel = group.First().Rel;
                var open = group.Count(i => !i.Done);

                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 4) };
                head.Children.Add(new TextBlock
                {
                    Text = rel,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = fgBrush,
                });
                head.Children.Add(new TextBlock
                {
                    Text = "   " + open + (group.Count() - open > 0 ? " 项未完成 · 共 " + group.Count() : " 项"),
                    FontSize = 11,
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                host.Children.Add(head);

                foreach (var it in group)
                {
                    var row = new Grid { Margin = new Thickness(14, 0, 4, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var box = new CheckBox
                    {
                        IsChecked = it.Done,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0),
                    };
                    var text = new TextBlock
                    {
                        Text = it.Text,
                        FontSize = 12.5,
                        Foreground = it.Done ? mutedBrush : fgBrush,
                        TextDecorations = it.Done ? TextDecorations.Strikethrough : null,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var where = new Button
                    {
                        Content = "第 " + it.Line + " 行",
                        FontSize = 11,
                        Foreground = mutedBrush,
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(6, 2, 6, 2),
                        Cursor = Cursors.Hand,
                        ToolTip = it.Path,
                    };
                    var captured = it;
                    box.Checked += async (_, _) => await ToggleAsync(captured, true, box);
                    box.Unchecked += async (_, _) => await ToggleAsync(captured, false, box);
                    where.Click += (_, _) => _ = OpenSearchHitAsync(
                        new SearchHit(captured.Path, Path.GetFileName(captured.Path), captured.Line, captured.Text), captured.Text);

                    Grid.SetColumn(box, 0);
                    Grid.SetColumn(text, 1);
                    Grid.SetColumn(where, 2);
                    row.Children.Add(box);
                    row.Children.Add(text);
                    row.Children.Add(where);
                    host.Children.Add(row);
                }
            }

            if (host.Children.Count == 0)
            {
                host.Children.Add(new TextBlock
                {
                    Text = "这个目录里没有待办。写 `- [ ] 某件事` 就会出现在这里。",
                    Foreground = mutedBrush,
                    FontSize = 12,
                    Margin = new Thickness(6, 18, 6, 0),
                });
            }
        }

        async Task RefreshAsync()
        {
            status.Text = "扫描中…";
            items = await Task.Run(() => TodoScanner.Scan(root, true));
            Render();
            UpdateCounts();
        }

        refreshBtn.Click += async (_, _) => await RefreshAsync();
        hideDone.Checked += (_, _) => Render();
        hideDone.Unchecked += (_, _) => Render();
        closeBtn.Click += (_, _) => win.Close();
        closeFooter.Click += (_, _) => win.Close();
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closed += (_, _) => _todoWindow = null;

        _todoWindow = win;
        win.Show();
        _ = RefreshAsync();
    }

    /// <summary>在内容里找到这条待办所在行（先信扫描时的行号，对不上就全文找同一条）</summary>
    private static int FindLineNumber(string content, int hint, string text)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        bool Matches(int zeroBased)
        {
            if (zeroBased < 0 || zeroBased >= lines.Length) return false;
            var m = System.Text.RegularExpressions.Regex.Match(lines[zeroBased], @"^\s*(?:>\s*)*[-*+]\s+\[[ xX]\]\s+(.*)$");
            return m.Success && m.Groups[1].Value.Trim() == text;
        }

        if (Matches(hint - 1)) return hint;
        for (var i = 0; i < lines.Length; i++)
            if (Matches(i)) return i + 1;
        return -1;
    }
}
