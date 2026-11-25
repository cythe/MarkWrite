using System;
using System.IO;
using System.Windows;

namespace MarkWrite;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // UI 线程上未处理的异常：先落盘再退出。
        // 否则“右键一下窗口就没了”这类问题完全没有线索（没日志、没堆栈）。
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                var path = Path.Combine(Path.GetTempPath(), "mw-crash.log");
                File.AppendAllText(path,
                    "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====" + Environment.NewLine +
                    args.Exception + Environment.NewLine + Environment.NewLine);
            }
            catch { /* 写日志失败也不能再抛 */ }

            MessageBox.Show("出了个意外错误，程序要退出了：\n\n" + args.Exception.Message +
                            "\n\n详细堆栈已写到 %TEMP%\\mw-crash.log",
                "MarkWrite", MessageBoxButton.OK, MessageBoxImage.Error);
            // 不设 Handled：带着坏状态继续跑更容易把文档写坏，按原样退出
        };
    }
}
