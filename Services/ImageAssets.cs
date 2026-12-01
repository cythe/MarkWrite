using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkWrite.Services;

/// <summary>一张图片在「整理图片」里的状态</summary>
public sealed record AssetInfo(string Path, string Rel, long Size, int RefCount, bool Compressed, int Width = 0, int Height = 0)
{
    public bool Orphan => RefCount == 0;
    /// <summary>压缩过的图用 -min 后缀（-compressed 太长，源码里看着累）</summary>
    public static bool IsCompressedName(string path) =>
        System.IO.Path.GetFileNameWithoutExtension(path).EndsWith("-min", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 图片整理：统计当前笔记的图片目录里每张图被谁引用、有多大、压过没有；
/// 压缩生成 &lt;名字&gt;-min.&lt;ext&gt; 并改写所有引用；无引用的图丢进系统回收站。
///
/// 引用扫描的范围按图片目录的模式走：
///   assets/           目录里所有 .md 共用 → 扫这个目录下（含子目录，跳过隐藏目录）的全部 .md
///   &lt;文件&gt;.assets/   只属于一篇 → 只扫当前这篇
/// </summary>
public static class ImageAssets
{
    private static readonly Regex ImgRef = new(
        @"!\[[^\]]*\]\(\s*([^)\s]+)", RegexOptions.Compiled);

    public sealed record ScanResult(string AssetDir, bool Shared, List<AssetInfo> Items, int ScannedFiles);

    /// <summary>算图片目录 + 每张图的引用次数</summary>
    public static ScanResult Scan(string? docPath, string? folderRoot, string mode)
    {
        var docDir = docPath != null ? (Path.GetDirectoryName(docPath) ?? "") : (folderRoot ?? "");
        if (string.IsNullOrEmpty(docDir) || !Directory.Exists(docDir))
            return new ScanResult("", mode != "doc-assets", new List<AssetInfo>(), 0);

        var noteName = docPath != null ? Path.GetFileNameWithoutExtension(docPath) : "未命名";
        var assetDir = mode == "doc-assets"
            ? Path.Combine(docDir, noteName + ".assets")
            : Path.Combine(docDir, "assets");
        var shared = mode != "doc-assets";

        if (!Directory.Exists(assetDir))
            return new ScanResult(assetDir, shared, new List<AssetInfo>(), 0);

        // 谁会被扫：共用目录 → 该目录下所有 md；专属目录 → 只有当前这篇
        var mdFiles = new List<string>();
        if (shared)
        {
            try
            {
                mdFiles.AddRange(Directory.EnumerateFiles(docDir, "*.md", SearchOption.AllDirectories)
                    .Where(f => !IsHidden(f)));
            }
            catch { }
        }
        else if (docPath != null && File.Exists(docPath))
        {
            mdFiles.Add(docPath);
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var md in mdFiles)
        {
            string text;
            try { text = File.ReadAllText(md, Encoding.UTF8); } catch { continue; }
            var mdDir = Path.GetDirectoryName(md) ?? docDir;
            foreach (Match m in ImgRef.Matches(text))
            {
                var rel = CleanRel(m.Groups[1].Value);
                if (rel.Length == 0 || rel.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                string abs;
                try { abs = Path.GetFullPath(Path.Combine(mdDir, rel.Replace('/', Path.DirectorySeparatorChar))); }
                catch { continue; }
                if (!abs.StartsWith(assetDir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                counts[abs] = counts.TryGetValue(abs, out var c) ? c + 1 : 1;
            }
        }

        var items = new List<AssetInfo>();
        foreach (var f in Directory.EnumerateFiles(assetDir, "*", SearchOption.TopDirectoryOnly))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg")) continue;
            long size = 0;
            try { size = new FileInfo(f).Length; } catch { }
            counts.TryGetValue(Path.GetFullPath(f), out var refs);
            var (w, h) = ImageCompress.SizeOf(f);
            items.Add(new AssetInfo(f, RelOf(docDir, f), size, refs,
                Path.GetFileNameWithoutExtension(f).EndsWith("-min", StringComparison.OrdinalIgnoreCase), w, h));
        }

        items.Sort((a, b) =>
        {
            if (a.Orphan != b.Orphan) return a.Orphan ? -1 : 1;       // 无引用的排前面
            return b.Size.CompareTo(a.Size);
        });
        return new ScanResult(assetDir, shared, items, mdFiles.Count);
    }

    /// <summary>
    /// 压缩一张图到 &lt;stem&gt;-min.ext（同名覆盖），keepOriginal=false 时删掉原图。
    /// 返回新的相对路径；失败返回 null。
    /// </summary>
    /// <summary>预览：按给定宽高/画质编一遍，只算字节不落盘</summary>
    public static ImageCompress.Result? Preview(string assetPath, int width, int height, int quality)
        => ImageCompress.Encode(assetPath, width, height, quality);

    public static (string? Path, bool Skipped) Compress(string assetPath, bool keepOriginal, int quality = 82, int width = 0, int height = 0)
    {
        try
        {
            var dir = Path.GetDirectoryName(assetPath) ?? "";
            var stem = Path.GetFileNameWithoutExtension(assetPath);
            if (stem.EndsWith("-min", StringComparison.OrdinalIgnoreCase)) return (null, false);   // 已经压过

            var before = new FileInfo(assetPath).Length;
            var res = ImageCompress.Encode(assetPath, width, height, quality);
            if (res == null) return (null, false);

            // 小图（图标之类）重新编码反而更大，压了不如不压
            if (res.Bytes.LongLength >= before &&
                string.Equals(res.Ext, Path.GetExtension(assetPath), StringComparison.OrdinalIgnoreCase))
                return (null, true);

            var target = Path.Combine(dir, stem + "-min" + res.Ext);
            File.WriteAllBytes(target, res.Bytes);
            if (!keepOriginal)
            {
                // 扩展名可能变了（png→jpg），旧文件也一起删
                try { File.Delete(assetPath); } catch { }
            }
            return (target, false);
        }
        catch { return (null, false); }
    }

    /// <summary>
    /// 把一批 md 里指向 oldRel 的引用改成 newRel。返回改动过的文件数。
    /// docDir 是笔记目录，rel 都是相对它的（带正斜杠）路径。
    /// </summary>
    public static int RewriteReferences(IEnumerable<string> mdFiles, string oldRel, string newRel)
    {
        var changed = 0;
        var oldVariants = new[]
        {
            oldRel,
            oldRel.Replace("/", "\\"),
            Uri.EscapeDataString(oldRel),
        }.Distinct().ToArray();
        // 新路径原样写回（不要整串 Escape，那会把 "/" 变成 %2F）
        var newEsc = newRel.Replace(Path.DirectorySeparatorChar, '/');

        foreach (var f in mdFiles)
        {
            try
            {
                if (!File.Exists(f)) continue;
                var text = File.ReadAllText(f, Encoding.UTF8);
                var next = text;
                foreach (var v in oldVariants) next = next.Replace(v, newEsc);
                if (next == text) continue;
                File.WriteAllText(f, next, new UTF8Encoding(false));
                changed++;
            }
            catch { }
        }
        return changed;
    }

    /// <summary>无引用的图按「挪到系统回收站」处理；返回成功个数</summary>
    public static int DeleteOrphans(IEnumerable<string> paths)
    {
        // 一次一个：批量 SHFileOperation 在真机上出现过「返回成功但只删了一部分」，
        // 逐个删还能准确报告删掉几张
        var n = 0;
        foreach (var p in paths.Where(File.Exists).ToList())
        {
            try
            {
                var (ok, _) = ShellRecycle.MoveToRecycleBin(new[] { p });
                if (ok) n++;
            }
            catch { }
        }
        return n;
    }

    /// <summary>共用模式下要被改写的 md 列表</summary>
    public static List<string> MarkdownFilesFor(string assetDir, bool shared, string? docPath)
    {
        if (!shared) return docPath != null && File.Exists(docPath) ? new List<string> { docPath } : new List<string>();
        var dir = assetDir.EndsWith(".assets", StringComparison.OrdinalIgnoreCase)
            ? (Path.GetDirectoryName(assetDir) ?? "")
            : (Path.GetDirectoryName(assetDir) ?? "");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return new List<string>();
        try
        {
            return Directory.EnumerateFiles(dir, "*.md", SearchOption.AllDirectories).Where(f => !IsHidden(f)).ToList();
        }
        catch { return new List<string>(); }
    }

    private static bool IsHidden(string path)
    {
        var rel = path.Replace('\\', '/');
        return rel.Contains("/.git/") || rel.Contains("/.history/") || rel.Contains("/.obsidian/");
    }

    private static string CleanRel(string raw)
    {
        var s = raw.Trim().Trim('<', '>');
        var i = s.IndexOfAny(new[] { ' ', '\t' });
        if (i > 0) s = s[..i];                     // 去掉 "path.png " 标题 这种尾巴
        try { s = Uri.UnescapeDataString(s); } catch { }
        return s.Replace('\\', '/').TrimStart('/');
    }

    private static string RelOf(string baseDir, string path)
    {
        try
        {
            var rel = Path.GetRelativePath(baseDir, path).Replace('\\', '/');
            return rel;
        }
        catch { return Path.GetFileName(path); }
    }
}
