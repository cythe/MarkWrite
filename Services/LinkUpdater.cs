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

    /// <summary>
    /// 把文本里的图片目录前缀（如 a.assets/）换成新的。
    /// 中文/带空格的名字按 ImageStore 的规则是百分号编码进链接的，这里两种写法都替换。
    /// </summary>
    public static string ReplaceAssetPrefix(string text, string oldPrefix, string newPrefix, out int hits)
    {
        hits = 0;
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(oldPrefix) || oldPrefix == newPrefix) return text;
        var next = ReplacePrefixRaw(text, oldPrefix, newPrefix, ref hits);
        var encOld = EncodePrefix(oldPrefix);
        var encNew = EncodePrefix(newPrefix);
        if (encOld != oldPrefix || encNew != newPrefix)
            next = ReplacePrefixRaw(next, encOld, encNew, ref hits);
        return next;
    }

    private static string EncodePrefix(string prefix)
    {
        if (!prefix.EndsWith('/')) return prefix;
        return Uri.EscapeDataString(prefix[..^1]) + "/";
    }

    private static string ReplacePrefixRaw(string text, string oldPrefix, string newPrefix, ref int hits)
    {
        if (string.IsNullOrEmpty(oldPrefix) || oldPrefix == newPrefix) return text;
        if (!text.Contains(oldPrefix, StringComparison.Ordinal)) return text;
        var idx = 0;
        var next = text;
        while ((idx = next.IndexOf(oldPrefix, idx, StringComparison.Ordinal)) >= 0)
        {
            next = next.Substring(0, idx) + newPrefix + next.Substring(idx + oldPrefix.Length);
            idx += newPrefix.Length;
            hits++;
        }
        return next;
    }

    /// <summary>笔记改名后，把全库里 oldPrefix 的图片目录引用换成 newPrefix</summary>
    public static (int Files, int Hits) RenameAssetFolder(string root, string oldPrefix, string newPrefix)
    {
        var files = 0;
        var hits = 0;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return (0, 0);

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
        catch { return (0, 0); }

        foreach (var f in all)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext != ".md" && ext != ".markdown" && ext != ".mdown") continue;
            if (f.Contains(Path.DirectorySeparatorChar + HistoryStore.DirName + Path.DirectorySeparatorChar)) continue;

            string text;
            try { text = File.ReadAllText(f); } catch { continue; }

            var next = ReplaceAssetPrefix(text, oldPrefix, newPrefix, out var local);
            if (local == 0) continue;
            try
            {
                File.WriteAllText(f, next, new UTF8Encoding(false));
                files++;
                hits += local;
                TextCache.Invalidate(f);
                WikiIndex.Invalidate(f);
            }
            catch { }
        }
        return (files, hits);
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
