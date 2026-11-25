using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MarkWrite.Services;

/// <summary>
/// 重命名笔记后，把全库里的 [[旧名]] 引用一起改掉。
/// 只改「[[旧名]]」「[[旧名|别名]]」「[[旧名#锚点]]」这三种精确形式，
/// 所以 [[旧名称]] 不会被误伤。
/// 正在编辑器里打开的（且可能有未保存修改的）文件跳过 —— 那边内存里的内容
/// 一旦保存会把我们写盘的改动盖回去。
/// </summary>
public static class LinkUpdater
{
    public static (int Files, int Hits, List<string> Skipped) RenameReferences(
        string root, string oldName, string newName, Func<string, bool> isOpen)
    {
        var files = 0;
        var hits = 0;
        var skipped = new List<string>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return (0, 0, skipped);
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName)) return (0, 0, skipped);

        var patterns = new[]
        {
            ("[[" + oldName + "]]", "[[" + newName + "]]"),
            ("[[" + oldName + "|", "[[" + newName + "|"),
            ("[[" + oldName + "#", "[[" + newName + "#"),
        };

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
        catch { return (0, 0, skipped); }

        foreach (var f in all)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext != ".md" && ext != ".markdown" && ext != ".mdown") continue;
            if (f.Contains(Path.DirectorySeparatorChar + "assets" + Path.DirectorySeparatorChar)) continue;

            if (isOpen(f)) { skipped.Add(f); continue; }

            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            if (!text.Contains("[[" + oldName, StringComparison.Ordinal)) continue;

            var next = text;
            var local = 0;
            foreach (var (from, to) in patterns)
            {
                var idx = 0;
                while ((idx = next.IndexOf(from, idx, StringComparison.Ordinal)) >= 0)
                {
                    next = next.Substring(0, idx) + to + next.Substring(idx + from.Length);
                    idx += to.Length;
                    local++;
                }
            }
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
        return (files, hits, skipped);
    }
}
