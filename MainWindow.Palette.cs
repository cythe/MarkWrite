using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    private Window? _paletteWindow;

    /// <summary>
    /// 命令面板（Ctrl+Shift+P）：搜命令、回车执行。
    /// 记不住快捷键就用这个 —— 冷门功能不再占全局组合键。
    /// </summary>
    private void ShowPalette()
    {
        if (_paletteWindow != null) { _paletteWindow.Activate(); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");
        var accentBrush = (Brush)FindResource("Accent");

        var win = new Window
        {
            Title = "命令面板",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 640,
            Height = 460,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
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

        var layout = new Grid { Margin = new Thickness(14) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var input = new TextBox
        {
            FontSize = 14,
            Padding = new Thickness(9, 7, 9, 7),
            BorderBrush = lineBrush,
            Background = subBrush,
            Foreground = fgBrush,
            CaretBrush = fgBrush,
            ToolTip = "输入命令名、拼音首字母或键位",
        };
        Grid.SetRow(input, 0);
        layout.Children.Add(input);

        var list = new ListBox
        {
            Margin = new Thickness(0, 10, 0, 0),
            Style = (Style)FindResource("PickerList"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        list.ItemTemplate = null;
        Grid.SetRow(list, 1);
        layout.Children.Add(list);

        var hint = new TextBlock
        {
            Text = "↑↓ 选择 · Enter 执行 · Esc 关闭",
            FontSize = 11,
            Foreground = mutedBrush,
            Margin = new Thickness(2, 8, 0, 0),
        };
        Grid.SetRow(hint, 2);
        layout.Children.Add(hint);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = layout,
        };

        var commands = BuildCommands();
        var lastUsed = new Dictionary<string, DateTime>();

        List<CommandSpec> Matches()
        {
            var q = input.Text;
            return commands
                .Select(c => new { c, score = CommandMatcher.Score(c, q) })
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .ThenByDescending(x => lastUsed.TryGetValue(x.c.Id, out var t) ? t : DateTime.MinValue)
                .Select(x => x.c)
                .Take(60)
                .ToList();
        }

        void Render()
        {
            var sel = (list.SelectedItem as ListBoxItem)?.Tag as CommandSpec;
            list.Items.Clear();
            foreach (var c in Matches())
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var title = new StackPanel { Orientation = Orientation.Horizontal };
                title.Children.Add(new TextBlock
                {
                    Text = c.Title,
                    FontSize = 13,
                    Foreground = fgBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                title.Children.Add(new TextBlock
                {
                    Text = "   " + c.Group,
                    FontSize = 11,
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                Grid.SetColumn(title, 0);
                row.Children.Add(title);

                var gesture = EffectiveGesture(c);
                if (!string.IsNullOrWhiteSpace(gesture))
                {
                    var chip = new Border
                    {
                        Background = subBrush,
                        BorderBrush = lineBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1, 6, 1),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = gesture,
                            FontSize = 11,
                            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                            Foreground = mutedBrush,
                        },
                    };
                    Grid.SetColumn(chip, 1);
                    row.Children.Add(chip);
                }

                var item = new ListBoxItem { Content = row, Tag = c };
                list.Items.Add(item);
                if (sel != null && sel.Id == c.Id) list.SelectedItem = item;
            }
            if (list.SelectedItem == null && list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void Run()
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not CommandSpec c) return;
            lastUsed[c.Id] = DateTime.Now;
            win.Close();
            // 让面板先消失再执行，避免对话框被它挡住
            Dispatcher.BeginInvoke(new Action(() => ExecuteCommand(c)), System.Windows.Threading.DispatcherPriority.Background);
        }

        input.TextChanged += (_, _) => Render();
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down) { list.SelectedIndex = Math.Min(list.Items.Count - 1, list.SelectedIndex + 1); e.Handled = true; }
            else if (e.Key == Key.Up) { list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1); e.Handled = true; }
            else if (e.Key == Key.Enter) { e.Handled = true; Run(); }
            else if (e.Key == Key.Escape) { e.Handled = true; win.Close(); }
        };
        list.MouseDoubleClick += (_, _) => Run();
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closed += (_, _) => _paletteWindow = null;

        Render();
        _paletteWindow = win;
        win.Show();
        input.Focus();
    }
}
