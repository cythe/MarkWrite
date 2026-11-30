using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MarkWrite.Models;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    private Window? _templateWindow;

    /// <summary>默认模板的正文（没设模板返回 null）</summary>
    private string? DefaultTemplateText(out DateTime now)
    {
        now = DateTime.Now;
        var id = _settings.DefaultTemplate;
        var body = TemplateStore.Read(id);
        return body;
    }

    /// <summary>
    /// 新建一篇（套用模板）：内容直接建出来，标题先用「未命名」，等第一次保存再定文件名。
    /// {{cursor}} 的位置会在加载后设过去。
    /// </summary>
    private void NewNoteFromTemplate(string? templateId, string? forcedTitle = null)
    {
        var now = DateTime.Now;
        var body = TemplateStore.Read(templateId);
        // 模板里的 {{title}}：优先用显式标题，否则用模板名（比如「日记」），最后才「未命名」
        var title = forcedTitle ?? TemplateStore.TemplateName(templateId) ?? "未命名";

        if (body == null)
        {
            CreateNewTab();
            return;
        }

        var text = TemplateStore.Apply(body, title, null, now, out var cursor);
        var tab = new DocTab
        {
            Content = text,
            Dirty = true,               // 有模板内容，先算未保存
        };
        _tabs.Add(tab);
        _current = tab;
        LoadTabIntoEditor(tab);
        RebuildTabStrip();
        UpdateChrome();

        if (cursor >= 0)
        {
            var pos = cursor;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Send(new { cmd = "setCursor", pos });
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>模板选择窗口：内置几套 + 用户模板目录里的 .md</summary>
    private void ShowTemplatePicker()
    {
        if (_templateWindow != null) { _templateWindow.Activate(); return; }

        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var accentBrush = (Brush)FindResource("Accent");

        var win = new Window
        {
            Title = "从模板新建",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 560,
            Height = 520,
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

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "从模板新建",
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

        var status = new TextBlock
        {
            Text = "模板目录：" + TemplateStore.Dir + "   ·   放 .md 进去就会出现在这里",
            FontSize = 11,
            Foreground = mutedBrush,
            Margin = new Thickness(15, 0, 14, 8),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetRow(status, 1);
        layout.Children.Add(status);

        var list = new ListBox
        {
            Margin = new Thickness(14, 0, 14, 8),
            Style = (Style)FindResource("PickerList"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        list.ItemTemplate = null;
        Grid.SetRow(list, 2);
        layout.Children.Add(list);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 14, 12),
        };
        var openDir = new Button
        {
            Content = "打开模板文件夹",
            Height = 28,
            Padding = new Thickness(12, 0, 12, 0),
            Style = (Style)FindResource("SideTab"),
        };
        var create = new Button
        {
            Content = "新建",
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
        footer.Children.Add(openDir);
        footer.Children.Add(create);
        footer.Children.Add(cancel);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = layout,
        };

        var items = TemplateStore.List();
        foreach (var t in items)
        {
            var row = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(new TextBlock { Text = t.Title, FontSize = 12.5, Foreground = fgBrush });
            top.Children.Add(new TextBlock
            {
                Text = "   " + (t.Builtin ? "内置" : "自定义"),
                FontSize = 11,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(top);
            row.Children.Add(new TextBlock
            {
                Text = t.Description,
                FontSize = 11,
                Foreground = mutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            list.Items.Add(new ListBoxItem { Content = row, Tag = t });
        }
        if (list.Items.Count > 0) list.SelectedIndex = 0;

        void Pick()
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not TemplateInfo t) return;
            win.Close();
            NewNoteFromTemplate(t.Id);
        }

        create.Click += (_, _) => Pick();
        cancel.Click += (_, _) => win.Close();
        closeBtn.Click += (_, _) => win.Close();
        list.MouseDoubleClick += (_, _) => Pick();
        openDir.Click += (_, _) =>
        {
            TemplateStore.EnsureDir();
            try { Process.Start(new ProcessStartInfo("explorer.exe", TemplateStore.Dir) { UseShellExecute = true }); } catch { }
        };
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Closed += (_, _) => _templateWindow = null;

        _templateWindow = win;
        win.ShowDialog();
    }

    /// <summary>设置里选「默认模板」：可以选「不使用模板」</summary>
    private void ShowDefaultTemplatePicker()
    {
        var panelBrush = (Brush)FindResource("PanelBg");
        var lineBrush = (Brush)FindResource("Line");
        var fgBrush = (Brush)FindResource("Fg");
        var mutedBrush = (Brush)FindResource("FgMuted");
        var accentBrush = (Brush)FindResource("Accent");

        var win = new Window
        {
            Title = "默认模板",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 460,
            Height = 420,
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

        layout.Children.Add(new TextBlock
        {
            Text = "新建笔记（Ctrl+N）默认套哪个模板？",
            FontSize = 12.5,
            Foreground = fgBrush,
            Margin = new Thickness(2, 0, 0, 10),
        });

        var list = new ListBox
        {
            Style = (Style)FindResource("PickerList"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        list.ItemTemplate = null;
        Grid.SetRow(list, 1);
        layout.Children.Add(list);

        list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = "不使用模板（空白）", FontSize = 12.5, Foreground = fgBrush }, Tag = "" });
        foreach (var t in TemplateStore.List())
        {
            var row = new StackPanel();
            row.Children.Add(new TextBlock { Text = t.Title, FontSize = 12.5, Foreground = fgBrush });
            row.Children.Add(new TextBlock { Text = t.Description, FontSize = 11, Foreground = mutedBrush });
            list.Items.Add(new ListBoxItem { Content = row, Tag = t.Id });
        }

        // 选中当前值
        var cur = _settings.DefaultTemplate ?? "";
        for (var i = 0; i < list.Items.Count; i++)
        {
            if ((list.Items[i] as ListBoxItem)?.Tag as string == cur) { list.SelectedIndex = i; break; }
        }
        if (list.SelectedIndex < 0) list.SelectedIndex = 0;

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        var ok = new Button
        {
            Content = "好",
            Width = 76,
            Height = 28,
            IsDefault = true,
            Style = (Style)FindResource("SideTab"),
            Foreground = accentBrush,
            FontWeight = FontWeights.SemiBold,
        };
        var cancel = new Button
        {
            Content = "取消",
            Width = 76,
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true,
            Style = (Style)FindResource("SideTab"),
        };
        bar.Children.Add(ok);
        bar.Children.Add(cancel);
        Grid.SetRow(bar, 2);
        layout.Children.Add(bar);

        win.Content = new Border
        {
            BorderBrush = lineBrush,
            BorderThickness = new Thickness(1),
            Background = panelBrush,
            Child = layout,
        };

        ok.Click += (_, _) =>
        {
            _settings.DefaultTemplate = (list.SelectedItem as ListBoxItem)?.Tag as string;
            _settings.Save();
            Toast(string.IsNullOrEmpty(_settings.DefaultTemplate)
                ? "新建笔记用空白"
                : "新建笔记套用：" + (TemplateStore.TemplateName(_settings.DefaultTemplate!) ?? "模板"));
            win.Close();
        };
        cancel.Click += (_, _) => win.Close();
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.ShowDialog();
    }
}
