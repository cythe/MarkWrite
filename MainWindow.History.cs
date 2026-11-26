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

    private void ShowHistory()
    {
        var tab = _current;
        if (tab?.FilePath == null) { Toast("这个标签还没有对应文件"); return; }
        if (_historyWindow != null) { _historyWindow.Activate(); return; }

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

        var hint = new TextBlock
        {
            Text = "每次保存前自动留一份（最多 30 份）。点一条把它载入编辑器，确认后再 Ctrl+S 保存。",
            Foreground = mutedBrush,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 0, 14, 8),
        };
        Grid.SetRow(hint, 1);
        root.Children.Add(hint);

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

        foreach (var h in items)
        {
            var row = new StackPanel();
            row.Children.Add(new TextBlock
            {
                Text = h.At.ToString("yyyy-MM-dd HH:mm:ss"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = fgBrush,
            });
            row.Children.Add(new TextBlock
            {
                Text = (h.Size >= 1024 ? (h.Size / 1024.0).ToString("0.0") + " KB" : h.Size + " B")
                       + "   ·   " + Path.GetFileName(h.Path),
                FontSize = 11,
                Foreground = mutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var item = new Button
            {
                Content = row,
                Style = (Style)FindResource("LinkRowBtn"),
                ToolTip = "载入这个版本到编辑器（不会立刻写盘）",
                Margin = new Thickness(0, 0, 0, 1),
            };
            var hit = h;
            item.Click += (_, _) =>
            {
                LoadHistoryIntoEditor(hit);
                win.Close();
            };
            list.Items.Add(item);
        }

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

    /// <summary>把某个历史版本载入编辑器（当作未保存改动，用户确认后再存）</summary>
    private void LoadHistoryIntoEditor(HistoryItem item)
    {
        var tab = _current;
        if (tab == null) return;
        var text = HistoryStore.Read(item);
        if (text == null) { Toast("这个历史版本读不出来"); return; }

        if (tab.Dirty)
        {
            var r = MessageBox.Show(
                "当前文档还有未保存的改动，载入历史版本会覆盖它。继续？",
                "MarkWrite", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) return;
        }

        tab.Content = text;
        tab.Dirty = true;
        if (ReferenceEquals(tab, _editorTab)) LoadTabIntoEditor(tab);
        RefreshLinks(tab);
        UpdateChrome();
        RebuildTabStrip();
        Toast("已载入 " + item.At.ToString("MM-dd HH:mm") + " 的版本，确认后 Ctrl+S 保存");
    }
}
