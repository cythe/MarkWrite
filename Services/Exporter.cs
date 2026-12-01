using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkWrite.Services;

/// <summary>
/// 把编辑器渲染出的 DOM 片段包装成一个可独立打开的 HTML 文件。
/// </summary>
public static class Exporter
{
    public static string BuildHtmlDocument(string bodyHtml, string theme, double fontSize, int pageWidth, string editorDir,
        string? destHtmlPath = null)
    {
        var body0 = bodyHtml ?? "";
        var hasMath = body0.Contains("class=\"katex", StringComparison.Ordinal);
        var hasCode = body0.Contains("hljs", StringComparison.Ordinal);
        var assetRoot = destHtmlPath == null ? null : AssetDir(destHtmlPath);

        var css = new StringBuilder();
        css.AppendLine(ReadText(Path.Combine(editorDir, "editor.css")));
        if (hasMath) css.AppendLine(ReadText(Path.Combine(editorDir, "vendor", "katex", "katex.min.css")));
        if (hasCode)
            css.AppendLine(ReadText(Path.Combine(editorDir, "vendor",
                string.Equals(theme, "night", StringComparison.OrdinalIgnoreCase) ? "hljs-dark.css" : "hljs-light.css")));

        // KaTeX 字体：能导出到文件夹时把字体一起搬过去用相对路径（换机器/换盘也能看），
        // 否则退回本地绝对 URI。文档里没有公式就整段跳过，不把 1MB 字体拷出去。
        if (!hasMath) { /* 没公式：不引 katex 样式，也就没有字体路径要改 */ }
        else if (assetRoot != null && hasMath)
        {
            var fontsSrc = Path.Combine(editorDir, "vendor", "katex", "fonts");
            var fontsDst = Path.Combine(assetRoot!, "katex", "fonts");
            CopyDir(fontsSrc, fontsDst);
            var rel = Uri.EscapeDataString(Path.GetFileName(assetRoot!)) + "/katex/fonts/";
            css = new StringBuilder(css.ToString().Replace("url(fonts/", "url(" + rel));
        }
        else
        {
            // KaTeX 字体路径改成本地绝对 URI（导出的 HTML 用 file:// 打开时仍能显示公式）
            var fontDir = new Uri(Path.Combine(editorDir, "vendor", "katex", "fonts")).AbsoluteUri.TrimEnd('/') + "/";
            css = new StringBuilder(css.ToString().Replace("url(fonts/", "url(" + fontDir));
        }

        // 导出视图用静态排版，去掉编辑器里的滚动容器与源码态样式
        css.AppendLine(@"
html, body { overflow: auto !important; height: auto !important; }
#scroller { position: static !important; overflow: visible !important; }
#page { padding: 48px 0 80px 0 !important; margin: 0 auto !important; }
#editor { min-height: 0 !important; }
.blk { cursor: default; }
.findbar, .dropmask { display: none !important; }
@page { margin: 18mm 16mm; }
");

        var body = bodyHtml ?? "";
        // 编辑器内部图片用 mw-img 协议。导出到文件时把图片复制到 <名字>_files/ 并改相对路径，
        // 这样整个文件夹拷给别人也能看（以前写的是 file:/// 绝对路径，换机器就裂）
        var imgNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        body = Regex.Replace(body, @"mw-img://local/([^""'\s>]+)", m =>
        {
            var abs = Uri.UnescapeDataString(m.Groups[1].Value);
            if (assetRoot == null || !File.Exists(abs)) return ToFileUri(abs);
            var rel = CopyImage(abs, assetRoot, imgNames);
            return rel ?? ToFileUri(abs);
        });
        // 去掉残留的编辑态标记
        body = body.Replace(" data-state=\"source\"", " data-state=\"rendered\"")
                   .Replace(" class=\"blk src\"", " class=\"blk\"")
                   .Replace(" class=\"blk src blk\"", " class=\"blk\"");

        var head = $@"<!DOCTYPE html>
<html lang=""zh-CN"">
<head>
<meta charset=""utf-8"" />
<meta name=""viewport"" content=""width=device-width, initial-scale=1"" />
<title>MarkWrite 导出</title>
<style>
:root {{ --fs-base: {fontSize}px; --page-w: {pageWidth}px; --page-pad-x: 0px; }}
{css}
</style>
</head>
<body data-theme=""{theme}"">
<div id=""scroller""><div id=""page""><div id=""editor"">
{body}
</div></div></div>
</body>
</html>";
        return head;
    }

    private static string AssetDir(string htmlPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(htmlPath)) ?? ".";
            var name = Path.GetFileNameWithoutExtension(htmlPath) + "_files";
            var full = Path.Combine(dir, name);
            Directory.CreateDirectory(full);
            return full;
        }
        catch { return null!; }
    }

    private static string? CopyImage(string srcPath, string assetRoot, Dictionary<string, string> seen)
    {
        try
        {
            if (seen.TryGetValue(srcPath, out var cached)) return cached;
            var name = Path.GetFileName(srcPath);
            if (string.IsNullOrWhiteSpace(name)) name = "image";
            var target = Path.Combine(assetRoot, name);
            var n = 2;
            while (File.Exists(target) && !string.Equals(Path.GetFullPath(target), Path.GetFullPath(srcPath), StringComparison.OrdinalIgnoreCase))
            {
                var stem = Path.GetFileNameWithoutExtension(name);
                var ext = Path.GetExtension(name);
                target = Path.Combine(assetRoot, stem + "-" + (n++) + ext);
            }
            if (!File.Exists(target)) File.Copy(srcPath, target, true);
            var rel = Uri.EscapeDataString(Path.GetFileName(assetRoot)) + "/" + Uri.EscapeDataString(Path.GetFileName(target));
            seen[srcPath] = rel;
            return rel;
        }
        catch { return null; }
    }

    private static void CopyDir(string src, string dst)
    {
        try
        {
            if (!Directory.Exists(src)) return;
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.EnumerateFiles(src))
            {
                var t = Path.Combine(dst, Path.GetFileName(f));
                if (!File.Exists(t)) File.Copy(f, t);
            }
        }
        catch { }
    }

    private static string ToFileUri(string path)
    {
        try
        {
            if (Uri.IsWellFormedUriString(path, UriKind.Absolute) &&
                (path.StartsWith("http", StringComparison.OrdinalIgnoreCase) || path.StartsWith("data:", StringComparison.OrdinalIgnoreCase)))
                return path;
            if (File.Exists(path)) return new Uri(Path.GetFullPath(path)).AbsoluteUri;
            return path.Replace("\\", "/");
        }
        catch
        {
            return path.Replace("\\", "/");
        }
    }

    private static string ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
        }
        catch { return ""; }
    }
}
