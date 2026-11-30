using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using MarkWrite.Services;

namespace MarkWrite;

public partial class MainWindow
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int HotkeyBase = 0x5100;
    private readonly Dictionary<int, CommandSpec> _hotkeyMap = new();
    private readonly List<int> _hotkeyRegistered = new();
    private bool _hotkeysOn;

    /// <summary>
    /// 把「宿主命令」的键位注册成系统热键（只在窗口激活时注册，切走就注销）。
    /// 两个好处：
    /// 1) 中文输入法在 IME 层就把 Ctrl+Shift+F 之类的组合吃掉了，页面收不到 keydown —— 系统热键先到手；
    /// 2) 「系统快捷键冲突」变成可检测的：RegisterHotKey 返回 false 就是被别人占了，会写进日志。
    /// 一个命令可以用 " / " 写多个键位（例如搜索：Ctrl+Shift+F / Ctrl+Alt+F）。
    /// </summary>
    private void HookCommandHotkeys()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        HwndSource.FromHwnd(handle)?.AddHook(HotkeyWndProc);
        if (IsActive) RegisterCommandHotkeys(true);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        RegisterCommandHotkeys(true);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        RegisterCommandHotkeys(false);
    }

    private void RegisterCommandHotkeys(bool on)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (!on)
        {
            foreach (var id in _hotkeyRegistered) UnregisterHotKey(hwnd, id);
            _hotkeyRegistered.Clear();
            _hotkeyMap.Clear();
            _hotkeysOn = false;
            return;
        }
        if (_hotkeysOn) return;

        var idNext = HotkeyBase;
        var failed = new List<string>();
        foreach (var cmd in BuildCommands().Where(c => c.Kind == "host"))
        {
            var gesture = EffectiveGesture(cmd);
            if (string.IsNullOrWhiteSpace(gesture)) continue;
            foreach (var chord in gesture.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parsed = CommandMatcher.ParseChord(chord);
                if (parsed == null) { failed.Add(cmd.Id + "=?" + chord); continue; }
                var id = idNext++;
                if (RegisterHotKey(hwnd, id, parsed.Value.Mods | MOD_NOREPEAT, parsed.Value.Vk))
                {
                    _hotkeyRegistered.Add(id);
                    _hotkeyMap[id] = cmd;
                }
                else
                {
                    failed.Add(cmd.Id + "=" + chord);
                }
            }
        }
        _hotkeysOn = true;
        MWLOG($"HOTKEYS 注册 {_hotkeyRegistered.Count} 个" + (failed.Count > 0 ? "，被占用/解析失败：" + string.Join(", ", failed) : ""));
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY) return IntPtr.Zero;
        if (!_hotkeyMap.TryGetValue(wParam.ToInt32(), out var cmd)) return IntPtr.Zero;
        handled = true;
        ExecuteCommand(cmd);
        return IntPtr.Zero;
    }

    /// <summary>设置里改完键位后重新注册</summary>
    private void ReloadCommandHotkeys()
    {
        RegisterCommandHotkeys(false);
        if (IsActive) RegisterCommandHotkeys(true);
    }
}
