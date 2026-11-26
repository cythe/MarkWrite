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
            Width = 520,
            Height = 520,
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
}
