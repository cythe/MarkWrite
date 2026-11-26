using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MarkWrite.Services;

/// <summary>
/// 反向链接索引。
/// 每次切文档都全量读一遍目录（上千篇笔记时会明显卡）——这里按文件缓存：
/// 只记「含有 [[ 的行」，用 mtime + 长度判断是否需要重读。保存过的文件 mtime 会变，
/// 所以不需要显式失效。
/// </summary>
public static class WikiIndex
{
    private sealed record Entry(DateTime Mtime, long Length, (int No, string Text)[] Lines);

    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Exts = { ".md", ".markdown", ".mdown" };

    public static void Invalidate(string path)
    {
        try { Cache.TryRemove(Path.GetFullPath(path), out _); } catch { }
    }

    public static void Clear() => Cache.Clear();

    /// <summary>目录里所有指向 name 的 [[name]] / [[name|别名]] / [[name#标题]]</summary>
    public static List<(string Path, string Title, int Line)> FindBacklinks(string dir, string name)
    {
        var list = new List<(string Path, string Title, int Line)>();
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name) || !Directory.Exists(dir)) return list;

        var keys = new[]
        {
            "[[" + name + "]]",
            "[[" + name + "|",
            "[[" + name + "#",
        };

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*.*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            });
        }
        catch { return list; }

        foreach (var f in files)
        {
            if (!Exts.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
            if (f.Contains(Path.DirectorySeparatorChar + "assets" + Path.DirectorySeparatorChar)) continue;
            if (f.Contains(Path.DirectorySeparatorChar + HistoryStore.DirName + Path.DirectorySeparatorChar)) continue;

            var lines = LinesOf(f);
            if (lines == null) continue;

            for (int i = 0; i < lines.Length; i++)
            {
                var hit = false;
                foreach (var k in keys)
                {
                    if (lines[i].Text.Contains(k, StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                }
                if (!hit) continue;
                list.Add((f, Path.GetFileNameWithoutExtension(f), lines[i].No));
                break;   // 一个文件只列一次
            }
        }

        // 目录被搬空时别让缓存无限长大
        if (Cache.Count > 20000) Cache.Clear();
        return list;
    }

    /// <summary>该文件里含 [[ 的行（缓存命中直接返回）</summary>
    private static (int No, string Text)[]? LinesOf(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            if (Cache.TryGetValue(path, out var hit) && hit.Mtime == fi.LastWriteTimeUtc && hit.Length == fi.Length)
                return hit.Lines;

            var text = File.ReadAllText(path);
            var lines = new List<(int No, string Text)>();
            if (text.Contains("[[", StringComparison.Ordinal))
            {
                var all = text.Split('\n');
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i].Contains("[[", StringComparison.Ordinal)) lines.Add((i + 1, all[i]));
                }
            }
            var arr = lines.ToArray();
            Cache[path] = new Entry(fi.LastWriteTimeUtc, fi.Length, arr);
            return arr;
        }
        catch
        {
            return null;
        }
    }
}
