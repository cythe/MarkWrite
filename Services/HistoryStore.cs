using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MarkWrite.Services;

public sealed record HistoryItem(DateTime At, string Path, long Size);

/// <summary>
/// 本地版本历史：每次保存前，把「磁盘上的旧内容」存一份到笔记所在目录的 .history/ 下
/// （.history/note.md.20261126-163000.md）。
///
/// 为什么固定在笔记所在目录，而不是「打开的文件夹根目录」：以前按根目录算，
/// 同一个文件在「打开文件夹」和「单独打开文件」两种情形下会落到两个不同的 .history，
/// 用户重启后看到历史全丢（其实是在另一个目录里）—— 位置必须只由文件自身决定。
/// 老版本写在 &lt;文件夹根&gt;/.history/&lt;相对路径&gt;/ 下的快照仍然会被列出（只读兼容）。
/// 每个文件最多留 N 份（可配置），内容没变不重复存。
/// </summary>
public static class HistoryStore
{
    public const string DirName = ".history";
    public const int DefaultKeep = 30;
    private const long MaxFileBytes = 8 * 1024 * 1024;

    private static string DirOf(string notePath) => Path.GetDirectoryName(notePath) ?? "";

    /// <summary>新快照写这里：data\history\<目录哈希>\（不再在笔记旁边建 .history）</summary>
    private static string RootFor(string notePath)
    {
        var dir = DirOf(notePath);
        if (string.IsNullOrEmpty(dir)) return Path.Combine(AppPaths.History, "_");
        try
        {
            var hash = System.Security.Cryptography.SHA1.HashData(
                Encoding.UTF8.GetBytes(Path.GetFullPath(dir).ToLowerInvariant()));
            return Path.Combine(AppPaths.History, Convert.ToHexString(hash, 0, 6));
        }
        catch
        {
            return Path.Combine(AppPaths.History, "_");
        }
    }


    /// <summary>老版本的位置（只在读取时兼容）</summary>
    private static string LegacyRootFor(string notePath, string? folderRoot)
    {
        if (string.IsNullOrEmpty(folderRoot) || !Directory.Exists(folderRoot)) return "";
        var dir = DirOf(notePath);
        try
        {
            var rel = Path.GetRelativePath(folderRoot, dir);
            if (rel.StartsWith("..", StringComparison.Ordinal)) return "";
            return Path.Combine(folderRoot, DirName, rel == "." ? "" : rel);
        }
        catch { return ""; }
    }

    public static void SaveSnapshot(string notePath, string content, int keep = DefaultKeep)
    {
        try
        {
            if (string.IsNullOrEmpty(notePath) || content == null) return;
            if (content.Length == 0 || content.Length > MaxFileBytes) return;

            var dir = RootFor(notePath);
            Directory.CreateDirectory(dir);

            var prefix = Path.GetFileName(notePath);
            var existing = ListSnapshots(notePath, null);
            if (existing.Count > 0)
            {
                try
                {
                    if (File.ReadAllText(existing[0].Path, Encoding.UTF8) == content) return;
                }
                catch { }
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var target = Path.Combine(dir, prefix + "." + stamp + ".md");
            var n = 2;
            while (File.Exists(target)) target = Path.Combine(dir, prefix + "." + stamp + "-" + (n++) + ".md");
            File.WriteAllText(target, content, new UTF8Encoding(false));

            // 只留最近 keep 份（<=0 表示不限）
            if (keep > 0)
            {
                foreach (var old in ListSnapshots(notePath, null).Skip(Math.Max(1, keep)))
                {
                    try { File.Delete(old.Path); } catch { }
                }
            }
        }
        catch { /* 历史失败不能挡住保存 */ }
    }

    /// <summary>该笔记的历史版本（新目录 + 老目录合并），按时间倒序</summary>
    public static List<HistoryItem> ListSnapshots(string notePath, string? folderRoot)
    {
        var list = new List<HistoryItem>();
        if (string.IsNullOrEmpty(notePath)) return list;

        Collect(RootFor(notePath), list);
        // 兼容：笔记旁边的 .history（老位置）
        Collect(Path.Combine(DirOf(notePath), DirName), list);
        var legacy = LegacyRootFor(notePath, folderRoot);
        if (!string.IsNullOrEmpty(legacy)) Collect(legacy, list);

        return list
            .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(x => x.At)
            .ThenByDescending(x => x.Path)
            .ToList();
    }

    private static void Collect(string dir, List<HistoryItem> into)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, "*.md"))
            {
                var fi = new FileInfo(f);
                // 文件名 = <笔记名>.<yyyyMMdd-HHmmss>[-n].md
                var name = fi.Name;
                if (name.Length < 4 + 16) continue;
                var parts = name.Split('.');
                if (parts.Length < 3) continue;
                var stamp = parts[^2];
                var at = DateTime.MinValue;
                var ok = DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out at);
                if (!ok)
                {
                    var shortStamp = stamp.Length > 15 ? stamp.Substring(0, 15) : stamp;
                    if (!DateTime.TryParseExact(shortStamp, "yyyyMMdd-HHmmss",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out at))
                        at = fi.LastWriteTime;
                }
                into.Add(new HistoryItem(at, f, fi.Length));
            }
        }
        catch { }
    }

    public static string? Read(HistoryItem item)
    {
        try { return File.ReadAllText(item.Path, Encoding.UTF8); } catch { return null; }
    }
}
