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
        string? destHtmlPath = null, IReadOnlyDictionary<string, string>? imageOverrides = null)
    {
        var body0 = bodyHtml ?? "";
        var hasMath = body0.Contains("class=\"katex", StringComparison.Ordinal);
        var hasCode = body0.Contains("hljs", StringComparison.Ordinal);

        var css = new StringBuilder();
        css.AppendLine(ReadText(Path.Combine(editorDir, "editor.css")));
        if (hasMath) css.AppendLine(ReadText(Path.Combine(editorDir, "vendor", "katex", "katex.min.css")));
        if (hasCode)
            css.AppendLine(ReadText(Path.Combine(editorDir, "vendor",
                string.Equals(theme, "night", StringComparison.OrdinalIgnoreCase) ? "hljs-dark.css" : "hljs-light.css")));

        // 公式字体：只留 woff2 一条并内联成 data URI（woff/ttf 那两条删掉，否则体积翻三倍）
        if (hasMath)
            css = new StringBuilder(InlineKatexFonts(css.ToString(), Path.Combine(editorDir, "vendor", "katex", "fonts")));

        // 导出视图用静态排版，去掉编辑器里的滚动容器与源码态样式
        css.AppendLine(@"
html, body { overflow: auto !important; height: auto !important; }
#scroller { position: static !important; overflow: visible !important; }
#page { padding: 48px 0 80px 0 !important; margin: 0 auto !important; }
#editor { min-height: 0 !important; }
.blk { cursor: default; }
.findbar, .dropmask, .wiki-pop, .cm { display: none !important; }
@page { margin: 16mm 14mm; }
/* 分页：代码块、表格、图片、引用整块不劈开；标题别落在页底 */
pre, table, blockquote, figure, .md-image { break-inside: avoid; page-break-inside: avoid; }
h1, h2, h3, h4 { break-after: avoid; page-break-after: avoid; }
img { max-width: 100%; }
");

        var body = body0;
        // 图片转 data URI：导出的 HTML 拷到任何机器都能看，不依赖旁边的文件夹
        body = Regex.Replace(body, @"mw-img://local/([^""'\s>]+)", m =>
        {
            var abs = Uri.UnescapeDataString(m.Groups[1].Value);
            // 用户在大图压缩对话框里确认过的图，直接用压好的 data URI
            if (imageOverrides != null && imageOverrides.TryGetValue(abs, out var pre))
                return pre;
            return DataUri(abs) ?? ToFileUri(abs);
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

    /// <summary>把 KaTeX 的 @font-face 只留 woff2 一条，并内联成 data URI</summary>
    private static string InlineKatexFonts(string css, string fontsDir)
    {
        // src:url(fonts/X.woff2) format("woff2"),url(fonts/X.woff) format("woff"),url(fonts/X.ttf) format("truetype")
        var pattern = new Regex(
            @"url\(fonts/(?<f>[^)]+?\.woff2)\)\s*format\([""']woff2[""']\)" +
            @"(\s*,\s*url\(fonts/[^)]+?\)\s*format\([""'](?:woff|truetype)[""']\))+",
            RegexOptions.IgnoreCase);

        return pattern.Replace(css, m =>
        {
            var file = m.Groups["f"].Value;
            var uri = DataUri(Path.Combine(fontsDir, file), "font/woff2");
            return uri == null ? m.Value : "url(" + uri + ") format(\"woff2\")";
        });
    }

    private static string? DataUri(string path, string? mime = null)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            // 单张图超过 12MB 就不内联了（base64 还要再涨 33%）
            if (bytes.Length > 12 * 1024 * 1024) return null;
            mime ??= MimeOf(path);
            return "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
        }
        catch { return null; }
    }

    private static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream",
    };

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
