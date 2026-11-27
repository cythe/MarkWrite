using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MarkWrite.Services;

/// <summary>一条待办（- [ ] / - [x] / * [ ] / + [ ]，允许缩进和 blockquote）</summary>
public sealed record TodoItem(string Path, string Rel, int Line, bool Done, string Text)
{
    public string Display => Text;
}

/// <summary>扫全库的 - [ ] 待办，勾选后按行写回文件</summary>
public static partial class TodoScanner
{
    private static readonly string[] Exts = { ".md", ".markdown", ".mdown" };

    [GeneratedRegex(@"^(?<lead>\s*(?:>\s*)*)(?<bullet>[-*+])\s+\[(?<mark>[ xX])\]\s+(?<text>.*)$")]
    private static partial Regex TodoRegex();

    public static List<TodoItem> Scan(string root, bool includeDone = true)
    {
        var list = new List<TodoItem>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return list;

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
        catch { return list; }

        foreach (var f in files)
        {
            if (!Exts.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
            var rel = Path.GetRelativePath(root, f);
            if (rel.Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith(".", StringComparison.Ordinal))) continue;
            if (rel.StartsWith("assets" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;

            string[] lines;
            try { lines = TextCache.Get(f) ?? File.ReadAllLines(f); } catch { continue; }

            for (var i = 0; i < lines.Length; i++)
            {
                var m = TodoRegex().Match(lines[i]);
                if (!m.Success) continue;
                var done = m.Groups["mark"].Value is "x" or "X";
                if (!done || includeDone) list.Add(new TodoItem(f, rel, i + 1, done, m.Groups["text"].Value.Trim()));
            }
        }

        return list.OrderBy(t => t.Rel, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Line).ToList();
    }

    /// <summary>把某行（1-based）的 [ ] / [x] 翻转；找不到返回原文</summary>
    public static string ToggleInText(string text, int line1Based, bool done)
    {
        if (line1Based <= 0) return text;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var idx = line1Based - 1;
        if (idx >= lines.Length) return text;

        var line = lines[idx];
        var m = TodoRegex().Match(line);
        if (!m.Success) return text;

        var newMark = done ? "x" : " ";
        var g = m.Groups["mark"];
        lines[idx] = line.Substring(0, g.Index) + newMark + line.Substring(g.Index + g.Length);

        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var joined = string.Join(nl, lines);
        if (text.EndsWith("\n") && !joined.EndsWith(nl)) joined += nl;
        return joined;
    }
}
