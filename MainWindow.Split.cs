using System;
using System.IO;
using System.Windows;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    private string _splitMode = "off";          // off | same | other
    private string? _splitOtherPath;

    /// <summary>左右对照：同一篇文档，右边只读镜像，滚动按比例联动</summary>
    private void SplitSameDoc()
    {
        _splitMode = "same";
        _splitOtherPath = null;
        Send(new { cmd = "split", mode = "same", title = "同一文档（只读对照）", ratio = _settings.SplitRatio });
        Toast("左右对照：右边是只读镜像");
    }

    /// <summary>并排另一篇：选一个 md，右边只读显示（左边仍然编辑当前这篇）</summary>
    private void SplitOpenOther()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "并排打开另一篇",
            Filter = "Markdown (*.md;*.markdown;*.mdown)|*.md;*.markdown;*.mdown|所有文件 (*.*)|*.*",
        };
        if (Directory.Exists(_folderRoot)) dlg.InitialDirectory = _folderRoot;
        if (dlg.ShowDialog() != true) return;

        try
        {
            var text = File.ReadAllText(dlg.FileName);
            _splitMode = "other";
            _splitOtherPath = dlg.FileName;
            Send(new
            {
                cmd = "split",
                mode = "other",
                md = text,
                title = Path.GetFileName(dlg.FileName),
                ratio = _settings.SplitRatio,
            });
        }
        catch (Exception ex)
        {
            Toast("打不开：" + ex.Message);
        }
    }

    private void SplitOff()
    {
        _splitMode = "off";
        _splitOtherPath = null;
        Send(new { cmd = "split", mode = "off" });
    }

    /// <summary>切标签后把分屏内容重新送一遍（右边不会跟着切换，除非是「同一文档」模式）</summary>
    private void ReapplySplit()
    {
        if (_splitMode == "same")
            Send(new { cmd = "split", mode = "same", title = "同一文档（只读对照）", ratio = _settings.SplitRatio });
        else if (_splitMode == "other" && !string.IsNullOrEmpty(_splitOtherPath))
        {
            try
            {
                Send(new
                {
                    cmd = "split",
                    mode = "other",
                    md = File.ReadAllText(_splitOtherPath!),
                    title = Path.GetFileName(_splitOtherPath!),
                    ratio = _settings.SplitRatio,
                });
            }
            catch { }
        }
    }
}
