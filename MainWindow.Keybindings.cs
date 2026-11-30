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
    private Window? _keysWindow;

    /// <summary>键位编辑：列出所有命令，可改键、清空、恢复默认；冲突当场标红</summary>
    private void ShowKeybindings()
    {
        if (_keysWindow != null) { _keysWindow.Activate(); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");
        var accentBrush = (Brush)FindResource("Accent");
        var warnBrush = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B));

        var win = new Window
        {
            Title = "键位",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 680,
            Height = 620,
            MinWidth = 520,
            MinHeight = 360,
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

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "键位",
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

        var status = new TextBlock
        {
            Text = "点「修改」后按下想要的组合键；Backspace 清空（= 不用键位），Esc 取消。",
            FontSize = 11,
            Foreground = mutedBrush,
            Margin = new Thickness(15, 0, 14, 8),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(status, 1);
        root.Children.Add(status);

        var scroller = new ScrollViewer
        {
            Margin = new Thickness(14, 0, 14, 8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var host = new StackPanel();
        scroller.Content = host;
        Grid.SetRow(scroller, 2);
        root.Children.Add(scroller);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 14, 12),
        };
        var resetAll = new Button
        {
            Content = "全部恢复默认",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Style = (Style)FindResource("SideTab"),
        };
        var save = new Button
        {
            Content = "保存",
            Width = 76,
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)FindResource("SideTab"),
            Foreground = accentBrush,
            FontWeight = FontWeights.SemiBold,
            IsDefault = true,
        };
        var cancel = new Button
        {
            Content = "取消",
            Width = 76,
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)FindResource("SideTab"),
            IsCancel = true,
        };
        footer.Children.Add(resetAll);
        footer.Children.Add(save);
        footer.Children.Add(cancel);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        };

        // 编辑中的副本（点保存才写回 settings）
        var draft = new Dictionary<string, string>(_settings.Keybindings ?? new Dictionary<string, string>());
        var commands = BuildCommands();

        string Current(CommandSpec c) => draft.TryGetValue(c.Id, out var v) ? v : (c.Gesture ?? "");

        void Render()
        {
            host.Children.Clear();

            // 冲突检测：同一串键被两个命令用了
            var used = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in commands)
            {
                var g = Current(c);
                if (string.IsNullOrWhiteSpace(g)) continue;
                foreach (var chord in g.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var key = chord.Replace(" ", "").ToLowerInvariant();
                    if (!used.TryGetValue(key, out var l)) used[key] = l = new List<string>();
                    l.Add(c.Title);
                }
            }

            foreach (var grp in commands.GroupBy(c => c.Group))
            {
                host.Children.Add(new TextBlock
                {
                    Text = grp.Key,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = mutedBrush,
                    Margin = new Thickness(2, 12, 0, 6),
                });

                foreach (var c in grp)
                {
                    var row = new Grid { Margin = new Thickness(10, 0, 0, 4), Tag = c };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    row.Children.Add(new TextBlock
                    {
                        Text = c.Title,
                        FontSize = 12.5,
                        Foreground = fgBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    });

                    var gesture = Current(c);
                    var conflict = !string.IsNullOrWhiteSpace(gesture) &&
                                   gesture.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                       .Any(ch => used.TryGetValue(ch.Replace(" ", "").ToLowerInvariant(), out var l) && l.Count > 1);

                    var chip = new Border
                    {
                        Background = subBrush,
                        BorderBrush = conflict ? warnBrush : lineBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(7, 2, 7, 2),
                        MinWidth = 130,
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(gesture) ? "（无）" : gesture,
                            FontSize = 11,
                            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                            Foreground = conflict ? warnBrush : (string.IsNullOrWhiteSpace(gesture) ? mutedBrush : fgBrush),
                            TextAlignment = TextAlignment.Center,
                        },
                    };
                    Grid.SetColumn(chip, 1);
                    row.Children.Add(chip);

                    var edit = new Button
                    {
                        Content = "修改",
                        Height = 24,
                        Padding = new Thickness(10, 0, 10, 0),
                        Margin = new Thickness(8, 0, 0, 0),
                        Style = (Style)FindResource("SideTab"),
                    };
                    var captured = c;
                    edit.Click += (_, _) =>
                    {
                        var chord = CaptureChord(win, captured.Title);
                        if (chord == null) return;                 // 取消
                        if (chord == "") draft[captured.Id] = "";  // 清空
                        else draft[captured.Id] = chord;
                        Render();
                    };
                    Grid.SetColumn(edit, 2);
                    row.Children.Add(edit);

                    host.Children.Add(row);
                }
            }
        }

        resetAll.Click += (_, _) => { draft.Clear(); Render(); };
        cancel.Click += (_, _) => win.Close();
        closeBtn.Click += (_, _) => win.Close();
        save.Click += (_, _) =>
        {
            _settings.Keybindings = draft;
            _settings.Save();
            ReloadCommandHotkeys();
            win.Close();
            Toast("键位已保存");
        };
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closed += (_, _) => _keysWindow = null;

        Render();
        _keysWindow = win;
        win.ShowDialog();
    }

    /// <summary>捕获一个组合键：返回键位文本；空串=清空；null=取消</summary>
    private string? CaptureChord(Window owner, string commandTitle)
    {
        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");

        var win = new Window
        {
            Title = "按下组合键",
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 420,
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
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        var text = new TextBlock
        {
            Text = "按下新的组合键",
            FontSize = 13,
            Foreground = fgBrush,
            Margin = new Thickness(16, 14, 16, 4),
        };
        var hint = new TextBlock
        {
            Text = "正在设置：" + commandTitle + "    （Esc 取消，Backspace 清空）",
            FontSize = 11,
            Foreground = mutedBrush,
            Margin = new Thickness(16, 0, 16, 14),
            TextWrapping = TextWrapping.Wrap,
        };
        var stack = new StackPanel();
        stack.Children.Add(text);
        stack.Children.Add(hint);
        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = stack,
        };

        string? result = null;
        win.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            if (e.Key == Key.Escape) { win.Close(); return; }
            if (e.Key == Key.Back) { result = ""; win.Close(); return; }

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            // 只按修饰键不算
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
                or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;

            var parts = new List<string>();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

            var name = key switch
            {
                Key.Tab => "Tab", Key.Space => "Space", Key.Enter => "Enter",
                Key.OemComma => ",", Key.OemPeriod => ".", Key.OemQuestion => "/",
                Key.OemSemicolon => ";", Key.OemTilde => "`", Key.OemMinus => "-",
                Key.OemPlus => "=", Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]",
                Key.OemPipe => "\\",
                >= Key.F1 and <= Key.F12 => "F" + (key - Key.F1 + 1),
                _ => key.ToString(),
            };
            parts.Add(name);
            result = string.Join("+", parts);
            win.Close();
        };

        win.ShowDialog();
        return result;
    }
}
