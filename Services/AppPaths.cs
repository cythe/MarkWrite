using System;
using System.IO;

namespace MarkWrite.Services;

/// <summary>
/// 便携版的目录约定：所有用户数据都在 exe 同级 data/ 下面，换个机器/U 盘直接拷整个目录。
///
///   data\notes\      默认笔记目录（首次启动自动建）
///   data\setting\    settings.json、templates\
///   data\history\    版本快照（镜像 hash 目录，放在笔记旁边的日子结束了）
///   data\cache\      WebView2 用户数据、文件锁
///   data\logs\       mw-debug.log / mw-crash.log
///   data\temp\       崩溃恢复快照
///
/// exe 所在目录不可写（比如装在 Program Files）时，退回到 %LOCALAPPDATA%\MarkWrite，
/// 并在日志里写一行 —— 便携是默认，不是硬要求。
/// </summary>
public static class AppPaths
{
    public static string BaseDir { get; } = AppContext.BaseDirectory;

    /// <summary>data 根</summary>
    public static string Root { get; private set; } = "";

    public static bool Portable { get; private set; }

    public static string Notes => Path.Combine(Root, "notes");
    public static string Setting => Path.Combine(Root, "setting");
    public static string History => Path.Combine(Root, "history");
    public static string Cache => Path.Combine(Root, "cache");
    public static string Logs => Path.Combine(Root, "logs");
    public static string Temp => Path.Combine(Root, "temp");
    public static string Templates => Path.Combine(Setting, "templates");
    public static string Locks => Path.Combine(Cache, "locks");
    public static string WebView2 => Path.Combine(Cache, "webview2");
    public static string Recovery => Path.Combine(Temp, "recovery");
    public static string SettingsFile => Path.Combine(Setting, "settings.json");
    public static string DebugLog => Path.Combine(Logs, "mw-debug.log");
    public static string CrashLog => Path.Combine(Logs, "mw-crash.log");

    public static void Init()
    {
        var portableRoot = Path.Combine(BaseDir, "data");
        try
        {
            Directory.CreateDirectory(portableRoot);
            // 真写一下：只读介质/U 盘写保护时这里会抛
            var probe = Path.Combine(portableRoot, ".writable");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            Root = portableRoot;
            Portable = true;
        }
        catch
        {
            Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarkWrite");
            Portable = false;
        }

        foreach (var d in new[] { Root, Setting, History, Cache, Logs, Temp, Templates, Locks })
        {
            try { Directory.CreateDirectory(d); } catch { }
        }
    }

    /// <summary>日志：便携模式下写在 data\logs，失败也不影响主流程</summary>
    public static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Logs);
            File.AppendAllText(DebugLog, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + Environment.NewLine);
        }
        catch { }
    }
}
