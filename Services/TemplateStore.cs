using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MarkWrite.Services;

public sealed record TemplateInfo(string Id, string Title, string Description, bool Builtin);

/// <summary>
/// 新建笔记的模板：内置几套骨架 + 用户自己的模板目录（默认 %LOCALAPPDATA%\MarkWrite\templates）。
/// 变量：{{title}} {{date}} {{time}} {{datetime}} {{weekday}} {{cursor}}
///       也可以写 {{date:yyyy年MM月dd日}} 这种自定义格式。
/// </summary>
public static partial class TemplateStore
{
    [GeneratedRegex(@"\{\{\s*(?<name>[a-zA-Z]+)\s*(?::(?<fmt>[^}]+))?\s*\}\}")]
    private static partial Regex VarRegex();

    public static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarkWrite", "templates");

    private static readonly (string Id, string Title, string Desc, string Body)[] Builtins =
    {
        ("builtin:blank", "空白", "只有标题", "# {{title}}\n\n{{cursor}}"),
        ("builtin:daily", "日记", "日期标题 + 今日待办 + 记录", "# {{date:yyyy-MM-dd}} {{weekday}}\n\n## 今日待办\n\n- [ ]\n\n## 记录\n\n{{cursor}}"),
        ("builtin:meeting", "会议记录", "时间/参与人/议题/结论/待办", "# {{title}}\n\n- 时间：{{date:yyyy-MM-dd HH:mm}}\n- 参与人：\n\n## 议题\n\n1. \n\n## 结论\n\n- \n\n## 待办\n\n- [ ] {{cursor}}"),
        ("builtin:reading", "读书笔记", "作者/评分/摘要/摘抄", "# {{title}}\n\n- 作者：\n- 评分：\n- 读完：{{date}}\n\n## 摘要\n\n{{cursor}}\n\n## 摘抄\n\n> \n"),
        ("builtin:weekly", "周报", "本周完成/进行中/下周计划", "# {{date:yyyy-MM-dd}} 周报\n\n## 本周完成\n\n- \n\n## 进行中\n\n- \n\n## 下周计划\n\n- {{cursor}}\n"),
    };

    public static List<TemplateInfo> List()
    {
        var list = Builtins.Select(b => new TemplateInfo(b.Id, b.Title, b.Desc, true)).ToList();
        try
        {
            if (Directory.Exists(Dir))
            {
                foreach (var f in Directory.EnumerateFiles(Dir, "*.md").OrderBy(f => f))
                    list.Add(new TemplateInfo("file:" + f, Path.GetFileNameWithoutExtension(f), "自定义模板", false));
            }
        }
        catch { }
        return list;
    }

    public static string? TemplateName(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return List().FirstOrDefault(t => t.Id == id)?.Title;
    }

    /// <summary>读模板正文；id 为空返回 null（= 不用模板）</summary>
    public static string? Read(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var builtin = Builtins.FirstOrDefault(b => b.Id == id);
        if (builtin.Id != null) return builtin.Body;
        if (id.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var path = id.Substring(5);
            try { return File.Exists(path) ? File.ReadAllText(path) : null; } catch { return null; }
        }
        return null;
    }

    /// <summary>套变量；cursor 返回 {{cursor}} 所在偏移（没有就是 -1）</summary>
    public static string Apply(string template, string title, string? filePath, DateTime now, out int cursor)
    {
        cursor = -1;
        if (string.IsNullOrEmpty(template)) return "";

        var sb = new StringBuilder();
        var last = 0;
        foreach (Match m in VarRegex().Matches(template))
        {
            sb.Append(template, last, m.Index - last);
            var name = m.Groups["name"].Value.ToLowerInvariant();
            var fmt = m.Groups["fmt"].Success ? m.Groups["fmt"].Value : null;
            string value;
            switch (name)
            {
                case "title": value = title; break;
                case "filename": value = string.IsNullOrEmpty(filePath) ? title : Path.GetFileNameWithoutExtension(filePath); break;
                case "date": value = now.ToString(string.IsNullOrWhiteSpace(fmt) ? "yyyy-MM-dd" : fmt); break;
                case "time": value = now.ToString(string.IsNullOrWhiteSpace(fmt) ? "HH:mm" : fmt); break;
                case "datetime": value = now.ToString(string.IsNullOrWhiteSpace(fmt) ? "yyyy-MM-dd HH:mm" : fmt); break;
                case "weekday": value = WeekdayCn(now); break;
                case "cursor":
                    cursor = sb.Length;
                    value = "";
                    break;
                default: value = m.Value; break;   // 不认识的变量原样留着
            }
            sb.Append(value);
            last = m.Index + m.Length;
        }
        sb.Append(template, last, template.Length - last);
        return sb.ToString();
    }

    private static string WeekdayCn(DateTime t) => t.DayOfWeek switch
    {
        DayOfWeek.Monday => "星期一",
        DayOfWeek.Tuesday => "星期二",
        DayOfWeek.Wednesday => "星期三",
        DayOfWeek.Thursday => "星期四",
        DayOfWeek.Friday => "星期五",
        DayOfWeek.Saturday => "星期六",
        _ => "星期日",
    };

    public static void EnsureDir()
    {
        try { Directory.CreateDirectory(Dir); } catch { }
    }
}
