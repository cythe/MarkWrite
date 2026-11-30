using System;
using System.IO;

namespace MarkWrite.Services;

/// <summary>
/// 图片落盘位置。两种模式：
///   assets       → 文档旁的 assets/（多篇笔记共用，默认）
///   doc-assets   → 文档旁的「&lt;文件名&gt;.assets/」，一篇一个目录，便于整篇搬走
/// 链接一律是相对文档目录的路径 —— 便携版不写绝对路径，整个目录拷走还能用。
/// 老配置里的 "fixed" 现在按 assets 处理（自定义目录随便携化取消）。
/// </summary>
public static class ImageStore
{
    public static (string Dir, string Prefix) Resolve(string? notePath, string? docDir,
        string mode, string noteName)
    {
        var dir = !string.IsNullOrEmpty(docDir)
            ? docDir
            : (notePath != null ? (Path.GetDirectoryName(notePath) ?? "") : "");
        if (string.IsNullOrEmpty(dir))
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MarkWrite");

        if (mode == "doc-assets")
        {
            var folder = (string.IsNullOrEmpty(noteName) ? "未命名" : noteName) + ".assets";
            return (Path.Combine(dir, folder), Uri.EscapeDataString(folder).Replace("%2F", "/") + "/");
        }

        return (Path.Combine(dir, "assets"), "assets/");
    }

    /// <summary>把绝对目录换成「相对文档目录」的链接前缀；跨盘/上级目录就退回绝对路径</summary>
    private static string RelativePrefix(string docDir, string absDir)
    {
        try
        {
            var rel = Path.GetRelativePath(docDir, absDir);
            // 跨盘的相对路径会变成绝对路径（C:\...），那种只能写绝对路径；
            // 其余（包括 ../media 这种上级目录）都用相对路径 —— markdown 能用，页面也能解析
            if (Path.IsPathRooted(rel))
                return absDir.Replace('\\', '/').TrimEnd('/') + "/";
            if (rel == ".") return "";
            return rel.Replace('\\', '/').TrimEnd('/') + "/";
        }
        catch
        {
            return absDir.Replace('\\', '/').TrimEnd('/') + "/";
        }
    }
}
