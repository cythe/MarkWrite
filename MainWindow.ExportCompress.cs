using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    /// <summary>超过这个体积的图片，导出 HTML 前会问一句要不要压缩</summary>
    private const long CompressThresholdBytes = 2 * 1024 * 1024;

    private static string FmtSize(long bytes) =>
        bytes >= 1024 * 1024 ? (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB"
        : bytes >= 1024 ? (bytes / 1024.0).ToString("0") + " KB"
        : bytes + " B";

    /// <summary>
    /// 导出前处理大图：列出所有超过 2MB 的图片，给个质量滑杆和实时预览，
    /// 用户确认后返回「路径 → data URI」；返回 null 表示取消导出。
    /// </summary>
    private async Task<Dictionary<string, ImageCompress.Result>?> AskCompressLargeImagesAsync(List<string> paths)
    {
        var items = new List<(string Path, long Size, int W, int H)>();
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(p)) continue;
                var len = new FileInfo(p).Length;
                if (len <= CompressThresholdBytes) continue;
                var (w, h) = ImageCompress.SizeOf(p);
                items.Add((p, len, w, h));
            }
            catch { }
        }
        if (items.Count == 0) return new Dictionary<string, ImageCompress.Result>(StringComparer.OrdinalIgnoreCase);

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");

        var win = new Window
        {
            Title = "导出前压缩图片",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 900,
            Height = 620,
            MinWidth = 700,
            MinHeight = 440,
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

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "导出前压缩图片",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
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

        var body = new Grid { Margin = new Thickness(14, 0, 14, 10) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel();
        left.Children.Add(new TextBlock
        {
            Text = items.Count + " 张图片超过 " + FmtSize(CompressThresholdBytes) + "，导出成单文件会很臃肿",
            Foreground = mutedBrush,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
        var list = new ListBox
        {
            Style = (Style)FindResource("PickerList"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = subBrush,
        };
        list.ItemTemplate = null;
        foreach (var it in items)
        {
            var row = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
            row.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(it.Path),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(new TextBlock
            {
                Text = FmtSize(it.Size) + "  ·  " + it.W + "×" + it.H,
                FontSize = 11,
                Foreground = mutedBrush,
            });
            list.Items.Add(row);
        }
        left.Children.Add(list);
        Grid.SetColumn(left, 0);
        body.Children.Add(left);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var previewBox = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = subBrush,
            Child = new TextBlock
            {
                Text = "选择左边的图片看压缩效果",
                Foreground = mutedBrush,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetRow(previewBox, 0);
        right.Children.Add(previewBox);

        var info = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var infoText = new TextBlock { Foreground = fgBrush, FontSize = 12 };
        var qualityRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        qualityRow.Children.Add(new TextBlock { Text = "质量", Foreground = mutedBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var slider = new Slider { Minimum = 40, Maximum = 95, Value = 85, Width = 240, VerticalAlignment = VerticalAlignment.Center };
        var qualityLabel = new TextBlock { Foreground = mutedBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        qualityRow.Children.Add(slider);
        qualityRow.Children.Add(qualityLabel);
        info.Children.Add(infoText);
        info.Children.Add(qualityRow);
        Grid.SetRow(info, 1);
        right.Children.Add(info);

        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var footer = new Grid { Margin = new Thickness(14, 0, 14, 12) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hint = new TextBlock
        {
            Text = "压缩只影响导出的 HTML，磁盘上的原图不动。",
            Foreground = mutedBrush,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        footer.Children.Add(hint);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var tabStyle = (Style)FindResource("SideTab");
        var cancel = new Button { Content = "取消导出", Width = 88, Height = 28, IsCancel = true, Style = tabStyle };
        var keep = new Button { Content = "全部用原图", Width = 96, Height = 28, Margin = new Thickness(8, 0, 0, 0), Style = tabStyle };
        var accept = new Button
        {
            Content = "用压缩后的图",
            Width = 110,
            Height = 28,
            IsDefault = true,
            Margin = new Thickness(8, 0, 0, 0),
            Style = tabStyle,
            Foreground = (Brush)FindResource("Accent"),
            FontWeight = FontWeights.SemiBold,
        };
        btns.Children.Add(cancel);
        btns.Children.Add(keep);
        btns.Children.Add(accept);
        Grid.SetColumn(btns, 1);
        footer.Children.Add(btns);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        };

        Dictionary<string, ImageCompress.Result>? result = null;
        var previewing = 0;

        async Task PreviewAsync()
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= items.Count) return;
            var it = items[list.SelectedIndex];
            var q = (int)slider.Value;
            qualityLabel.Text = q.ToString();
            var seq = ++previewing;

            var res = await Task.Run(() => ImageCompress.Compress(it.Path, 1_500_000, q));
            if (seq != previewing || res == null) return;

            try
            {
                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(res.Bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                }
                previewBox.Child = new Image { Source = bmp, Stretch = Stretch.Uniform, Margin = new Thickness(6) };
                var saved = 100.0 * (1 - (double)res.Bytes.Length / it.Size);
                infoText.Text = FmtSize(it.Size) + "  →  " + FmtSize(res.Bytes.Length)
                              + "（省 " + saved.ToString("0") + "%）  ·  " + res.Width + "×" + res.Height;
            }
            catch { }
        }

        list.SelectionChanged += async (_, _) => await PreviewAsync();
        slider.ValueChanged += async (_, _) => await PreviewAsync();
        if (items.Count > 0) list.SelectedIndex = 0;

        closeBtn.Click += (_, _) => win.Close();
        cancel.Click += (_, _) => win.Close();
        keep.Click += (_, _) => { result = new Dictionary<string, ImageCompress.Result>(StringComparer.OrdinalIgnoreCase); win.Close(); };
        accept.Click += async (_, _) =>
        {
            var q = (int)slider.Value;
            var map = new Dictionary<string, ImageCompress.Result>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                var res = await Task.Run(() => ImageCompress.Compress(it.Path, 1_500_000, q));
                if (res == null) continue;
                map[it.Path] = res;
            }
            result = map;
            win.Close();
        };

        win.Owner = this;
        win.ShowDialog();
        await Task.CompletedTask;
        return result;
    }
}
