using System;
using System.IO;
using System.Linq;
using System.Windows.Threading;

namespace MarkWrite;

public partial class MainWindow
{
    private FileSystemWatcher? _folderWatcher;
    private string? _watchRoot;
    private DispatcherTimer? _watchDebounce;

    /// <summary>
    /// 盯着当前打开的文件夹：外部增删改名（比如从系统回收站恢复文件、资源管理器里拖进来）
    /// 之后自动刷新左侧文件树，不用手动「重新载入」。
    /// 自己保存写盘也会触发，所以统一 600ms 防抖，并且忽略 .history / assets / 隐藏目录。
    /// </summary>
    private void StartWatchingFolder(string? root)
    {
        if (string.Equals(_watchRoot, root, StringComparison.OrdinalIgnoreCase) && _folderWatcher != null) return;
        StopWatchingFolder();
        _watchRoot = root;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;

        _watchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _watchDebounce.Tick += (_, _) =>
        {
            _watchDebounce!.Stop();
            try
            {
                ReloadTree();
                SyncTabFileState();
            }
            catch (Exception ex) { MWLOG("WATCH 刷新失败: " + ex.Message); }
        };

        try
        {
            var w = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
            };
            FileSystemEventHandler onChange = (_, e) =>
            {
                if (IgnoredByWatcher(root, e.FullPath)) return;
                Dispatcher.BeginInvoke(new Action(() => _watchDebounce?.Start()), DispatcherPriority.Background);
            };
            RenamedEventHandler onRename = (_, e) =>
            {
                if (IgnoredByWatcher(root, e.FullPath) && IgnoredByWatcher(root, e.OldFullPath)) return;
                Dispatcher.BeginInvoke(new Action(() => _watchDebounce?.Start()), DispatcherPriority.Background);
            };
            w.Created += onChange;
            w.Deleted += onChange;
            w.Changed += onChange;
            w.Renamed += onRename;
            w.Error += (_, e) =>
            {
                // 事件太多把缓冲区挤爆了：做一次全量刷新，然后继续
                if (e.GetException() is InternalBufferOverflowException)
                    Dispatcher.BeginInvoke(new Action(() => _watchDebounce?.Start()), DispatcherPriority.Background);
            };
            w.EnableRaisingEvents = true;
            _folderWatcher = w;
        }
        catch (Exception ex) { MWLOG("WATCH 启动失败: " + ex.Message); }
    }

    private void StopWatchingFolder()
    {
        try { if (_folderWatcher != null) _folderWatcher.EnableRaisingEvents = false; } catch { }
        try { _folderWatcher?.Dispose(); } catch { }
        _folderWatcher = null;
        _watchRoot = null;
        try { _watchDebounce?.Stop(); } catch { }
        _watchDebounce = null;
    }

    /// <summary>这些路径的变化不用刷新树（快照、图片、隐藏目录）</summary>
    private static bool IgnoredByWatcher(string root, string path)
    {
        if (string.IsNullOrEmpty(path)) return true;
        var rel = path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : path;

        foreach (var part in rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part.Length == 0) continue;
            if (part.StartsWith(".", StringComparison.Ordinal)) return true;          // .history / .trash / .git …
            if (part.Equals("assets", StringComparison.OrdinalIgnoreCase)) return true;
            if (part.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// 外部变化后同步已打开标签的状态：
    /// 文件被删了（比如进回收站后又没恢复）→ 断开路径、标脏，内容还留着；
    /// 文件在磁盘上被改了 → 只更新 DiskMtime/DiskSize，让保存时的冲突检测依然准确。
    /// </summary>
    private void SyncTabFileState()
    {
        foreach (var tab in _tabs)
        {
            var p = tab.FilePath;
            if (string.IsNullOrEmpty(p)) continue;
            // 注意：不能在这里刷新 DiskMtime/DiskSize —— 那正是保存时判断「磁盘被别处改过」的基准，
            // 一刷新就变成默认接受外部改动、静默覆盖。这里只处理「文件没了」。
            try
            {
                if (!File.Exists(p) && tab.DiskMtime != null)
                {
                    tab.FilePath = null;
                    tab.Dirty = true;
                }
            }
            catch { }
        }
    }
}
