using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MarkWrite.Services;

public sealed record SearchHit(string Path, string Title, int Line, string Text);

/// <summary>
/// 在当前目录里全文搜索（.md / .markdown / .mdown，可选 .txt）。
/// 只读、纯 CPU，调用方放 Task.Run 里跑，别在 UI 线程上做。
/// </summary>
public static class FolderSearch
{
    private static readonly string[] NoteExts = { ".md", ".markdown", ".mdown" };

    public static List<SearchHit> Search(string root, string query, bool caseSensitive = false,
        bool includeTxt = false, int max = 300)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(query) || !Directory.Exists(root))
            return hits;

        var cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            });
        }
        catch { return hits; }

        foreach (var f in files)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (!NoteExts.Contains(ext) && !(includeTxt && ext == ".txt")) continue;
            if (f.Contains(Path.DirectorySeparatorChar + "assets" + Path.DirectorySeparatorChar)) continue;
            if (f.Contains(Path.DirectorySeparatorChar + HistoryStore.DirName + Path.DirectorySeparatorChar)) continue;

            // 走缓存（mtime+长度失效）：同一目录反复搜、或者刚预热过，就不再读盘
            var lines = TextCache.Get(f);
            if (lines == null) continue;

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Length == 0 || line.IndexOf(query, cmp) < 0) continue;
                var text = line.Trim();
                if (text.Length > 220) text = text.Substring(0, 220) + "…";
                hits.Add(new SearchHit(f, Path.GetFileName(f), i + 1, text));
                if (hits.Count >= max) return hits;
            }
        }
        return hits;
    }

    /// <summary>批量替换结果：Files=改到的文件数，Count=替换处数，Failed=写失败的文件数</summary>
    public sealed record ReplaceOutcome(int Files, int Count, int Failed, List<string> Changed);

    /// <summary>
    /// 在目录里把所有 query 换成 replacement。
    /// liveContent：路径 → 编辑器里的最新内容（给「打开着的文件」用，避免用磁盘上的旧版本覆盖未保存的修改）。
    /// 不碰 assets/ 和 .history/。
    /// </summary>
    public static ReplaceOutcome ReplaceAll(string root, string query, string replacement,
        bool includeTxt = false, bool caseSensitive = false, IDictionary<string, string>? liveContent = null,
        ISet<string>? skipWrite = null)
    {
        var changed = new List<string>();
        var count = 0;
        var failed = 0;
        if (string.IsNullOrWhiteSpace(root) || query.Length == 0 || !Directory.Exists(root))
            return new ReplaceOutcome(0, 0, 0, changed);

        var cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            });
        }
        catch { return new ReplaceOutcome(0, 0, 0, changed); }

        foreach (var f in files)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (!NoteExts.Contains(ext) && !(includeTxt && ext == ".txt")) continue;
            if (f.Contains(Path.DirectorySeparatorChar + "assets" + Path.DirectorySeparatorChar)) continue;
            if (f.Contains(Path.DirectorySeparatorChar + HistoryStore.DirName + Path.DirectorySeparatorChar)) continue;

            string text;
            var fromLive = false;
            try
            {
                if (liveContent != null && liveContent.TryGetValue(f, out var live)) { text = live; fromLive = true; }
                else text = File.ReadAllText(f);
            }
            catch { continue; }

            if (text.IndexOf(query, cmp) < 0) continue;
            if (skipWrite != null && skipWrite.Contains(f)) continue;   // 有未保存改动的标签：只在内存里换

            var sb = new System.Text.StringBuilder(text.Length);
            var local = 0;
            var i = 0;
            while (i < text.Length)
            {
                if (i + query.Length <= text.Length && string.Compare(text, i, query, 0, query.Length, cmp) == 0)
                {
                    sb.Append(replacement);
                    i += query.Length;
                    local++;
                }
                else sb.Append(text[i++]);
            }
            if (local == 0) continue;

            try
            {
                File.WriteAllText(f, sb.ToString(), new System.Text.UTF8Encoding(false));
                TextCache.Invalidate(f);
                WikiIndex.Invalidate(f);
                changed.Add(f);
                count += local;
            }
            catch { failed++; if (fromLive) { /* 内存里那份由调用方处理 */ } }
        }
        return new ReplaceOutcome(changed.Count, count, failed, changed);
    }
}
