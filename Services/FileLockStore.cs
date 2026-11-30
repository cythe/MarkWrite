using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MarkWrite.Services;

/// <summary>
/// 跨进程「这个文件正被哪个窗口打开」的登记。
/// 不往笔记目录里放任何东西：锁文件统一放在 %LOCALAPPDATA%\MarkWrite\locks，按路径哈希命名，
/// 用 FileShare.None 独占打开 —— 别的进程拿不到就说明有人开着它。
/// 进程崩溃时句柄随之释放（文件还在但能重新抢到），不会留下永久死锁。
/// </summary>
public static class FileLockStore
{
    private static readonly Dictionary<string, FileStream> Held = new(StringComparer.OrdinalIgnoreCase);

    public static string LockDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarkWrite", "locks");

    private static string InfoPath(string filePath) => Path.ChangeExtension(LockPath(filePath), ".info");

    private static string LockPath(string filePath)
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(filePath).ToLowerInvariant()));
        return Path.Combine(LockDir, Convert.ToHexString(hash, 0, 10) + ".lock");
    }

    /// <summary>尝试占住这个文件。成功返回 true（之后要 Release）；失败说明别的窗口开着它。</summary>
    public static bool TryAcquire(string filePath)
    {
        try
        {
            if (Held.ContainsKey(filePath)) return true;
            Directory.CreateDirectory(LockDir);
            var lp = LockPath(filePath);
            var fs = new FileStream(lp, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            // 元信息写到旁边一个共享读的文件里：锁文件本身是独占打开的，别人读不到内容
            try
            {
                File.WriteAllText(InfoPath(filePath),
                    $"pid={Environment.ProcessId} time={DateTime.Now:yyyy-MM-dd HH:mm:ss}" + Environment.NewLine + "path=" + filePath + Environment.NewLine);
            }
            catch { }
            Held[filePath] = fs;
            return true;
        }
        catch (Exception ex)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "mw-lockerr.log"), DateTime.Now + " 抢锁失败 " + ex.Message + "\n"); } catch { }
            return false;
        }
    }

    /// <summary>别的窗口占着它时，读一下对方是谁（pid/时间），用于提示文案</summary>
    public static string? DescribeHolder(string filePath)
    {
        try
        {
            var ip = InfoPath(filePath);
            if (!File.Exists(ip)) return null;
            var text = File.ReadAllText(ip);
            var pid = "";
            foreach (var line in text.Split('\n'))
                if (line.StartsWith("pid=", StringComparison.Ordinal)) pid = line.Substring(4).Trim();
            return string.IsNullOrEmpty(pid) ? null : "pid " + pid;
        }
        catch { return null; }
    }

    public static void Release(string filePath)
    {
        if (!Held.TryGetValue(filePath, out var fs)) return;
        Held.Remove(filePath);
        try { fs.Dispose(); } catch { }
        try { File.Delete(LockPath(filePath)); } catch { }
        try { File.Delete(InfoPath(filePath)); } catch { }
    }

    public static void ReleaseAll()
    {
        foreach (var key in new List<string>(Held.Keys)) Release(key);
    }
}
