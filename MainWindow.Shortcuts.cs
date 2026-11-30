using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MarkWrite;

public partial class MainWindow
{
    private sealed record ShortcutRow(string Group, string Keys, string Title);

    private Window? _shortcutWindow;

    /// <summary>菜单里所有带快捷键的项 —— 从 BuildMenu 现取，菜单改了这里自动跟着变</summary>
    private List<ShortcutRow> MenuShortcuts()
    {
        var rows = new List<ShortcutRow>();

        foreach (var item in BuildMenu().Items)
        {
            if (item is not MenuItem group) continue;
            var groupName = group.Header as string ?? "";
            Collect(group, groupName);
        }
        return rows;

        void Collect(ItemsControl parent, string groupName)
        {
            foreach (var item in parent.Items)
            {
                if (item is Separator) continue;
                if (item is not MenuItem mi) continue;
                var gesture = mi.InputGestureText;
                if (mi.Items.Count > 0)
                {
                    Collect(mi, groupName);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(gesture)) continue;
                var title = (mi.Header as string ?? "").TrimStart('\u2713', ' ');
                rows.Add(new ShortcutRow(groupName, gesture!, title));
            }
        }
    }

    /// <summary>编辑器里那些不在菜单上的键（来自 Resources/editor/src/main.js 的 keymap）</summary>
    private static List<ShortcutRow> EditorShortcuts()
    {
        const string E = "编辑";
        const string N = "导航 / 文档";
        const string I = "输入";
        return new List<ShortcutRow>
        {
            new(E, "Ctrl+Z", "撤销"),
            new(E, "Ctrl+Y / Ctrl+Shift+Z", "重做"),
            new(E, "Ctrl+B / Ctrl+I", "加粗 / 斜体"),
            new(E, "Ctrl+Shift+X", "删除线"),
            new(E, "Ctrl+E", "行内代码"),
            new(E, "Ctrl+A", "全选"),
            new(N, "Ctrl+Tab / Ctrl+Shift+Tab", "下一个 / 上一个标签（循环）"),
            new(N, "Ctrl+Shift+F / Ctrl+Alt+F", "在目录中搜索（可替换）；中文输入法常把 Ctrl+Shift+F 当简繁切换，用 Ctrl+Alt+F"),
            new(N, "Ctrl+F", "在本文中查找"),
            new(N, "Ctrl+H", "在本文中查找并替换"),
            new(N, "Ctrl+/", "显示 / 隐藏源码"),
            new(N, "Ctrl+Shift+T", "待办聚合"),
            new(I, "Tab / Shift+Tab", "缩进 / 减少缩进；表格里右移 / 左移一格（行尾 Tab 进下一行）"),
            new(I, "Enter", "表格里下移一格（同一列）；代码块语言框回车在下方插正文段"),
            new(I, "Ctrl+左键", "加一个额外光标（多光标）；Esc 清除"),
            new(I, "==文字==", "高亮"),
            new(I, "[[笔记]]", "双链（输入 [[ 会弹补全）"),
            new(I, "```", "代码块（行首输入）"),
            new(I, "$$…$$", "行内公式；单独成行是公式块"),
        };
    }

    /// <summary>去重用的标题归一化：去掉省略号、括号补充说明、空格</summary>
    private static string Norm(string title)
    {
        var t = title.Replace("…", "").Replace("...", "").Replace(" ", "");
        var open = t.IndexOfAny(new[] { '（', '(' });
        if (open > 0) t = t.Substring(0, open);
        return t.Trim().ToLowerInvariant();
    }

    private void ShowShortcuts()
    {
        if (_shortcutWindow != null) { _shortcutWindow.Activate(); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");

        var win = new Window
        {
            Title = "快捷键",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 620,
            Height = 620,
            MinWidth = 460,
            MinHeight = 320,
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
            Text = "快捷键",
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

        // 过滤框
        var filter = new TextBox
        {
            Margin = new Thickness(14, 0, 14, 10),
            FontSize = 12.5,
            Padding = new Thickness(7, 6, 7, 6),
            BorderBrush = lineBrush,
            Background = subBrush,
            Foreground = fgBrush,
            CaretBrush = fgBrush,
            ToolTip = "输入关键字过滤（比如「标签」或 Ctrl）",
        };
        Grid.SetRow(filter, 1);
        layout.Children.Add(filter);

        var scroller = new ScrollViewer
        {
            Margin = new Thickness(14, 0, 14, 8),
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
        var closeFooter = new Button
        {
            Content = "关闭",
            Width = 76,
            Height = 28,
            IsCancel = true,
            Style = (Style)FindResource("SideTab"),
        };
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

        var all = MenuShortcuts().Concat(EditorShortcuts()).ToList();

        // 菜单和编辑器表会有重叠（「重做」两处都有、「加粗」一处是单键一处带斜体）：
        // 1) 先同名去重，保留快捷键写得最全的那条；
        // 2) 再去掉「被别的条目完全包含」的（Ctrl+B ⊂ Ctrl+B / Ctrl+I，加粗 ⊂ 加粗 / 斜体）。
        all = all.GroupBy(r => Norm(r.Title))
                 .Select(g => g.OrderByDescending(r => r.Keys.Length).First())
                 .ToList();
        all = all.Where(r => !all.Any(o => !ReferenceEquals(o, r)
                                           && o.Keys.Contains(r.Keys, StringComparison.OrdinalIgnoreCase)
                                           && o.Keys.Length > r.Keys.Length
                                           && Norm(o.Title).Contains(Norm(r.Title), StringComparison.Ordinal)))
                 .ToList();

        void Render()
        {
            host.Children.Clear();
            var q = filter.Text.Trim();
            var rows = string.IsNullOrEmpty(q)
                ? all
                : all.Where(r => r.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || r.Keys.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || r.Group.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var grp in rows.GroupBy(r => r.Group))
            {
                host.Children.Add(new TextBlock
                {
                    Text = grp.Key,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = mutedBrush,
                    Margin = new Thickness(2, 12, 0, 6),
                });

                foreach (var r in grp)
                {
                    var row = new Grid { Margin = new Thickness(10, 0, 0, 4) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var title = new TextBlock
                    {
                        Text = r.Title,
                        FontSize = 12.5,
                        Foreground = fgBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    };

                    var keyBorder = new Border
                    {
                        Background = subBrush,
                        BorderBrush = lineBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(7, 2, 7, 2),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = r.Keys,
                            FontSize = 11.5,
                            FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                            Foreground = fgBrush,
                        },
                    };

                    Grid.SetColumn(title, 0);
                    Grid.SetColumn(keyBorder, 1);
                    row.Children.Add(title);
                    row.Children.Add(keyBorder);
                    host.Children.Add(row);
                }
            }

            if (host.Children.Count == 0)
                host.Children.Add(new TextBlock
                {
                    Text = "没有匹配的快捷键",
                    Foreground = mutedBrush,
                    FontSize = 12,
                    Margin = new Thickness(6, 18, 0, 0),
                });
        }

        filter.TextChanged += (_, _) => Render();
        closeBtn.Click += (_, _) => win.Close();
        closeFooter.Click += (_, _) => win.Close();
        win.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; win.Close(); }
        };
        win.Closed += (_, _) => _shortcutWindow = null;

        Render();
        _shortcutWindow = win;
        win.Show();
        filter.Focus();
    }
}
