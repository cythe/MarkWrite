using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MarkWrite.Services;

public sealed record HistoryItem(DateTime At, string Path, long Size);

/// <summary>
/// 本地版本历史：每次保存前，把「磁盘上的旧内容」存一份到笔记库根目录的 .history/ 下，
/// 目录结构跟笔记一样（.history/sub/note.md.20261125-163000.md），方便按文件找。
/// 每个文件最多留 30 份，超了删最旧的。
/// 为什么不放 %LOCALAPPDATA%：历史跟着笔记库走，换机器/搬目录都还在。
/// </summary>
public static class HistoryStore
{
    public const string DirName = ".history";
    private const int KeepPerFile = 30;
    private const long MaxFileBytes = 8 * 1024 * 1024;

    /// <summary>历史根目录：优先用打开的文件夹，否则用笔记所在目录</summary>
    public static string RootFor(string notePath, string? folderRoot)
    {
        var root = !string.IsNullOrEmpty(folderRoot) && Directory.Exists(folderRoot)
            ? folderRoot
            : (Path.GetDirectoryName(notePath) ?? "");
        return Path.Combine(root, DirName);
    }

    private static string PrefixFor(string notePath, string rootDir)
    {
        var dir = Path.GetDirectoryName(notePath) ?? "";
        var rel = "";
        try { rel = Path.GetRelativePath(Path.GetDirectoryName(rootDir) ?? rootDir, dir); } catch { }
        if (rel == ".") rel = "";
        var name = Path.GetFileName(notePath);
        return string.IsNullOrEmpty(rel) ? name : Path.Combine(rel, name);
    }

    /// <summary>保存前调用：content 是即将被覆盖的旧内容</summary>
    public static void SaveSnapshot(string notePath, string content, string? folderRoot, bool force = false)
    {
        try
        {
            if (string.IsNullOrEmpty(notePath) || content == null) return;
            if (content.Length == 0 || content.Length > MaxFileBytes) return;

            var rootDir = RootFor(notePath, folderRoot);
            var prefix = PrefixFor(notePath, rootDir);           // 相对路径 + 文件名
            var dir = Path.Combine(rootDir, Path.GetDirectoryName(prefix) ?? "");
            Directory.CreateDirectory(dir);

            // 和最近一份一模一样就不再存（重复保存同一内容不产生垃圾）
            var existing = ListSnapshots(notePath, folderRoot);
            if (!force && existing.Count > 0)
            {
                var last = existing[0];
                try
                {
                    if (File.ReadAllText(last.Path, Encoding.UTF8) == content) return;
                }
                catch { }
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var target = Path.Combine(rootDir, prefix + "." + stamp + ".md");
            var n = 2;
            while (File.Exists(target)) target = Path.Combine(rootDir, prefix + "." + stamp + "-" + (n++) + ".md");
            File.WriteAllText(target, content, new UTF8Encoding(false));

            // 只留最近 30 份
            var all = ListSnapshots(notePath, folderRoot);
            foreach (var old in all.Skip(KeepPerFile))
            {
                try { File.Delete(old.Path); } catch { }
            }
        }
        catch { /* 历史失败不能挡住保存 */ }
    }

    /// <summary>该笔记的历史版本，按时间倒序</summary>
    public static List<HistoryItem> ListSnapshots(string notePath, string? folderRoot)
    {
        var list = new List<HistoryItem>();
        try
        {
            if (string.IsNullOrEmpty(notePath)) return list;
            var rootDir = RootFor(notePath, folderRoot);
            if (!Directory.Exists(rootDir)) return list;

            var prefix = Path.GetFileName(notePath);
            var dir = Path.Combine(rootDir, Path.GetDirectoryName(PrefixFor(notePath, rootDir)) ?? "");
            if (!Directory.Exists(dir)) return list;

            foreach (var f in Directory.GetFiles(dir, prefix + ".*.md"))
            {
                try
                {
                    var fi = new FileInfo(f);
                    // 文件名格式：<名字>.<yyyyMMdd-HHmmss>[-n].md
                    var inner = Path.GetFileName(f).Substring(prefix.Length + 1);
                    inner = inner.Substring(0, inner.Length - 3); // 去掉 .md
                    var dash = inner.IndexOf('-');
                    var datePart = dash > 0 ? inner.Substring(0, dash) : inner;
                    var timePart = dash > 0 && inner.Length >= dash + 7 ? inner.Substring(dash + 1, 6) : "000000";
                    var at = DateTime.MinValue;
                    var ok = DateTime.TryParseExact(datePart + timePart, "yyyyMMddHHmmss",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out at);
                    if (!ok || at == default) at = fi.LastWriteTime;
                    list.Add(new HistoryItem(at, f, fi.Length));
                }
                catch { }
            }
        }
        catch { }
        return list.OrderByDescending(x => x.At).ThenByDescending(x => x.Path).ToList();
    }

    public static string? Read(HistoryItem item)
    {
        try { return File.ReadAllText(item.Path, Encoding.UTF8); } catch { return null; }
    }
}
