using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    /// <summary>
    /// 整理图片：左边列表，右边「压缩设置」面板（预览 + 画质 + 宽高 + 锁比例）。
    /// 压缩生成 &lt;名字&gt;-min.&lt;ext&gt;，写完把所有引用改过去。
    /// </summary>
    private async Task<bool> ShowImageAssetsAsync()
    {
        if (_current == null) { Toast("没有打开的文档"); return false; }
        var docPath = _current.FilePath;
        if (string.IsNullOrEmpty(docPath) || !File.Exists(docPath))
        {
            Toast("先保存这篇笔记，图片目录才有意义");
            return false;
        }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var subBrush = (Brush)FindResource("SubBg");
        var accentBrush = (Brush)FindResource("Accent");
        var tabStyle = (Style)FindResource("SideTab");
        var flatStyle = (Style)FindResource("FlatBtn");

        var win = new Window
        {
            Title = "整理图片",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 1060,
            Height = 660,
            MinWidth = 820,
            MinHeight = 480,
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

        /* ---------- 标题栏 ---------- */
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "整理图片",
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
            Style = flatStyle,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        Grid.SetColumn(closeBtn, 1);
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        /* ---------- 概况一行 ---------- */
        var infoText = new TextBlock
        {
            Foreground = mutedBrush,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 0, 14, 8),
        };
        Grid.SetRow(infoText, 1);
        root.Children.Add(infoText);

        /* ---------- 主体：左列表 / 右设置 ---------- */
        var main = new Grid { Margin = new Thickness(14, 0, 14, 10) };
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(372) });

        var listHost = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = subBrush,
            Content = listHost,
            Margin = new Thickness(0, 0, 10, 0),
        };
        Grid.SetColumn(scroll, 0);
        main.Children.Add(scroll);

        // ---- 右侧面板 ----
        var side = new StackPanel();
        var previewBorder = new Border
        {
            Height = 190,
            Background = subBrush,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            ToolTip = "点一下按 100% 查看（判断清晰度够不够）",
        };
        var previewGrid = new Grid();
        var previewImg = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(6) };
        var previewHint = new TextBlock
        {
            Text = "选一张图片看效果",
            Foreground = mutedBrush,
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // 对比：点一下换成原图，再点回压缩结果（压在右上角，不占版面）
        var compareChip = new Button
        {
            Content = "看原图",
            Style = (Style)FindResource("FlatBtn"),
            FontSize = 11,
            Padding = new Thickness(11, 4, 11, 4),
            MinWidth = 74,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 10, 0),
            Background = panelBrush,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Opacity = 0.95,
            ToolTip = "切换显示原图 / 压缩后的结果",
            Visibility = Visibility.Collapsed,
        };
        previewGrid.Children.Add(previewImg);
        previewGrid.Children.Add(previewHint);
        previewGrid.Children.Add(compareChip);
        previewBorder.Child = previewGrid;
        side.Children.Add(previewBorder);

        var origLine = new TextBlock { Foreground = mutedBrush, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 2) };
        var newLine = new TextBlock { Foreground = accentBrush, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 10) };
        side.Children.Add(origLine);
        side.Children.Add(newLine);

        // 画质
        var qRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        qRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        qRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        qRow.Children.Add(new TextBlock { Text = "画质", FontSize = 11.5, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var qSlider = new Slider
        {
            Minimum = 40,
            Maximum = 95,
            Value = Math.Clamp(_settings.ImageQuality, 40, 95),
            TickFrequency = 5,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(qSlider, 1);
        qRow.Children.Add(qSlider);
        var qValue = new TextBlock
        {
            Text = ((int)qSlider.Value).ToString(),
            FontSize = 11.5,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(qValue, 2);
        qRow.Children.Add(qValue);
        side.Children.Add(qRow);

        var qNote = new TextBlock
        {
            Text = "体积主要看尺寸；画质只管细节，40 也不至于糊。",
            FontSize = 10.5,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        };
        side.Children.Add(qNote);

        var qHint = new TextBlock
        {
            Text = "PNG（带透明通道）不吃画质，只按尺寸压",
            FontSize = 10.5,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
        };
        side.Children.Add(qHint);

        // 尺寸：宽 × 高 + 锁定比例
        // 宽 [  ]  🔗  高 [  ] —— 锁就夹在两个框中间，和图片软件的手感一致
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        sizeRow.Children.Add(new TextBlock { Text = "宽", FontSize = 11.5, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var wBox = new TextBox { Width = 64, Height = 24, FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        sizeRow.Children.Add(wBox);
        var lockBtn = new System.Windows.Controls.Primitives.ToggleButton
        {
            Content = "🔗",
            IsChecked = true,
            Height = 24,
            Width = 30,
            Margin = new Thickness(6, 0, 6, 0),
            ToolTip = "锁定比例：改一边另一边跟着算（点开就是不等比）",
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
        };
        sizeRow.Children.Add(lockBtn);
        sizeRow.Children.Add(new TextBlock { Text = "高", FontSize = 11.5, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        var hBox = new TextBox { Width = 64, Height = 24, FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        sizeRow.Children.Add(hBox);

        // 比例：在 100% 预览里看中 90%，回来在这填 90 就完事（宽高自动按 90% 算）
        sizeRow.Children.Add(new TextBlock { Text = "比例", FontSize = 11.5, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) });
        var pctBox = new TextBox { Width = 46, Height = 24, FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, ToolTip = "输入 90 回车 = 按原图 90% 缩放" };
        sizeRow.Children.Add(pctBox);
        sizeRow.Children.Add(new TextBlock { Text = "%", FontSize = 11.5, Foreground = mutedBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) });
        side.Children.Add(sizeRow);

        var sizeHint = new TextBlock
        {
            Text = "锁定比例时改任意一边，另一边按原图比例算；解锁后可填不同宽高（不等比拉伸）。",
            FontSize = 10.5,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
        side.Children.Add(sizeHint);

        var applyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        var compressOne = new Button
        {
            Content = "压缩这张", Height = 28, Padding = new Thickness(12, 0, 12, 0), Style = tabStyle,
            Foreground = accentBrush, FontWeight = FontWeights.SemiBold,
        };
        var compressMany = new Button
        {
            Content = "应用到选中的", Height = 28, Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0), Style = tabStyle, Foreground = mutedBrush,
        };
        applyRow.Children.Add(compressOne);
        applyRow.Children.Add(compressMany);
        side.Children.Add(applyRow);

        var sideHost = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = side,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Padding = new Thickness(12),
        };
        Grid.SetColumn(sideHost, 1);
        main.Children.Add(sideHost);

        Grid.SetRow(main, 2);
        root.Children.Add(main);

        /* ---------- 底部 ---------- */
        var footer = new Grid { Margin = new Thickness(14, 0, 14, 12) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var keepOriginal = new CheckBox
        {
            Content = "压缩后保留原图",
            IsChecked = true,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        var recycleBtn = new Button
        {
            Content = "打开回收站",
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            Style = flatStyle,
            Foreground = mutedBrush,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        recycleBtn.Click += (_, _) => ShellRecycle.OpenRecycleBin();
        bar.Children.Add(keepOriginal);
        bar.Children.Add(recycleBtn);
        footer.Children.Add(bar);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var deleteBtn = new Button { Content = "删除无引用的", Height = 28, Padding = new Thickness(12, 0, 12, 0), Style = tabStyle };
        var done = new Button { Content = "完成", Width = 76, Height = 28, Margin = new Thickness(8, 0, 0, 0), IsDefault = true, Style = tabStyle, Foreground = accentBrush, FontWeight = FontWeights.SemiBold };
        btns.Children.Add(deleteBtn);
        btns.Children.Add(done);
        Grid.SetColumn(btns, 1);
        footer.Children.Add(btns);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        var shell = new Grid();
        shell.Children.Add(new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        });

        /* ---------- 100% 看图遮罩（点预览框打开，看压缩后原尺寸够不够用） ---------- */
        // 看图遮罩跟着主题走，不用纯黑（和窗口其它地方不搭）
        var fullOverlay = new Border
        {
            Background = panelBrush,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Focusable = true,
        };
        var fullGrid = new Grid();
        fullGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        fullGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var fullBar = new Grid();
        fullBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fullBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fullBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fullInfo = new TextBlock
        {
            Foreground = fgBrush,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 10, 0),
        };
        // 缩放比例做成可编辑的小框：输入 90 回车，视图就按 90% 显示，先看个大概
        var zoomBox = new TextBox
        {
            Text = "100",
            Width = 46,
            Height = 22,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Foreground = fgBrush,
            Cursor = Cursors.IBeam,
        };
        var zoomPct = new TextBlock
        {
            Text = "%",
            Foreground = mutedBrush,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0),
        };
        // 顶栏落在 WindowChrome 的标题栏区域（CaptionHeight=44），默认只能拖窗口；
        // 缩放框要能点能输入，必须显式打开命中测试
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(zoomBox, true);

        // 缩放框不放标题栏（那块是拖拽区，容易点不到），挪到主视图左上角浮着
        var infoRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        infoRow.Children.Add(fullInfo);
        Grid.SetColumn(infoRow, 0);
        fullBar.Children.Add(infoRow);
        var fullClose = new Button
        {
            Content = "✕",
            Width = 38,
            Height = 28,
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)FindResource("FlatBtn"),
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(fullClose, 2);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(fullClose, true);
        fullBar.Children.Add(fullClose);
        Grid.SetRow(fullBar, 0);
        fullGrid.Children.Add(new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = lineBrush,
        });
        fullGrid.Children.Add(fullBar);

        // 画布：图片按自身像素尺寸摆放，靠 Transform 缩放/平移 —— 不靠滚动条，
        // 这样「抓手」才是把图拖着走，而不是滚动画布
        // 画布比面板再低一档色，图片边界看得出来；不抢图片本身的颜色判断
        var fullCanvas = new Canvas
        {
            ClipToBounds = true,
            Background = subBrush,
            Focusable = true,          // 回车后焦点要能落在画布上（否则会跑回缩放框）
            FocusVisualStyle = null,
        };
        var fullImg = new Image
        {
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(fullImg, BitmapScalingMode.NearestNeighbor);
        fullCanvas.Children.Add(fullImg);

        // 缩放浮层：贴在图片区左上角，改比例不用去标题栏找
        var zoomChip = new Border
        {
            Background = panelBrush,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5, 8, 5),
            Opacity = 0.94,
            Cursor = Cursors.Arrow,
        };
        var zoomRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        zoomRow.Children.Add(new TextBlock
        {
            Text = "缩放",
            FontSize = 11.5,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        zoomRow.Children.Add(zoomBox);
        zoomRow.Children.Add(zoomPct);
        zoomChip.Child = zoomRow;
        Canvas.SetLeft(zoomChip, 12);
        Canvas.SetTop(zoomChip, 12);
        fullCanvas.Children.Add(zoomChip);
        // 滚轮在浮层上就改比例，不要穿透去缩放画布
        zoomChip.PreviewMouseWheel += (_, e) => e.Handled = true;
        // 用 Canvas 绝对定位 + 改 Image 尺寸来做缩放/平移，位置好算也好调
        var imgPan = new TranslateTransform(0, 0);   // 只用于记录左上角坐标
        var fullZoom = 1.0;   // 1.0 = 100%（1 图素 = 1 物理像素）

        double DpiScale()
        {
            try
            {
                var s = VisualTreeHelper.GetDpi(fullCanvas).DpiScaleX;
                return s > 0 ? s : 1;
            }
            catch { return 1; }
        }

        /** 图片按「1 图素 = 1 物理像素」摆放：DIP 尺寸 = 像素 × zoom ÷ DPI 缩放 */
        double ImageDip(int pixels) => pixels * fullZoom / DpiScale();

        void PlaceImage()
        {
            // 对齐到物理像素：WPF 用 DIP，显示缩放不是 100% 时 1 DIP ≠ 1 硬件像素，
            // 位置落在半像素上会让位图被重采样（看着发虚）。这里按当前 DPI 吸附。
            var s = 1.0;
            try { s = VisualTreeHelper.GetDpi(fullCanvas).DpiScaleX; } catch { }
            if (s <= 0) s = 1;
            Canvas.SetLeft(fullImg, Math.Round(imgPan.X * s) / s);
            Canvas.SetTop(fullImg, Math.Round(imgPan.Y * s) / s);
        }
        Grid.SetRow(fullCanvas, 1);
        fullGrid.Children.Add(fullCanvas);

        // 提示放顶部条里：压在图片上会看不清（尤其浅色主题 + 深色图）
        var fullHint = new TextBlock
        {
            Text = "滚轮缩放　·　按住左键拖动图片　·　Esc 关闭",
            Foreground = mutedBrush,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        Grid.SetColumn(fullHint, 1);
        fullBar.Children.Add(fullHint);

        fullOverlay.Child = fullGrid;
        shell.Children.Add(fullOverlay);
        win.Content = shell;

        /* ================= 状态 ================= */
        var rows = new List<(Border El, CheckBox Box, AssetInfo Info)>();
        var scan = default(ImageAssets.ScanResult);
        AssetInfo? selected = null;
        var previewGen = 0;
        ImageSource? compressedBmp = null;   // 压缩结果（预览面板显示的那份）
        ImageSource? originalBmp = null;     // 原图（对比用，按需加载）
        var showOriginal = false;             // 预览面板当前显示原图？
        byte[]? lastBytes = null;      // 最近一次预览编码结果，供 100% 查看
        var curPct = 100.0;      // 尺寸比例的「真值」，切图时保留
        int lastW = 0, lastH = 0;
        var lastInfo = "";
        var suppressSync = false;

        var lockAspect = _settings.ImageLockAspect;
        qSlider.Value = Math.Clamp(_settings.ImageQuality, 40, 95);
        qValue.Text = ((int)qSlider.Value).ToString();
        lockBtn.IsChecked = lockAspect;

        bool TryNum(TextBox box, out int value) => int.TryParse(box.Text.Trim(), out value) && value > 0;

        void SyncSizeFrom(int srcW, int srcH, bool widthChanged)
        {
            if (lockAspect && srcW > 0 && srcH > 0)
            {
                suppressSync = true;
                try
                {
                    if (widthChanged && TryNum(wBox, out var w))
                        hBox.Text = Math.Max(1, (int)Math.Round((double)w * srcH / srcW)).ToString();
                    else if (!widthChanged && TryNum(hBox, out var h))
                        wBox.Text = Math.Max(1, (int)Math.Round((double)h * srcW / srcH)).ToString();
                }
                finally { suppressSync = false; }
            }
        }

        void Rebuild()
        {
            listHost.Children.Clear();
            rows.Clear();
            scan = ImageAssets.Scan(docPath, _folderRoot, _settings.ImageStoreMode);
            var items = scan.Items;

            var orphans = items.Count(i => i.Orphan);
            var totalSize = items.Sum(i => i.Size);
            infoText.Text =
                (scan.Shared
                    ? "图片目录 " + Path.GetFileName(scan.AssetDir) + "/（本目录 " + scan.ScannedFiles + " 篇笔记共用）"
                    : "图片目录 " + Path.GetFileName(scan.AssetDir) + "/（只属于这篇）")
                + "　共 " + items.Count + " 张 · " + FmtSize(totalSize)
                + (orphans > 0 ? "　无引用 " + orphans + " 张" : "");

            if (items.Count == 0)
            {
                listHost.Children.Add(new TextBlock
                {
                    Text = Directory.Exists(scan.AssetDir) ? "这个图片目录里没有图片" : "这篇笔记还没有图片目录",
                    Foreground = mutedBrush,
                    FontSize = 12,
                    Margin = new Thickness(12, 14, 12, 14),
                });
                SyncDeleteBtn();
                return;
            }

            foreach (var it in items)
            {
                var row = new Border
                {
                    Padding = new Thickness(8, 5, 8, 5),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var cb = new CheckBox
                {
                    IsChecked = it.Orphan || !it.Compressed,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                };
                g.Children.Add(cb);

                var stack = new StackPanel();
                var title = new TextBlock
                {
                    Text = Path.GetFileName(it.Path),
                    FontSize = 12.5,
                    Foreground = it.Orphan ? mutedBrush : fgBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var sub = new TextBlock
                {
                    Text = FmtSize(it.Size)
                        + (it.Width > 0 ? "　" + it.Width + "×" + it.Height : "")
                        + "　" + (it.Orphan ? "没有笔记引用" : "被 " + it.RefCount + " 处引用")
                        + (it.Compressed ? "　已压缩" : ""),
                    FontSize = 11,
                    Foreground = mutedBrush,
                };
                stack.Children.Add(title);
                stack.Children.Add(sub);
                Grid.SetColumn(stack, 1);
                g.Children.Add(stack);
                row.Child = g;

                row.MouseLeftButtonDown += (_, e) =>
                {
                    selected = it;
                    foreach (var r in rows) r.El.Background = r.Info == it ? (Brush)FindResource("HoverBg") : Brushes.Transparent;
                    FillPanel(it);
                    e.Handled = false;
                };
                cb.Checked += (_, _) => SyncDeleteBtn();
                cb.Unchecked += (_, _) => SyncDeleteBtn();

                listHost.Children.Add(row);
                rows.Add((row, cb, it));
            }
            SyncDeleteBtn();
        }

        void SyncDeleteBtn()
        {
            var picked = rows.Count(r => r.Info.Orphan && r.Box.IsChecked == true);
            deleteBtn.Content = picked > 0 ? "删除无引用的 " + picked + " 张" : "删除无引用的";
            deleteBtn.IsEnabled = picked > 0;
            var batch = rows.Count(r => r.Box.IsChecked == true && !r.Info.Compressed);
            compressMany.Content = batch > 0 ? "应用到选中的 " + batch + " 张" : "应用到选中的";
            compressMany.IsEnabled = batch > 0;
        }

        void FillPanel(AssetInfo it)
        {
            previewHint.Visibility = it.Width > 0 ? Visibility.Collapsed : Visibility.Visible;
            origLine.Text = "原图　" + it.Width + "×" + it.Height + "　" + FmtSize(it.Size) + "　" + Path.GetFileName(it.Path);
            pctBox.Text = ((int)Math.Round(curPct)).ToString();
            suppressSync = true;
            try
            {
                wBox.Text = it.Width > 0 ? Math.Max(1, (int)Math.Round(it.Width * curPct / 100.0)).ToString() : "";
                hBox.Text = it.Height > 0 ? Math.Max(1, (int)Math.Round(it.Height * curPct / 100.0)).ToString() : "";
            }
            finally { suppressSync = false; }
            qHint.Visibility = Visibility.Collapsed;   // 等预览编出来知道是不是 PNG 再决定
            showOriginal = false;
            compressedBmp = null;
            originalBmp = null;
            compareChip.Visibility = it.Compressed ? Visibility.Collapsed : Visibility.Visible;
            compareChip.Content = "看原图";
            compareChip.Foreground = mutedBrush;
            SchedulePreview();
        }

        /* ---- 预览（改参数后 250ms 编一次，只看结果不落盘） ---- */
        void SchedulePreview()
        {
            var it = selected;
            if (it == null) { previewImg.Source = null; newLine.Text = ""; return; }
            if (it.Compressed)
            {
                compressedBmp = LoadPreview(it.Path, 520);
                previewImg.Source = compressedBmp;
                compareChip.Visibility = Visibility.Collapsed;
                newLine.Text = "这张已经压缩过（-min）；要重新压就先取消勾选「压缩后保留原图」再处理原图。";
                try
                {
                    lastBytes = File.ReadAllBytes(it.Path);
                    lastW = it.Width;
                    lastH = it.Height;
                    lastInfo = Path.GetFileName(it.Path) + "　" + it.Width + "×" + it.Height + "　" + FmtSize(it.Size);
                }
                catch { lastBytes = null; }
                return;
            }
            var gen = ++previewGen;
            var w = TryNum(wBox, out var ww) ? ww : 0;
            var h = TryNum(hBox, out var hh) ? hh : 0;
            var q = (int)qSlider.Value;
            var path = it.Path;
            var origSize = it.Size;

            _ = Task.Delay(250).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(async () =>
            {
                if (gen != previewGen) return;
                newLine.Text = "正在算压缩结果…";
                var res = await Task.Run(() => ImageAssets.Preview(path, w, h, q));
                if (gen != previewGen) return;
                if (res == null) { newLine.Text = "这张图压不动（解码失败？）"; return; }
                qHint.Visibility = res.Ext == ".png" ? Visibility.Visible : Visibility.Collapsed;
                var ratio = origSize > 0 ? (double)res.Bytes.Length / origSize : 1;
                newLine.Text = "压缩后　" + res.Width + "×" + res.Height + "　" + FmtSize(res.Bytes.Length)
                    + "　（" + (ratio <= 1 ? "省 " + (int)Math.Round((1 - ratio) * 100) + "%" : "反而大 " + (int)Math.Round((ratio - 1) * 100) + "%") + "）";
                lastBytes = res.Bytes;
                lastW = res.Width;
                lastH = res.Height;
                lastInfo = Path.GetFileName(path) + "　" + res.Width + "×" + res.Height + "　" + FmtSize(res.Bytes.Length);
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.StreamSource = new MemoryStream(res.Bytes);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();
                    compressedBmp = bmp;
                    if (!showOriginal) previewImg.Source = bmp;
                }
                catch { }
            })));
        }

        /* ---- 压缩 ---- */
        async Task CompressAsync(List<AssetInfo> targets, bool batch)
        {
            if (targets.Count == 0) return;
            var keep = keepOriginal.IsChecked == true;
            var q = (int)qSlider.Value;
            var w = TryNum(wBox, out var ww) ? ww : 0;
            var h = TryNum(hBox, out var hh) ? hh : 0;
            var batchEdge = Math.Max(w, h);
            var renames = new List<(string Old, string New)>();

            var before = targets.Sum(t => t.Size);
            var after = 0L;
            var done = 0;
            var skipped = 0;
            var changedFiles = 0;
            var mdFiles = ImageAssets.MarkdownFilesFor(scan.AssetDir, scan.Shared, docPath);

            await Task.Run(() =>
            {
                foreach (var t in targets)
                {
                    var tw = w;
                    var th = h;
                    if (batch && batchEdge > 0 && t.Width > 0 && t.Height > 0)
                    {
                        // 批量时按「长边」等比缩，各自保持自己的比例
                        if (t.Width >= t.Height) { tw = batchEdge; th = Math.Max(1, (int)Math.Round((double)batchEdge * t.Height / t.Width)); }
                        else { th = batchEdge; tw = Math.Max(1, (int)Math.Round((double)batchEdge * t.Width / t.Height)); }
                    }
                    var (newPath, skip) = ImageAssets.Compress(t.Path, keep, q, tw, th);
                    if (skip) { skipped++; continue; }
                    if (newPath == null) continue;
                    done++;
                    try { after += new FileInfo(newPath).Length; } catch { }
                    var oldRel = t.Rel.Replace('\\', '/');
                    var newRel = Path.GetRelativePath(Path.GetDirectoryName(docPath!)!, newPath).Replace('\\', '/');
                    changedFiles += ImageAssets.RewriteReferences(mdFiles, oldRel, newRel);
                    renames.Add((oldRel, newRel));
                }
            });

            if (renames.Count > 0) ApplyImageRenamesToTabs(renames);
            Rebuild();
            if (selected != null)
            {
                var still = scan.Items.FirstOrDefault(i => i.Rel == selected!.Rel || i.Path == selected!.Path);
                if (still != null) FillPanel(still);
            }
            Toast("压缩 " + done + " 张：省 " + FmtSize(Math.Max(0, before - after))
                  + (skipped > 0 ? "；" + skipped + " 张已经够小，跳过" : "")
                  + (changedFiles > 0 ? "，改了 " + changedFiles + " 篇笔记的引用" : ""));
        }

        void CenterImage()
        {
            if (fullImg.Source is not BitmapSource src) return;
            var cw = fullCanvas.ActualWidth > 0 ? fullCanvas.ActualWidth : 900;
            var ch = fullCanvas.ActualHeight > 0 ? fullCanvas.ActualHeight : 500;
            imgPan.X = (cw - ImageDip(src.PixelWidth)) / 2;
            imgPan.Y = (ch - ImageDip(src.PixelHeight)) / 2;
            PlaceImage();
        }

        void ShowFull()
        {
            if (lastBytes == null) { Toast("还没有可看的压缩结果"); return; }
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = new MemoryStream(lastBytes);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                fullImg.Source = bmp;
                // 图片控件按自身像素尺寸摆放，1 图素 = 1 界面单位；缩放交给 ScaleTransform
                fullImg.Width = bmp.PixelWidth;
                fullImg.Height = bmp.PixelHeight;
                fullZoom = 1.0;
                ApplyFullZoom();
                fullOverlay.Visibility = Visibility.Visible;
                fullOverlay.UpdateLayout();
                CenterImage();
                fullOverlay.Focus();
            }
            catch { Toast("这张图打不开预览"); }
        }

        void ApplyFullZoom()
        {
            if (fullImg.Source is not BitmapSource src) return;
            // 尺寸跟着缩放走；100% 时 1 图素占 1 个物理像素（高 DPI 屏幕上要除以缩放比）
            fullImg.Width = Math.Max(1, ImageDip(src.PixelWidth));
            fullImg.Height = Math.Max(1, ImageDip(src.PixelHeight));
            PlaceImage();
            fullInfo.Text = lastInfo;
            if (!zoomBox.IsKeyboardFocusWithin)
                zoomBox.Text = ((int)Math.Round(fullZoom * 100)).ToString();
        }

        fullCanvas.SizeChanged += (_, _) =>
        {
            if (fullOverlay.Visibility == Visibility.Visible && fullZoom <= 1.0001) CenterImage();
        };

        // 滚轮缩放：以鼠标位置为锚点，缩放前后鼠标下那张图的同一点不动
        fullCanvas.PreviewMouseWheel += (_, e) =>
        {
            if (fullImg.Source is not BitmapSource src) return;
            var old = fullZoom;
            var next = Math.Clamp(old * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.05, 8.0);
            if (Math.Abs(next - old) < 0.0001) { e.Handled = true; return; }

            var p = e.GetPosition(fullCanvas);
            var s = DpiScale();
            var ix = (p.X - imgPan.X) * s / old;      // 鼠标下的图内坐标（图片像素）
            var iy = (p.Y - imgPan.Y) * s / old;
            fullZoom = next;
            ApplyFullZoom();
            imgPan.X = p.X - ix * next / s;
            imgPan.Y = p.Y - iy * next / s;
            PlaceImage();
            e.Handled = true;
        };

        // 左键拖动 = 抓手：按到哪儿，图就跟着手走到哪儿
        var panning = false;
        var panLast = default(Point);
        fullCanvas.Cursor = Cursors.Hand;
        fullCanvas.MouseLeftButtonDown += (_, e) =>
        {
            panning = true;
            panLast = e.GetPosition(fullCanvas);
            fullCanvas.Cursor = Cursors.ScrollAll;
            fullCanvas.CaptureMouse();
            e.Handled = true;
        };
        fullCanvas.MouseMove += (_, e) =>
        {
            if (!panning) return;
            var now = e.GetPosition(fullCanvas);
            imgPan.X += now.X - panLast.X;
            imgPan.Y += now.Y - panLast.Y;
            PlaceImage();
            panLast = now;
            e.Handled = true;
        };
        fullCanvas.MouseLeftButtonUp += (_, e) =>
        {
            if (!panning) return;
            panning = false;
            fullCanvas.Cursor = Cursors.Hand;
            fullCanvas.ReleaseMouseCapture();
            e.Handled = true;
        };
        fullCanvas.MouseLeave += (_, _) => { if (!panning) fullCanvas.Cursor = Cursors.Hand; };

        // 输入比例回车（或失焦）→ 以画布中心为锚点应用缩放
        void ApplyZoomFromBox()
        {
            var txt = (zoomBox.Text ?? "").Trim().TrimEnd('%', ' ');
            if (!double.TryParse(txt, out var pct) || pct <= 0) { zoomBox.Text = ((int)Math.Round(fullZoom * 100)).ToString(); return; }
            pct = Math.Clamp(pct, 5, 800);
            var cw = fullCanvas.ActualWidth > 0 ? fullCanvas.ActualWidth : 900;
            var ch = fullCanvas.ActualHeight > 0 ? fullCanvas.ActualHeight : 500;
            var s = DpiScale();
            var cx = (cw / 2 - imgPan.X) * s / fullZoom;   // 视口中心对应的图内坐标
            var cy = (ch / 2 - imgPan.Y) * s / fullZoom;
            fullZoom = pct / 100.0;
            ApplyFullZoom();
            imgPan.X = cw / 2 - cx * fullZoom / s;
            imgPan.Y = ch / 2 - cy * fullZoom / s;
            PlaceImage();
        }

        zoomBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            ApplyZoomFromBox();
            // 回车后把焦点从输入框里挪走（画布是 Focusable 的，能接住），
            // 否则光标一直留在框里，看着像没生效
            Keyboard.ClearFocus();
            fullCanvas.Focus();
            e.Handled = true;
        };
        zoomBox.LostKeyboardFocus += (_, _) => ApplyZoomFromBox();

        previewBorder.MouseLeftButtonUp += (_, _) => ShowFull();
        fullClose.Click += (_, _) => fullOverlay.Visibility = Visibility.Collapsed;
        fullOverlay.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == fullOverlay) fullOverlay.Visibility = Visibility.Collapsed; };
        win.PreviewKeyDown += (_, e) =>
        {
            // 遮罩开着时回车归缩放框/画布，别触发「完成」把窗口关掉
            if (e.Key == Key.Enter && fullOverlay.Visibility == Visibility.Visible && !zoomBox.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && fullOverlay.Visibility == Visibility.Visible)
            {
                fullOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        };

        /* ================= 事件 ================= */
        closeBtn.Click += (_, _) => win.Close();
        done.Click += (_, _) => win.Close();

        qSlider.ValueChanged += (_, _) =>
        {
            var quality = (int)qSlider.Value;
            qValue.Text = quality.ToString();
            _settings.ImageQuality = quality;
            _settings.Save();
            SchedulePreview();
        };

        lockBtn.Click += (_, _) =>
        {
            lockAspect = lockBtn.IsChecked == true;
            _settings.ImageLockAspect = lockAspect;
            _settings.Save();
            if (lockAspect && selected is { Width: > 0, Height: > 0 } s2)
                SyncSizeFrom(s2.Width, s2.Height, true);
            SchedulePreview();
        };

        wBox.TextChanged += (_, _) =>
        {
            if (suppressSync) return;
            if (selected is { Width: > 0, Height: > 0 } s3) SyncSizeFrom(s3.Width, s3.Height, true);
            if (selected is { Width: > 0 } and var sw && TryNum(wBox, out var curW))
            {
                curPct = Math.Max(1, Math.Round(curW * 100.0 / sw.Width));
                pctBox.Text = ((int)curPct).ToString();
            }
            SchedulePreview();
        };
        hBox.TextChanged += (_, _) =>
        {
            if (suppressSync) return;
            if (selected is { Width: > 0, Height: > 0 } s3) SyncSizeFrom(s3.Width, s3.Height, false);
            SchedulePreview();
        };

        compareChip.Click += (_, e) =>
        {
            e.Handled = true;
            if (selected == null) return;
            if (!showOriginal)
            {
                originalBmp ??= LoadPreview(selected.Path, 900);
                if (originalBmp == null) { Toast("原图读不出来"); return; }
                previewImg.Source = originalBmp;
                showOriginal = true;
                compareChip.Content = "看压缩后";
                compareChip.Foreground = accentBrush;
            }
            else
            {
                previewImg.Source = compressedBmp;
                showOriginal = false;
                compareChip.Content = "看原图";
                compareChip.Foreground = mutedBrush;
            }
        };

        void ApplyPercent()
        {
            var txt = (pctBox.Text ?? "").Trim().TrimEnd('%', ' ');
            if (!double.TryParse(txt, out var pct) || pct <= 0 || pct > 1000)
            {
                pctBox.Text = "100";
                return;
            }
            if (selected is not { Width: > 0, Height: > 0 } s4) return;
            curPct = pct;
            suppressSync = true;
            try
            {
                wBox.Text = Math.Max(1, (int)Math.Round(s4.Width * pct / 100.0)).ToString();
                hBox.Text = Math.Max(1, (int)Math.Round(s4.Height * pct / 100.0)).ToString();
            }
            finally { suppressSync = false; }
            SchedulePreview();
        }

        pctBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            ApplyPercent();
            wBox.Focus();
            e.Handled = true;
        };
        pctBox.LostKeyboardFocus += (_, _) => ApplyPercent();

        compressOne.Click += async (_, _) =>
        {
            if (selected == null) { Toast("先在左边选一张图"); return; }
            if (selected.Compressed) { Toast("这张已经压过了"); return; }
            await CompressAsync(new List<AssetInfo> { selected }, false);
        };

        compressMany.Click += async (_, _) =>
        {
            var targets = rows.Where(r => r.Box.IsChecked == true && !r.Info.Compressed).Select(r => r.Info).ToList();
            if (targets.Count == 0) { Toast("没有勾选要压缩的图片"); return; }
            await CompressAsync(targets, true);
        };

        deleteBtn.Click += (_, _) =>
        {
            var orphans = rows.Where(r => r.Info.Orphan && r.Box.IsChecked == true).Select(r => r.Info.Path).ToList();
            if (orphans.Count == 0) return;
            var pick = AskDialog("删除无引用的图片",
                "这 " + orphans.Count + " 张图片没有任何笔记引用（" + FmtSize(orphans.Sum(p => new FileInfo(p).Length)) + "）：" + Environment.NewLine + Environment.NewLine +
                string.Join(Environment.NewLine, orphans.Take(8).Select(Path.GetFileName)) +
                (orphans.Count > 8 ? Environment.NewLine + "……" : "") + Environment.NewLine + Environment.NewLine +
                "会移到 Windows 回收站，可以还原。",
                new[] { "取消", "删除" }, 0, 0);
            if (pick != 1) return;
            var n = ImageAssets.DeleteOrphans(orphans);
            Rebuild();
            Toast("已删除 " + n + " 张，都在系统回收站里，可以还原");
        };

        Rebuild();
        var first = scan.Items.FirstOrDefault(i => !i.Compressed) ?? scan.Items.FirstOrDefault();
        if (first != null)
        {
            selected = first;
            foreach (var r in rows) r.El.Background = r.Info == first ? (Brush)FindResource("HoverBg") : Brushes.Transparent;
            FillPanel(first);
        }

        win.ShowDialog();
        await Task.CompletedTask;
        return true;
    }

    /// <summary>读一张图做界面预览（限宽解码，别把 9MB 的原图整个解码进内存）</summary>
    private static ImageSource? LoadPreview(string path, int decodeWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(Path.GetFullPath(path));
            bmp.DecodePixelWidth = decodeWidth;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>
    /// 图片改名后同步所有打开标签的内存内容（磁盘已经改过）。
    /// 只改内存不重载 —— 不会丢未保存的修改，下次保存写出去的也是新路径。
    /// </summary>
    private void ApplyImageRenamesToTabs(List<(string Old, string New)> renames)
    {
        if (renames.Count == 0) return;
        var touchedCurrent = false;
        foreach (var tab in _tabs)
        {
            if (string.IsNullOrEmpty(tab.Content)) continue;
            var text = tab.Content;
            var next = text;
            foreach (var (oldRel, newRel) in renames)
            {
                next = next.Replace(oldRel, newRel);
                next = next.Replace(oldRel.Replace("/", "\\"), newRel);
            }
            if (next == text) continue;
            tab.Content = next;
            if (tab == _current) touchedCurrent = true;
        }
        if (touchedCurrent && _current != null && ReferenceEquals(_editorTab, _current))
            LoadTabIntoEditor(_current);
    }
}
