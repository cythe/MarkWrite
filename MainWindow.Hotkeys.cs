using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MarkWrite;

public partial class MainWindow
{
    private const int WM_HOTKEY = 0x0312;
    private const int HotkeySearch = 0x4D57;   // 随便一个本窗口内唯一的值
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private bool _searchHotkeyOn;
    private bool _searchAltHotkeyOn;

    /// <summary>
    /// Ctrl+Shift+F / Ctrl+Alt+F 用 RegisterHotKey 注册。
    /// 原因：中文输入法会把 Ctrl+Shift+F 当成「简繁切换」吃掉，页面根本收不到 keydown，
    /// 于是「输入法在英文状态才能搜索」。注册成系统热键后按键先到我们这里，输入法抢不走。
    /// 只在窗口激活时注册，避免全局抢占。
    /// </summary>
    private void HookSearchHotkeys()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        HwndSource.FromHwnd(handle)?.AddHook(HotkeyWndProc);
        if (IsActive) SetSearchHotkeys(true);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        SetSearchHotkeys(true);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        SetSearchHotkeys(false);
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && (wParam.ToInt32() == HotkeySearch || wParam.ToInt32() == HotkeySearch + 1))
        {
            handled = true;
            ShowFolderSearch();
        }
        return IntPtr.Zero;
    }

    private void SetSearchHotkeys(bool on)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (on)
        {
            // 主：Ctrl+Shift+F；备：Ctrl+Alt+F（万一输入法把主热键也注册了）
            _searchHotkeyOn = RegisterHotKey(hwnd, HotkeySearch, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, 0x46);
            _searchAltHotkeyOn = RegisterHotKey(hwnd, HotkeySearch + 1, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x46);
            MWLOG($"HOTKEY Ctrl+Shift+F={_searchHotkeyOn} Ctrl+Alt+F={_searchAltHotkeyOn}");
        }
        else
        {
            if (_searchHotkeyOn) { UnregisterHotKey(hwnd, HotkeySearch); _searchHotkeyOn = false; }
            if (_searchAltHotkeyOn) { UnregisterHotKey(hwnd, HotkeySearch + 1); _searchAltHotkeyOn = false; }
        }
    }
}
