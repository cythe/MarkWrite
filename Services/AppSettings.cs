using System.IO;
using System.Text.Json;

namespace MarkWrite.Services;

public class AppSettings
{
    public string Theme { get; set; } = "github";
    public double FontSize { get; set; } = 16;
    /// <summary>正文字体族名；null/空表示用主题自带的正文族</summary>
    public string? BookFont { get; set; }
    /// <summary>代码与源码字体族名；null/空表示用主题自带的等宽族</summary>
    public string? CodeFont { get; set; }
    public int PageWidth { get; set; } = 880;
    public double SidebarWidth { get; set; } = 260;
    public bool SidebarVisible { get; set; } = true;
    public string SidebarMode { get; set; } = "files";
    public string? LastFolder { get; set; }
    public double WindowWidth { get; set; } = 1200;
    public double WindowHeight { get; set; } = 780;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
    public List<string> RecentFiles { get; set; } = new();
    /// <summary>最近打开过的目录（侧栏底部小栏里的"最近使用的目录"）</summary>
    public List<string> RecentFolders { get; set; } = new();

    /// <summary>每个文件保留多少份历史版本（&lt;=0 表示不限）</summary>
    public int HistoryKeep { get; set; } = 30;

    /// <summary>新建笔记用的默认模板 id（空 = 空白）；见 TemplateStore</summary>
    public string? DefaultTemplate { get; set; }

    /// <summary>自定义键位：命令 id → 键位（空串表示禁用；" / " 分隔多个）</summary>
    public Dictionary<string, string> Keybindings { get; set; } = new();

    /// <summary>首次启动的引导（选图片存放位置）是否已经走过</summary>
    public bool FirstRunDone { get; set; } = false;

    /// <summary>图片存放方式：assets（默认）/ doc-assets（文件名.assets）/ fixed（固定目录）</summary>
    /// <summary>分屏右侧占窗口宽度的比例（0.2–0.8），拖动中间竖条改它</summary>
    public double SplitRatio { get; set; } = 0.5;

    public string ImageStoreMode { get; set; } = "assets";

    /// <summary>整理图片时的 JPEG 质量（40–95），和长边上限一起记住</summary>
    public int ImageQuality { get; set; } = 90;

    /// <summary>整理图片时的长边上限；0 = 不缩放，只重编码</summary>
    public int ImageMaxEdge { get; set; } = 2200;

    /// <summary>整理图片的尺寸是否锁定比例（改一边另一边跟着算）</summary>
    public bool ImageLockAspect { get; set; } = true;

    /// <summary>上次退出时开着哪些文件（按标签顺序），启动时恢复</summary>
    public List<string> LastOpenFiles { get; set; } = new();
    /// <summary>上次退出时激活的是第几个标签</summary>
    public int LastActiveIndex { get; set; }

    private static string Dir => AppPaths.Setting;
    private static string FilePath => AppPaths.SettingsFile;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json);
                if (s != null) return s;
            }
        }
        catch { /* 配置损坏则用默认值 */ }

        // 第一次运行就把默认配置落盘，用户能看见 data/setting 里有什么
        var fresh = new AppSettings();
        try { if (!File.Exists(FilePath)) fresh.Save(); } catch { }
        return fresh;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 忽略写盘失败 */ }
    }

    public void PushRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 12) RecentFiles = RecentFiles.Take(12).ToList();
    }

    public void PushRecentFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        RecentFolders.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFolders.Insert(0, path);
        if (RecentFolders.Count > 10) RecentFolders = RecentFolders.Take(10).ToList();
    }
}
