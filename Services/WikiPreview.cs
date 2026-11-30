using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkWrite.Services;

/// <summary>
/// 双链悬停预览：给定笔记路径，摘出开头几行；带 #锚点 时摘那个标题下面的内容。
/// 带 (mtime, length) 的浅缓存 —— 悬停很频繁，每次读盘不划算。
/// </summary>
public static class WikiPreview
{
    private sealed record Cached(DateTime Mtime, long Length, string Body);

    private static readonly Dictionary<string, Cached> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex HeadingRe = new(@"^(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled);

    /// <summary>取预览正文；anchor 为空时取开头，否则取该标题下的内容</summary>
    public static string Body(string path, string? anchor, int maxLines = 12)
    {
        var key = path + "|" + (anchor ?? "");
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return "";
            if (Cache.TryGetValue(key, out var c) && c.Mtime == fi.LastWriteTimeUtc && c.Length == fi.Length)
                return c.Body;

            var lines = File.ReadAllLines(path);
            var body = string.IsNullOrWhiteSpace(anchor)
                ? Head(lines, maxLines)
                : Section(lines, anchor!, maxLines);

            Cache[key] = new Cached(fi.LastWriteTimeUtc, fi.Length, body);
            return body;
        }
        catch (Exception ex)
        {
            return "（读不出来：" + ex.Message + "）";
        }
    }

    /// <summary>开头几行：跳过 frontmatter 和第一个标题</summary>
    private static string Head(string[] lines, int maxLines)
    {
        var start = 0;
        // 跳过 YAML frontmatter
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            for (var i = 1; i < lines.Length; i++)
                if (lines[i].Trim() == "---") { start = i + 1; break; }
        }

        var picked = new List<string>();
        var skippedFirstHeading = false;
        for (var i = start; i < lines.Length && picked.Count < maxLines; i++)
        {
            var line = lines[i];
            if (!skippedFirstHeading && HeadingRe.IsMatch(line) && picked.Count == 0)
            {
                skippedFirstHeading = true;
                continue;
            }
            picked.Add(line.TrimEnd());
        }
        return Trim(picked);
    }

    /// <summary>某个标题下的内容（到下一个同级或更高级标题为止）</summary>
    private static string Section(string[] lines, string anchor, int maxLines)
    {
        var want = anchor.Trim().TrimStart('#').Trim();
        var startLevel = 0;
        var startIndex = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var m = HeadingRe.Match(lines[i]);
            if (!m.Success) continue;
            var title = m.Groups[2].Value.Trim();
            if (string.Equals(title, want, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Normalize(title), Normalize(want), StringComparison.OrdinalIgnoreCase))
            {
                startLevel = m.Groups[1].Value.Length;
                startIndex = i + 1;
                break;
            }
        }

        if (startIndex < 0) return "";

        var picked = new List<string>();
        for (var i = startIndex; i < lines.Length && picked.Count < maxLines; i++)
        {
            var m = HeadingRe.Match(lines[i]);
            if (m.Success && m.Groups[1].Value.Length <= startLevel) break;
            picked.Add(lines[i].TrimEnd());
        }
        return Trim(picked);
    }

    /// <summary>中文标点、空格差异不影响匹配（"标题 一" 和 "标题一" 视为同一个）</summary>
    private static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch)) continue;
            if (ch is '：' or ':' or '，' or ',' or '。' or '.') continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string Trim(List<string> lines)
    {
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1])) lines.RemoveAt(lines.Count - 1);
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0])) lines.RemoveAt(0);
        return string.Join("\n", lines);
    }
}
