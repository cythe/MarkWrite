using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MarkWrite;

public partial class MainWindow
{
    /* ===================== 主题化对话框（替代系统 MessageBox） ===================== */

    /// <summary>
    /// 自绘确认框。buttons 从右往左排（最后一个是最右边的默认按钮）。
    /// 返回被点按钮的下标；Esc / 关闭 = cancelIndex。
    /// </summary>
    private int AskDialog(string title, string message,
        string[] buttons, int defaultIndex = 0, int cancelIndex = 0)
    {
        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");

        var win = new Window
        {
            Title = title,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 480,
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
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fgBrush,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var body = new TextBlock
        {
            Text = message,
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
        var result = cancelIndex;
        var made = new Button[buttons.Length];
        for (int i = 0; i < buttons.Length; i++)
        {
            var idx = i;
            var primary = i == defaultIndex;
            var b = new Button
            {
                Content = buttons[i],
                Height = 28,
                MinWidth = 76,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = primary,
                IsCancel = i == cancelIndex,
                Style = tabStyle,
            };
            if (primary)
            {
                b.Foreground = (Brush)FindResource("Accent");
                b.FontWeight = FontWeights.SemiBold;
            }
            b.Click += (_, _) => { result = idx; win.Close(); };
            made[i] = b;
            bar.Children.Add(b);
        }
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
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) { result = cancelIndex; win.Close(); } };

        win.ShowDialog();
        return result;
    }

    /// <summary>自绘提示框（只有一个「知道了」）</summary>
    private void InfoDialog(string title, string message, string okText = "知道了")
        => AskDialog(title, message, new[] { okText }, 0, 0);
}
