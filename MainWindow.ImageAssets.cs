using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    /// <summary>整理图片：列表 + 压缩选中 + 删除无引用。压缩生成 &lt;名字&gt;-min.&lt;ext&gt;。</summary>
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

        var win = new Window
        {
            Title = "整理图片",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 880,
            Height = 600,
            MinWidth = 640,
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
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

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
            Style = (Style)FindResource("FlatBtn"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        Grid.SetColumn(closeBtn, 1);
        header.Children.Add(closeBtn);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var infoText = new TextBlock
        {
            Foreground = mutedBrush,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 0, 14, 8),
        };
        Grid.SetRow(infoText, 1);
        root.Children.Add(infoText);

        var listHost = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = subBrush,
            Margin = new Thickness(14, 0, 14, 10),
            Content = listHost,
        };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        var footer = new StackPanel { Margin = new Thickness(14, 0, 14, 12) };

        // ---- 压缩参数：画质 + 长边 ----
        var optRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var segStyle = (Style)FindResource("SideTab");
        Brush AccentBrush() => (Brush)FindResource("Accent");

        var qualityBtns = new List<(Button Btn, int Quality)>();
        var edgeBtns = new List<(Button Btn, int Edge)>();

        void PaintSegments()
        {
            foreach (var (b, q) in qualityBtns)
            {
                var on = _settings.ImageQuality == q;
                b.Foreground = on ? AccentBrush() : mutedBrush;
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                b.Opacity = on ? 1 : 0.85;
            }
            foreach (var (b, e) in edgeBtns)
            {
                var on = _settings.ImageMaxEdge == e;
                b.Foreground = on ? AccentBrush() : mutedBrush;
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                b.Opacity = on ? 1 : 0.85;
            }
        }

        Button Seg(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 2, 0),
                Style = segStyle,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            b.Click += (_, _) => { onClick(); PaintSegments(); _settings.Save(); };
            return b;
        }

        optRow.Children.Add(new TextBlock
        {
            Text = "画质",
            Foreground = mutedBrush,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        foreach (var (label, q) in new[] { ("标准 82", 82), ("高 92", 92), ("更小 72", 72) })
        {
            var btn = Seg(label, () => _settings.ImageQuality = q);
            qualityBtns.Add((btn, q));
            optRow.Children.Add(btn);
        }
        optRow.Children.Add(new TextBlock
        {
            Text = "   长边",
            Foreground = mutedBrush,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        foreach (var (label, e) in new[] { ("不缩放", 0), ("1600", 1600), ("2200", 2200), ("3000", 3000) })
        {
            var btn = Seg(label, () => _settings.ImageMaxEdge = e);
            edgeBtns.Add((btn, e));
            optRow.Children.Add(btn);
        }
        PaintSegments();
        footer.Children.Add(optRow);

        var barRow = new Grid();
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var keepOriginal = new CheckBox
        {
            Content = "压缩后保留原图",
            IsChecked = true,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        bar.Children.Add(keepOriginal);

        // 删掉的图都在系统回收站里，给个直达入口比写一行提示有用
        var recycleBtn = new Button
        {
            Content = "打开回收站",
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            Style = (Style)FindResource("FlatBtn"),
            Foreground = mutedBrush,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        recycleBtn.Click += (_, _) => ShellRecycle.OpenRecycleBin();
        bar.Children.Add(recycleBtn);
        barRow.Children.Add(bar);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var tabStyle = (Style)FindResource("SideTab");
        var compressBtn = new Button { Content = "压缩选中的", Height = 28, Padding = new Thickness(12, 0, 12, 0), Style = tabStyle };
        var deleteBtn = new Button { Content = "删除无引用的", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), Style = tabStyle };
        var done = new Button { Content = "完成", Width = 76, Height = 28, Margin = new Thickness(8, 0, 0, 0), IsDefault = true, Style = tabStyle, Foreground = (Brush)FindResource("Accent"), FontWeight = FontWeights.SemiBold };
        btns.Children.Add(compressBtn);
        btns.Children.Add(deleteBtn);
        btns.Children.Add(done);
        Grid.SetColumn(btns, 1);
        barRow.Children.Add(btns);
        footer.Children.Add(barRow);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = root,
        };

        var checks = new List<(CheckBox Box, AssetInfo Info)>();
        var scan = default(ImageAssets.ScanResult);

        void Rebuild()
        {
            listHost.Children.Clear();
            checks.Clear();
            scan = ImageAssets.Scan(docPath, _folderRoot, _settings.ImageStoreMode);
            var items = scan.Items;

            var orphans = items.Count(i => i.Orphan);
            var totalSize = items.Sum(i => i.Size);
            var compressed = items.Count(i => i.Compressed);
            infoText.Text =
                (scan.Shared
                    ? "图片目录 " + Path.GetFileName(scan.AssetDir) + "/（本目录 " + scan.ScannedFiles + " 篇笔记共用）"
                    : "图片目录 " + Path.GetFileName(scan.AssetDir) + "/（只属于这篇）")
                + "　共 " + items.Count + " 张 · " + FmtSize(totalSize)
                + (orphans > 0 ? "　无引用 " + orphans + " 张" : "")
                + (compressed > 0 ? "　已压缩 " + compressed + " 张" : "");

            deleteBtn.Content = orphans > 0 ? "删除无引用的 " + orphans + " 张" : "删除无引用的";
            deleteBtn.IsEnabled = orphans > 0;
            compressBtn.IsEnabled = items.Any(i => !i.Compressed && !i.Orphan);

            if (items.Count == 0)
            {
                listHost.Children.Add(new TextBlock
                {
                    Text = scan.AssetDir != "" && Directory.Exists(scan.AssetDir) ? "这个图片目录里没有图片" : "这篇笔记还没有图片目录",
                    Foreground = mutedBrush,
                    FontSize = 12,
                    Margin = new Thickness(12, 14, 12, 14),
                });
                return;
            }

            void SyncDeleteBtn()
            {
                var picked = checks.Count(c => c.Info.Orphan && c.Box.IsChecked == true);
                deleteBtn.Content = picked > 0 ? "删除无引用的 " + picked + " 张" : "删除无引用的";
                deleteBtn.IsEnabled = picked > 0;
            }

            foreach (var it in items)
            {
                var row = new Grid { Margin = new Thickness(10, 5, 10, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // 无引用的也能勾：默认全勾，「删除无引用的」只删勾上的，留一张当备份也做得到
                var cb = new CheckBox
                {
                    IsChecked = it.Orphan || !it.Compressed,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                };
                row.Children.Add(cb);
                checks.Add((cb, it));
                cb.Checked += (_, _) => SyncDeleteBtn();
                cb.Unchecked += (_, _) => SyncDeleteBtn();

                var name = new StackPanel();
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
                name.Children.Add(title);
                name.Children.Add(sub);
                Grid.SetColumn(name, 1);
                row.Children.Add(name);

                listHost.Children.Add(row);
            }
            SyncDeleteBtn();
        }

        Rebuild();

        closeBtn.Click += (_, _) => win.Close();
        done.Click += (_, _) => win.Close();

        compressBtn.Click += async (_, _) =>
        {
            var targets = checks.Where(c => c.Box.IsChecked == true && !c.Info.Compressed && !c.Info.Orphan).Select(c => c.Info).ToList();
            if (targets.Count == 0) { Toast("没有勾选要压缩的图片"); return; }
            var keep = keepOriginal.IsChecked == true;
            var quality = _settings.ImageQuality;
            var edge = _settings.ImageMaxEdge;
            compressBtn.IsEnabled = false;
            var savedBefore = targets.Sum(t => t.Size);
            var savedAfter = 0L;
            var changedFiles = 0;
            var mdFiles = ImageAssets.MarkdownFilesFor(scan.AssetDir, scan.Shared, docPath);
            var doneCount = 0;
            var skippedCount = 0;
            var renames = new List<(string Old, string New)>();

            await Task.Run(() =>
            {
                foreach (var t in targets)
                {
                    var (newPath, skipped) = ImageAssets.Compress(t.Path, keep, quality, edge);
                    if (skipped) { skippedCount++; continue; }
                    if (newPath == null) continue;
                    doneCount++;
                    try { savedAfter += new FileInfo(newPath).Length; } catch { }
                    var oldRel = t.Rel.Replace('\\', '/');
                    var newRel = Path.GetRelativePath(Path.GetDirectoryName(docPath!)!, newPath).Replace('\\', '/');
                    changedFiles += ImageAssets.RewriteReferences(mdFiles, oldRel, newRel);
                    renames.Add((oldRel, newRel));
                }
            });

            // 打开着的标签也要跟着改内存里的内容：否则它们下次保存会把磁盘上刚改好的引用覆盖回旧路径
            if (renames.Count > 0) ApplyImageRenamesToTabs(renames);

            Rebuild();
            compressBtn.IsEnabled = true;
            Toast("压缩 " + doneCount + " 张：省 " + FmtSize(Math.Max(0, savedBefore - savedAfter))
                  + (skippedCount > 0 ? "；" + skippedCount + " 张已经够小，跳过" : "")
                  + (changedFiles > 0 ? "，改了 " + changedFiles + " 篇笔记的引用" : ""));
        };

        deleteBtn.Click += (_, _) =>
        {
            var orphans = checks.Where(c => c.Info.Orphan && c.Box.IsChecked == true).Select(c => c.Info.Path).ToList();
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

        win.ShowDialog();
        await Task.CompletedTask;
        return true;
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
