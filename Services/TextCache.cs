using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace MarkWrite.Services;

/// <summary>
/// 文本行缓存（按 mtime + 长度失效）。
/// 用途：目录搜索、索引预热。缓存的是「文件内容」而不是「搜索结果」——
/// 这样新加/改过的文件天然被重新读一遍，不会出现“搜不到刚写的笔记”。
/// </summary>
public static class TextCache
{
    private sealed record Entry(DateTime Mtime, long Size, string[] Lines);

    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>只查缓存，绝不读盘（预热线程用这个判断要不要干）</summary>
    public static bool IsCached(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists && Cache.TryGetValue(path, out var e) && e.Mtime == fi.LastWriteTimeUtc && e.Size == fi.Length;
        }
        catch { return false; }
    }

    public static void Invalidate(string path)
    {
        try { Cache.TryRemove(Path.GetFullPath(path), out _); } catch { }
    }

    public static void Clear() => Cache.Clear();

    /// <summary>取文件的全部行；缓存命中直接返回，否则读盘并写入缓存</summary>
    public static string[]? Get(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            if (Cache.TryGetValue(path, out var hit) && hit.Mtime == fi.LastWriteTimeUtc && hit.Size == fi.Length)
                return hit.Lines;

            var text = File.ReadAllText(path);
            var lines = text.Split('\n');
            Cache[path] = new Entry(fi.LastWriteTimeUtc, fi.Length, lines);
            if (Cache.Count > 20000) Cache.Clear();
            return lines;
        }
        catch { return null; }
    }

    /// <summary>
    /// 后台预热：把目录里的笔记读进缓存。
    /// 首次搜索要 6 秒是因为冷盘读 2000 个小文件；提前读一遍之后搜索就是毫秒级。
    /// </summary>
    public static Task PrewarmAsync(IEnumerable<string> files, int maxFiles = 4000, long maxBytesPerFile = 4 * 1024 * 1024)
    {
        var list = new List<string>(files);
        return Task.Run(() =>
        {
            int n = 0;
            foreach (var f in list)
            {
                if (n++ >= maxFiles) break;
                if (IsCached(f)) continue;
                try
                {
                    var fi = new FileInfo(f);
                    if (!fi.Exists || fi.Length > maxBytesPerFile) continue;
                    Get(f);
                }
                catch { }
            }
        });
    }
}
