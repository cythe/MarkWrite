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
}
