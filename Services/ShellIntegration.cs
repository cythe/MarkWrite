using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MarkWrite.Services;

/// <summary>
/// 绿色（portable）版的 .md 文件关联。
///
/// 不写 HKLM、不需要管理员，全部落在 HKCU\Software\Classes：
///   HKCU\Software\Classes\MarkWrite.md\...         ProgID 本体（图标 + 打开命令）
///   HKCU\Software\Classes\Applications\MarkWrite.exe\...  让"打开方式"列表认得出应用名
///   HKCU\Software\Classes\.md\OpenWithProgids      把 ProgID 挂到 .md 的候选里
///
/// 注意：Win10/11 起系统用 UserChoice + 哈希保护默认程序，第三方程序**不允许**
/// 静默把自己设成默认。所以这里只做"登记 + 唤起系统选择框"，最后一步由用户在
/// 系统弹窗里勾"始终使用此应用"完成 —— 这也是 portable 程序唯一稳妥的做法。
/// </summary>
public static class ShellIntegration
{
    public const string ProgId = "MarkWrite.md";
    public const string Ext = ".md";

    static string ExePath
    {
        get
        {
            // 单文件发布时 Assembly.Location 是空串，用 ProcessPath 才拿得到真实 exe
            var p = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(p)) return p!;
            return Process.GetCurrentProcess().MainModule?.FileName ?? "";
        }
    }

    static string OpenCommand => "\"" + ExePath + "\" \"%1\"";

    /// <summary>登记（幂等）。已经在登记且路径没变就不动注册表。</summary>
    public static bool Register()
    {
        try
        {
            var exe = ExePath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;

            using (var prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
            {
                prog.SetValue(null, "Markdown 文档");
                prog.SetValue("FriendlyTypeName", "Markdown 文档");
                prog.SetValue("AlwaysShowExt", "");
                prog.SetValue("PerceivedType", "text");
                using var icon = prog.CreateSubKey("DefaultIcon");
                icon.SetValue(null, "\"" + exe + "\",0");
                using var cmd = prog.CreateSubKey(@"shell\open\command");
                cmd.SetValue(null, OpenCommand);
                using var appName = prog.CreateSubKey(@"shell\open");
                appName.SetValue("FriendlyAppName", "MarkWrite");
            }

            // 让"打开方式"里显示成 MarkWrite 而不是孤立路径
            using (var apps = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\MarkWrite.exe"))
            {
                apps.SetValue("FriendlyAppName", "MarkWrite");
                using (var icon = apps.CreateSubKey("DefaultIcon")) icon.SetValue(null, "\"" + exe + "\",0");
                using (var cmd = apps.CreateSubKey(@"shell\open\command")) cmd.SetValue(null, OpenCommand);
                using (var types = apps.CreateSubKey("SupportedTypes")) types.SetValue(Ext, "");
            }

            // .md 的候选打开方式里挂上自己（不动 UserChoice，那是系统的）
            using (var owp = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + Ext + @"\OpenWithProgids"))
            {
                owp.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.Binary);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log("Register 失败: " + ex.Message);
            return false;
        }
    }

    /// <summary>当前登记的命令是不是指向这个 exe（绿色版被搬走以后就会是 false）。</summary>
    public static bool IsRegisteredForThisExe()
    {
        try
        {
            using var cmd = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ProgId + @"\shell\open\command");
            var v = cmd?.GetValue(null) as string;
            return string.Equals(v, OpenCommand, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }


    /// <summary>
    /// 撤销登记（绿色版"卸载"用）：删掉 ProgID、Applications 项和 .md 里的候选。
    /// 只动自己写的那几个键，不碰别的程序，也不碰系统 UserChoice。
    /// </summary>
    public static bool Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ProgId, false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Applications\MarkWrite.exe", false);
            using (var owp = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + Ext + @"\OpenWithProgids", true))
                owp?.DeleteValue(ProgId, false);
            return true;
        }
        catch (Exception ex)
        {
            Log("Unregister 失败: " + ex.Message);
            return false;
        }
    }

    /// <summary>开发时（bin/Debug、bin/Release）别抢关联，免得调试版把绿色版的关联改跑偏。</summary>
    public static bool IsDevBuild()
    {
        var p = ExePath.Replace('/', '\\');
        return p.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
            || p.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 唤起系统"打开方式"对话框（带"始终使用此应用"勾选框），
    /// 用户勾一下就真正变成默认程序。file 为空时退化成打开默认应用设置页。
    /// </summary>
    public static void PromptUserToChoose(IntPtr owner, string? file)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file))
        {
            OpenDefaultAppsSettings();
            return;
        }
        var info = new OPENASINFO
        {
            pcszFile = file!,
            pcszClass = null,
            oaifInFlags = OAIF_ALLOW_REGISTRATION | OAIF_REGISTER_EXT | OAIF_HIDE_REGISTRATION,
        };
        var hr = SHOpenWithDialog(owner, ref info);
        if (hr != 0) OpenDefaultAppsSettings();
    }

    public static void OpenDefaultAppsSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
        catch (Exception ex) { Log("打开默认应用设置失败: " + ex.Message); }
    }

    /* ---------------- shell32 ---------------- */

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENASINFO
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? pcszFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pcszClass;
        public uint oaifInFlags;
    }

    private const uint OAIF_ALLOW_REGISTRATION = 0x00000001;
    private const uint OAIF_REGISTER_EXT = 0x00000002;
    private const uint OAIF_HIDE_REGISTRATION = 0x00000020;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHOpenWithDialog(IntPtr hwndParent, ref OPENASINFO poainfo);

    static void Log(string msg)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("MW_DEBUG") != "1") return;
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "mw-debug.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " SHELL " + msg + Environment.NewLine);
        }
        catch { }
    }
}
