using System;
using System.Collections.Generic;
using System.Linq;

namespace MarkWrite.Services;

/// <summary>
/// 一条命令。Kind=Host 的可以由宿主执行（可注册系统热键、可出现在命令面板）；
/// Kind=Editor 的必须在编辑器里跑（涉及选区/文档结构），只出现在面板，不注册热键。
/// </summary>
public sealed record CommandSpec(
    string Id,
    string Title,
    string Group,
    string? Gesture,        // 默认键位，可为 null（只在面板里跑）
    string Keywords,        // 额外搜索词（英文、别名、拼音首字母）
    string Kind,            // "host" | "editor"
    Action Run,
    bool InMenu = false);

/// <summary>命令面板的搜索打分：标题 / 关键字 / 键位 / id 都能命中</summary>
public static class CommandMatcher
{
    public static int Score(CommandSpec c, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return 1;
        var q = query.Trim().ToLowerInvariant();
        var title = c.Title.ToLowerInvariant();
        var kw = c.Keywords.ToLowerInvariant();
        var gesture = (c.Gesture ?? "").ToLowerInvariant();
        var id = c.Id.ToLowerInvariant();

        if (title.StartsWith(q)) return 100;
        if (title.Contains(q)) return 80;
        if (kw.Split(' ').Any(k => k.StartsWith(q))) return 60;
        if (kw.Contains(q)) return 40;
        if (gesture.Replace(" ", "").Contains(q.Replace(" ", ""))) return 30;
        if (id.Contains(q)) return 20;

        // 子序列匹配：输入 xjd 能命中「新建文档」这类
        var i = 0;
        foreach (var ch in title)
        {
            if (i < q.Length && ch == q[i]) i++;
        }
        return i == q.Length ? 10 : 0;
    }

    /// <summary>"Ctrl+Shift+K" → (mods, vk)；认不出返回 null</summary>
    public static (uint Mods, uint Vk)? ParseChord(string? chord)
    {
        if (string.IsNullOrWhiteSpace(chord)) return null;
        uint mods = 0;
        uint vk = 0;
        foreach (var raw in chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = raw.ToLowerInvariant();
            switch (part)
            {
                case "ctrl" or "control": mods |= 0x0002; break;
                case "shift": mods |= 0x0004; break;
                case "alt": mods |= 0x0001; break;
                case "win" or "meta": mods |= 0x0008; break;
                default:
                    if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                        vk = char.ToUpperInvariant(part[0]);
                    else
                    {
                        vk = part switch
                        {
                            "f1" => 0x70, "f2" => 0x71, "f3" => 0x72, "f4" => 0x73,
                            "f5" => 0x74, "f6" => 0x75, "f7" => 0x76, "f8" => 0x77,
                            "f9" => 0x78, "f10" => 0x79, "f11" => 0x7A, "f12" => 0x7B,
                            "tab" => 0x09, "space" => 0x20, "enter" => 0x0D, "esc" or "escape" => 0x1B,
                            "left" => 0x25, "up" => 0x26, "right" => 0x27, "down" => 0x28,
                            "home" => 0x24, "end" => 0x23, "pageup" => 0x21, "pagedown" => 0x22,
                            "delete" or "del" => 0x2E, "backspace" => 0x08,
                            "," => 0xBC, "." => 0xBE, "/" => 0xBF, ";" => 0xBA, "`" => 0xC0,
                            "-" => 0xBD, "=" => 0xBB, "[" => 0xDB, "]" => 0xDD, "\\" => 0xDC,
                            _ => 0,
                        };
                    }
                    break;
            }
        }
        if (vk == 0) return null;
        return (mods, vk);
    }
}
