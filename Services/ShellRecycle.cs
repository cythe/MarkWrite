using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace MarkWrite.Services;

/// <summary>
/// 用 Windows Shell 把文件/文件夹送进系统回收站（FOF_ALLOWUNDO）。
/// 好处：任何位置都能用（桌面、别的盘），不用在笔记目录里建 .trash；
/// 代价：还原要在系统回收站里做（资源管理器），程序里没法逐条还原。
/// </summary>
public static class ShellRecycle
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>把路径送到系统回收站。返回 (成功, 错误信息)</summary>
    public static (bool Ok, string? Error) MoveToRecycleBin(IEnumerable<string> paths)
    {
        // pFrom 要求「路径\0路径\0\0」的双结尾格式
        var joined = string.Empty;
        var count = 0;
        foreach (var p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            var full = Path.GetFullPath(p);
            if (!File.Exists(full) && !Directory.Exists(full)) continue;
            joined += full + "\0";
            count++;
        }
        if (count == 0) return (false, "没有可删除的项目");
        joined += "\0";

        var op = new SHFILEOPSTRUCT
        {
            hwnd = IntPtr.Zero,
            wFunc = FO_DELETE,
            pFrom = joined,
            pTo = null,
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING),
        };

        try
        {
            var code = SHFileOperation(ref op);
            if (code != 0) return (false, "Shell 返回错误码 " + code);
            if (op.fAnyOperationsAborted) return (false, "操作被取消");
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>打开 Windows 自带的回收站</summary>
    public static void OpenRecycleBin()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder")
            {
                UseShellExecute = true,
            });
        }
        catch { }
    }
}
