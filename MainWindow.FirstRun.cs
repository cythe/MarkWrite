using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace MarkWrite;

public partial class MainWindow
{
    /// <summary>
    /// 第一次启动时的引导：把图片存哪儿定下来（assets / 名字.assets / 固定目录）。
    /// 之后可以在「设置」里改，但日常不需要动，所以做成一次性引导。
    /// </summary>
    private void ShowImageStorageFirstRun()
    {
        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");

        var win = new Window
        {
            Title = "初始设置",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 540,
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

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new TextBlock
        {
            Text = "图片存在哪里？",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            Margin = new Thickness(0, 0, 0, 6),
        };
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var body = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        body.Children.Add(new TextBlock
        {
            Text = "粘贴或插入图片时会存到下面选的位置。以后想改可以在「设置」里改，一般不用动。",
            FontSize = 12,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });

        RadioButton Opt(string text, bool on)
        {
            var rb = new RadioButton
            {
                Content = text,
                IsChecked = on,
                Foreground = fgBrush,
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 0, 6),
            };
            body.Children.Add(rb);
            return rb;
        }

        var mode = string.IsNullOrEmpty(_settings.ImageStoreMode) ? "assets" : _settings.ImageStoreMode;
        var optAssets = Opt("笔记旁边的 assets/（推荐：多篇笔记共用）", mode == "assets");
        var optDoc = Opt("笔记旁边的「笔记名.assets/」（一篇一个目录，便于整体搬走）", mode == "doc-assets");
        var optFixed = Opt("固定目录（比如所有图片统一放一个文件夹）", mode == "fixed");

        var row = new Grid { Margin = new Thickness(20, 0, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pathBox = new TextBox
        {
            Text = _settings.ImageFixedPath ?? "",
            IsEnabled = mode == "fixed",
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
            IsEnabled = mode == "fixed",
            Style = (Style)FindResource("SideTab"),
        };
        Grid.SetColumn(pathBox, 0);
        Grid.SetColumn(browse, 1);
        row.Children.Add(pathBox);
        row.Children.Add(browse);
        body.Children.Add(row);

        optFixed.Checked += (_, _) => { pathBox.IsEnabled = true; browse.IsEnabled = true; };
        optAssets.Checked += (_, _) => { pathBox.IsEnabled = false; browse.IsEnabled = false; };
        optDoc.Checked += (_, _) => { pathBox.IsEnabled = false; browse.IsEnabled = false; };
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = "选择图片存放目录" };
            if (Directory.Exists(pathBox.Text)) dlg.InitialDirectory = pathBox.Text;
            if (dlg.ShowDialog() == true) pathBox.Text = dlg.FolderName;
        };

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var tabStyle = (Style)FindResource("SideTab");
        var ok = new Button
        {
            Content = "开始使用",
            Height = 28,
            Padding = new Thickness(14, 0, 14, 0),
            IsDefault = true,
            Style = tabStyle,
            Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold,
        };
        var later = new Button
        {
            Content = "以后再说",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true,
            Style = tabStyle,
        };
        bar.Children.Add(ok);
        bar.Children.Add(later);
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
                BlurRadius = 22,
                ShadowDepth = 3,
                Opacity = 0.20,
                Color = Colors.Black,
            },
        };

        ok.Click += (_, _) =>
        {
            _settings.ImageStoreMode = optDoc.IsChecked == true ? "doc-assets"
                : optFixed.IsChecked == true ? "fixed" : "assets";
            _settings.ImageFixedPath = string.IsNullOrWhiteSpace(pathBox.Text) ? null : pathBox.Text.Trim();
            if (_settings.ImageStoreMode == "fixed" && string.IsNullOrEmpty(_settings.ImageFixedPath))
            {
                Toast("选了固定目录但没指定路径，先用 assets/");
                _settings.ImageStoreMode = "assets";
            }
            _settings.FirstRunDone = true;
            _settings.Save();
            win.Close();
        };
        later.Click += (_, _) =>
        {
            // 先按默认走，下次启动再问一次
            _settings.ImageStoreMode = "assets";
            _settings.Save();
            win.Close();
        };
        win.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _settings.ImageStoreMode = "assets"; _settings.Save(); win.Close(); }
        };

        win.ShowDialog();
    }
}
