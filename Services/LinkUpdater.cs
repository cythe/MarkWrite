using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MarkWrite.Services;

/// <summary>
/// 重命名笔记后，把 [[旧名]] 引用改掉。
/// 只改「[[旧名]]」「[[旧名|别名]]」「[[旧名#锚点]]」这三种精确形式，
/// 所以 [[旧名称]] 不会被误伤。
/// 磁盘和「编辑器里打开着的 tab.Content」用的是同一个 ReplaceLinks，保证两边一致。
/// </summary>
public static class LinkUpdater
{
    /// <summary>把文本里的双链引用从 oldName 改成 newName，hits 返回改了几处</summary>
    public static string ReplaceLinks(string text, string oldName, string newName, out int hits)
    {
        hits = 0;
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(oldName) ||
            string.IsNullOrWhiteSpace(newName) || oldName == newName) return text;
        if (!text.Contains("[[" + oldName, StringComparison.Ordinal)) return text;

        var patterns = new[]
        {
            ("[[" + oldName + "]]", "[[" + newName + "]]"),
            ("[[" + oldName + "|", "[[" + newName + "|"),
            ("[[" + oldName + "#", "[[" + newName + "#"),
        };

        var next = text;
        foreach (var (from, to) in patterns)
        {
            var idx = 0;
            while ((idx = next.IndexOf(from, idx, StringComparison.Ordinal)) >= 0)
            {
                next = next.Substring(0, idx) + to + next.Substring(idx + from.Length);
                idx += to.Length;
                hits++;
            }
        }
        return next;
    }

    /// <summary>扫目录，把所有文件里的引用改掉（打开着的文件也改，内存那份由调用方同步）</summary>
    public static (int Files, int Hits, int Failed) RenameReferences(string root, string oldName, string newName)
    {
        var files = 0;
        var hits = 0;
        var failed = 0;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return (0, 0, 0);
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName)) return (0, 0, 0);

        IEnumerable<string> all;
        try
        {
            all = Directory.EnumerateFiles(root, "*.*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            });
        }
        catch { return (0, 0, 0); }

        foreach (var f in all)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext != ".md" && ext != ".markdown" && ext != ".mdown") continue;
            if (f.Contains(Path.DirectorySeparatorChar + "assets" + Path.DirectorySeparatorChar)) continue;
            if (f.Contains(Path.DirectorySeparatorChar + HistoryStore.DirName + Path.DirectorySeparatorChar)) continue;

            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            if (!text.Contains("[[" + oldName, StringComparison.Ordinal)) continue;

            var next = ReplaceLinks(text, oldName, newName, out var local);
            if (local == 0) continue;

            try
            {
                File.WriteAllText(f, next, new UTF8Encoding(false));
                files++;
                hits += local;
                TextCache.Invalidate(f);
                WikiIndex.Invalidate(f);
            }
            catch { failed++; }
        }
        return (files, hits, failed);
    }
}
