using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    /* ===================== 设置 ===================== */

    private Window? _settingsWindow;

    private void ShowSettings()
    {
        if (_settingsWindow != null) { _settingsWindow.Activate(); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");

        var win = new Window
        {
            Title = "设置",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 540,
            Height = 660,
            MinWidth = 460,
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

        // 标题栏
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "设置",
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

        // 表单
        var form = new StackPanel { Margin = new Thickness(16, 4, 16, 16) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = form,
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        // StackPanel 会给子元素无限宽度，带星号的 Grid（图片那一行）会把「浏览…」推出窗口外；
        // 跟着可视宽度给 form 一个确定宽度。
        scroll.SizeChanged += (_, _) =>
        {
            if (scroll.ActualWidth > 60) form.Width = scroll.ActualWidth - 28;
        };

        TextBlock Label(string text) => new()
        {
            Text = text,
            FontSize = 12,
            Foreground = mutedBrush,
            Margin = new Thickness(0, 14, 0, 6),
        };

        // ---- 主题 ----
        form.Children.Add(Label("主题"));
        var themeRow = new WrapPanel();
        var themeGroup = new List<(string Name, Button Btn)>();
        foreach (var name in ThemePalette.Names)
        {
            var b = new Button
            {
                Content = ThemePalette.DisplayName(name),
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 8),
                Style = (Style)FindResource("SideTab"),
            };
            var themeName = name;
            b.Click += (_, _) =>
            {
                ApplyTheme(themeName);
                _settings.Theme = themeName;
                _settings.Save();
                RefreshThemeButtons();
            };
            themeGroup.Add((name, b));
            themeRow.Children.Add(b);
        }
        form.Children.Add(themeRow);

        void RefreshThemeButtons()
        {
            foreach (var (name, btn) in themeGroup)
            {
                var on = string.Equals(name, _settings.Theme, StringComparison.OrdinalIgnoreCase);
                btn.Foreground = on ? (Brush)FindResource("Accent") : (Brush)FindResource("Fg");
                btn.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                btn.Content = (on ? "✓  " : "") + ThemePalette.DisplayName(name);
            }
        }
        RefreshThemeButtons();

        TextBox NumberBox(double value, string tip) => new()
        {
            Text = ((int)value).ToString(),
            Width = 90,
            FontSize = 13,
            Padding = new Thickness(6, 5, 6, 5),
            BorderBrush = lineBrush,
            Background = subBrush,
            Foreground = fgBrush,
            CaretBrush = fgBrush,
            ToolTip = tip,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        // ---- 字体 ----
        form.Children.Add(Label("字体"));
        var bookName = new TextBlock
        {
            Text = string.IsNullOrEmpty(_settings.BookFont) ? "默认（跟随主题）" : _settings.BookFont!,
            FontSize = 12.5,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var codeName = new TextBlock
        {
            Text = string.IsNullOrEmpty(_settings.CodeFont) ? "默认（跟随主题）" : _settings.CodeFont!,
            FontSize = 12.5,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        Grid FontRow(string caption, TextBlock value, string which)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var cap = new TextBlock
            {
                Text = caption,
                FontSize = 12,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var pick = new Button
            {
                Content = "选择…",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Style = (Style)FindResource("SideTab"),
            };
            pick.Click += (_, _) =>
            {
                var chosen = PickFont(which == "book" ? "正文字体" : "代码字体",
                    which == "book" ? BookFontChoices : CodeFontChoices,
                    which == "book" ? _settings.BookFont : _settings.CodeFont);
                if (chosen == null) return;   // 用户取消
                ApplyFont(which, chosen == "" ? null : chosen);
                if (which == "book") value.Text = string.IsNullOrEmpty(_settings.BookFont) ? "默认（跟随主题）" : _settings.BookFont!;
                else value.Text = string.IsNullOrEmpty(_settings.CodeFont) ? "默认（跟随主题）" : _settings.CodeFont!;
            };
            Grid.SetColumn(cap, 0);
            Grid.SetColumn(value, 1);
            Grid.SetColumn(pick, 2);
            g.Children.Add(cap);
            g.Children.Add(value);
            g.Children.Add(pick);
            return g;
        }

        form.Children.Add(FontRow("正文", bookName, "book"));
        form.Children.Add(FontRow("代码", codeName, "code"));

        // ---- 字号 ----
        form.Children.Add(Label("正文字号（12–26）"));
        var fontBox = NumberBox(_settings.FontSize, "正文字号");
        form.Children.Add(fontBox);

        // ---- 历史条数 ----
        form.Children.Add(Label("每个文件保留的历史版本数（0 = 不限）"));
        var histBox = NumberBox(_settings.HistoryKeep, "每次保存前留一份，超出就删最旧的");
        form.Children.Add(histBox);
        form.Children.Add(new TextBlock
        {
            Text = "历史快照位置：" + (Path.Combine("<笔记所在目录>", ".history")),
            FontSize = 11,
            Foreground = mutedBrush,
            Margin = new Thickness(0, 6, 0, 0),
        });

        // ---- 图片位置 ----
        // ---- 模板 ----
        form.Children.Add(Label("新建笔记"));
        var tplRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        tplRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tplRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tplName = new TextBlock
        {
            Text = string.IsNullOrEmpty(_settings.DefaultTemplate)
                ? "不使用模板（空白）"
                : (TemplateStore.TemplateName(_settings.DefaultTemplate!) ?? "模板")
                  + "   ·   模板目录：" + TemplateStore.Dir,
            FontSize = 11.5,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var tplBtn = new Button
        {
            Content = "选择模板…",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Style = (Style)FindResource("SideTab"),
        };
        tplBtn.Click += (_, _) =>
        {
            ShowDefaultTemplatePicker();
            tplName.Text = string.IsNullOrEmpty(_settings.DefaultTemplate)
                ? "不使用模板（空白）"
                : (TemplateStore.TemplateName(_settings.DefaultTemplate!) ?? "模板")
                  + "   ·   模板目录：" + TemplateStore.Dir;
        };
        Grid.SetColumn(tplName, 0);
        Grid.SetColumn(tplBtn, 1);
        tplRow.Children.Add(tplName);
        tplRow.Children.Add(tplBtn);
        form.Children.Add(tplRow);

        // ---- 键位 ----
        form.Children.Add(Label("键位"));
        var keysRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        keysRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keysRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        keysRow.Children.Add(new TextBlock
        {
            Text = "命令面板 Ctrl+Shift+P；想改快捷键就在这里改，冲突会标红。",
            FontSize = 11.5,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 8, 0),
        });
        var keysBtn = new Button
        {
            Content = "编辑键位…",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Style = (Style)FindResource("SideTab"),
        };
        keysBtn.Click += (_, _) => ShowKeybindings();
        Grid.SetColumn(keysBtn, 1);
        keysRow.Children.Add(keysBtn);
        form.Children.Add(keysRow);

        form.Children.Add(Label("图片存放位置"));
        var modeAssets = new RadioButton
        {
            Content = "保存到笔记旁的 assets/（默认）",
            IsChecked = _settings.ImageStoreMode == "assets",
            Foreground = fgBrush,
            FontSize = 12.5,
            Margin = new Thickness(0, 2, 0, 6),
        };
        var modeDoc = new RadioButton
        {
            Content = "保存到「笔记名.assets/」（一篇一个目录）",
            IsChecked = _settings.ImageStoreMode == "doc-assets",
            Foreground = fgBrush,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 6),
        };
        var modeFixed = new RadioButton
        {
            Content = "保存到固定目录",
            IsChecked = _settings.ImageStoreMode == "fixed",
            Foreground = fgBrush,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 8),
        };
        form.Children.Add(modeAssets);
        form.Children.Add(modeDoc);
        form.Children.Add(modeFixed);

        var fixedRow = new Grid { Margin = new Thickness(20, 0, 0, 0) };
        fixedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fixedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fixedBox = new TextBox
        {
            Text = _settings.ImageFixedPath ?? "",
            IsEnabled = _settings.ImageStoreMode == "fixed",
            FontSize = 12.5,
            Padding = new Thickness(6, 5, 6, 5),
            BorderBrush = lineBrush,
            Background = subBrush,
            Foreground = fgBrush,
            CaretBrush = fgBrush,
        };
        var browse = new Button
        {
            Content = "浏览…",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0),
            IsEnabled = _settings.ImageStoreMode == "fixed",
            Style = (Style)FindResource("SideTab"),
        };
        Grid.SetColumn(fixedBox, 0);
        Grid.SetColumn(browse, 1);
        fixedRow.Children.Add(fixedBox);
        fixedRow.Children.Add(browse);
        form.Children.Add(fixedRow);

        void SyncFixedEnabled()
        {
            var on = modeFixed.IsChecked == true;
            fixedBox.IsEnabled = on;
            browse.IsEnabled = on;
        }
        modeAssets.Checked += (_, _) => SyncFixedEnabled();
        modeDoc.Checked += (_, _) => SyncFixedEnabled();
        modeFixed.Checked += (_, _) => SyncFixedEnabled();

        browse.Click += (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = "选择图片存放目录" };
            if (Directory.Exists(fixedBox.Text)) dlg.InitialDirectory = fixedBox.Text;
            if (dlg.ShowDialog() == true) fixedBox.Text = dlg.FolderName;
        };

        // ---- 底部 ----
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 14, 12),
        };
        var tabStyle = (Style)FindResource("SideTab");
        var cancel = new Button { Content = "取消", Width = 76, Height = 28, IsCancel = true, Style = tabStyle };
        var ok = new Button
        {
            Content = "保存",
            Width = 76,
            Height = 28,
            IsDefault = true,
            Margin = new Thickness(8, 0, 0, 0),
            Style = tabStyle,
            Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold,
        };
        footer.Children.Add(cancel);
        footer.Children.Add(ok);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        };

        closeBtn.Click += (_, _) => win.Close();
        cancel.Click += (_, _) => win.Close();
        ok.Click += (_, _) =>
        {
            if (int.TryParse(fontBox.Text.Trim(), out var fs)) _settings.FontSize = Math.Clamp(fs, 12, 26);
            if (int.TryParse(histBox.Text.Trim(), out var hk)) _settings.HistoryKeep = Math.Max(0, hk);
            _settings.ImageStoreMode = modeDoc.IsChecked == true ? "doc-assets"
                : modeFixed.IsChecked == true ? "fixed" : "assets";
            _settings.ImageFixedPath = string.IsNullOrWhiteSpace(fixedBox.Text) ? null : fixedBox.Text.Trim();
            _settings.Save();
            SendPrefs();
            UpdateChrome();
            win.Close();
            Toast("设置已保存");
        };
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closed += (_, _) => _settingsWindow = null;

        _settingsWindow = win;
        win.Show();
    }

    /// <summary>主题化字体列表：返回选中的族名；空串表示「默认」；null 表示取消</summary>
    private string? PickFont(string title, string[] choices, string? current)
    {
        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");

        var win = new Window
        {
            Title = title,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 380,
            Height = 420,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanResize,
            Background = panelBrush,
            Foreground = fgBrush,
            FontFamily = FontFamily,
        };
        System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 40,
            ResizeBorderThickness = new Thickness(4),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            Margin = new Thickness(2, 0, 0, 8),
        };
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var list = new ListBox
        {
            Style = (Style)FindResource("PickerList"),
            ItemsSource = new[] { "默认（跟随主题）" }
                .Concat(choices.Where(InstalledFonts.Contains).Distinct()).ToArray(),
        };
        if (string.IsNullOrEmpty(current)) list.SelectedIndex = 0;
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        var tabStyle = (Style)FindResource("SideTab");
        var cancel = new Button { Content = "取消", Width = 76, Height = 28, IsCancel = true, Style = tabStyle };
        var ok = new Button
        {
            Content = "使用",
            Width = 76,
            Height = 28,
            IsDefault = true,
            Margin = new Thickness(8, 0, 0, 0),
            Style = tabStyle,
            Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold,
        };
        bar.Children.Add(cancel);
        bar.Children.Add(ok);
        Grid.SetRow(bar, 2);
        root.Children.Add(bar);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 20,
                ShadowDepth = 3,
                Opacity = 0.18,
                Color = Colors.Black,
            },
        };

        string? result = null;
        cancel.Click += (_, _) => win.Close();
        ok.Click += (_, _) =>
        {
            result = list.SelectedIndex <= 0 ? "" : (string)list.SelectedItem;
            win.Close();
        };
        list.MouseDoubleClick += (_, _) =>
        {
            result = list.SelectedIndex <= 0 ? "" : (string)list.SelectedItem;
            win.Close();
        };
        win.ShowDialog();
        return result;
    }
}
