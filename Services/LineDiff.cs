using System;
using System.Collections.Generic;

namespace MarkWrite.Services;

public enum DiffKind { Same, Add, Remove }

public sealed record DiffLine(DiffKind Kind, string Text, int OldNo, int NewNo);

/// <summary>
/// 行级 diff（Myers，最短编辑脚本）。用在「恢复未保存的文档」里对比快照与磁盘内容。
/// 大文件保护：行数超过 20000 时退化成「整块对比」——只在差异首尾各留几行上下文，
/// 免得一个 5 MB 的文件把启动卡住。
/// </summary>
public static class LineDiff
{
    private const int MaxLines = 20000;

    public static List<DiffLine> Compute(string? oldText, string? newText)
    {
        var a = SplitLines(oldText ?? "");
        var b = SplitLines(newText ?? "");

        if (a.Length > MaxLines || b.Length > MaxLines)
            return Coarse(a, b);

        return Myers(a, b);
    }


    /// <summary>一段显示块：要么是折叠占位（FoldCount 行相同内容），要么是若干要显示的行</summary>
    public sealed record Hunk(bool IsFold, int FoldCount, List<DiffLine> Lines);

    /// <summary>只保留改动处上下 context 行的上下文，中间的相同行折起来（GitHub 那种）。</summary>
    public static List<Hunk> BuildHunks(List<DiffLine> lines, int context = 3)
    {
        var hunks = new List<Hunk>();
        if (lines.Count == 0) return hunks;

        var keep = new bool[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == DiffKind.Same) continue;
            var from = Math.Max(0, i - context);
            var to = Math.Min(lines.Count - 1, i + context);
            for (int j = from; j <= to; j++) keep[j] = true;
        }

        int idx = 0;
        while (idx < lines.Count)
        {
            if (keep[idx])
            {
                var run = new List<DiffLine>();
                while (idx < lines.Count && keep[idx]) run.Add(lines[idx++]);
                hunks.Add(new Hunk(false, 0, run));
            }
            else
            {
                var start = idx;
                while (idx < lines.Count && !keep[idx]) idx++;
                var count = idx - start;
                // 太短的相同段不值得折（折起来反而多一行，不如直接显示）
                if (count <= context * 2)
                {
                    var run = new List<DiffLine>();
                    for (int j = start; j < idx; j++) run.Add(lines[j]);
                    hunks.Add(new Hunk(false, 0, run));
                }
                else
                {
                    // 折叠段落也把行带上：展开时就地插入，不用重算 diff
                    var run = new List<DiffLine>();
                    for (int j = start; j < idx; j++) run.Add(lines[j]);
                    hunks.Add(new Hunk(true, count, run));
                }
            }
        }
        return hunks;
    }

    /// <summary>+"新增行数" / -"删除行数"</summary>
    public static (int Added, int Removed) Summary(IEnumerable<DiffLine> lines)
    {
        int add = 0, del = 0;
        foreach (var l in lines)
        {
            if (l.Kind == DiffKind.Add) add++;
            else if (l.Kind == DiffKind.Remove) del++;
        }
        return (add, del);
    }

    private static string[] SplitLines(string s) =>
        s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static List<DiffLine> Myers(string[] a, string[] b)
    {
        var outLines = new List<DiffLine>();
        // 标准 Myers：先求编辑脚本（-1 删除 / +1 添加 / 0 相同），再按行号展开
        var script = ShortestEditScript(a, b);
        int oldNo = 1, newNo = 1;
        foreach (var (kind, ai, bi) in script)
        {
            switch (kind)
            {
                case 0:
                    outLines.Add(new DiffLine(DiffKind.Same, a[ai], oldNo++, newNo++));
                    break;
                case -1:
                    outLines.Add(new DiffLine(DiffKind.Remove, a[ai], oldNo++, 0));
                    break;
                default:
                    outLines.Add(new DiffLine(DiffKind.Add, b[bi], 0, newNo++));
                    break;
            }
        }
        return outLines;
    }

    /// <summary>(kind, oldIndex, newIndex)；kind: 0 相同 / -1 只存在于旧 / 1 只存在于新</summary>
    private static List<(int Kind, int A, int B)> ShortestEditScript(string[] a, string[] b)
    {
        int n = a.Length, m = b.Length;
        int max = n + m;
        var v = new Dictionary<int, int> { [1] = 0 };
        var trace = new List<Dictionary<int, int>>();

        for (int d = 0; d <= max; d++)
        {
            trace.Add(new Dictionary<int, int>(v));
            for (int k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v.GetValueOrDefault(k - 1) < v.GetValueOrDefault(k + 1)))
                    x = v.GetValueOrDefault(k + 1);
                else
                    x = v.GetValueOrDefault(k - 1) + 1;

                int y = x - k;
                while (x < n && y < m && a[x] == b[y]) { x++; y++; }
                v[k] = x;

                if (x >= n && y >= m)
                    return Backtrack(trace, a, b, d);
            }
        }
        return Backtrack(trace, a, b, max);
    }

    private static List<(int, int, int)> Backtrack(List<Dictionary<int, int>> trace, string[] a, string[] b, int dEnd)
    {
        var ops = new List<(int, int, int)>();
        int x = a.Length, y = b.Length;

        for (int d = dEnd; d > 0; d--)
        {
            var vPrev = trace[d];
            int k = x - y;
            int prevK;
            if (k == -d || (k != d && vPrev.GetValueOrDefault(k - 1) < vPrev.GetValueOrDefault(k + 1)))
                prevK = k + 1;
            else
                prevK = k - 1;

            int prevX = vPrev.GetValueOrDefault(prevK);
            int prevY = prevX - prevK;

            while (x > prevX && y > prevY)
            {
                ops.Add((0, x - 1, y - 1));
                x--; y--;
            }
            if (d > 0)
            {
                if (x == prevX) ops.Add((1, -1, y - 1));      // 插入
                else ops.Add((-1, x - 1, -1));                // 删除
            }
            x = prevX; y = prevY;
        }

        while (x > 0 && y > 0) { ops.Add((0, x - 1, y - 1)); x--; y--; }
        ops.Reverse();
        return ops;
    }

    /// <summary>超大文件的兜底：只保留差异片段附近的上下文</summary>
    private static List<DiffLine> Coarse(string[] a, string[] b)
    {
        var res = new List<DiffLine>();
        int n = Math.Min(a.Length, b.Length);
        int start = 0;
        while (start < n && a[start] == b[start]) start++;
        int endA = a.Length - 1, endB = b.Length - 1;
        while (endA >= start && endB >= start && a[endA] == b[endB]) { endA--; endB--; }

        for (int i = Math.Max(0, start - 3); i < start; i++)
            res.Add(new DiffLine(DiffKind.Same, a[i], i + 1, i + 1));

        for (int i = start; i <= endA; i++)
            res.Add(new DiffLine(DiffKind.Remove, a[i], i + 1, 0));
        for (int i = start; i <= endB; i++)
            res.Add(new DiffLine(DiffKind.Add, b[i], 0, i + 1));

        for (int i = endA + 1; i < a.Length && i <= endA + 3; i++)
            res.Add(new DiffLine(DiffKind.Same, a[i], i + 1, i + 1));

        return res;
    }
}
