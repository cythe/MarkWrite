# MarkWrite 绿色版：撤销 .md 文件关联
#
# 只删 MarkWrite 自己写的那几项（HKCU），不动别的程序。
# 如果 .md 的默认程序正好被设成了 MarkWrite，会顺手把这个"默认"复位，
# 免得残留一个指向已删除程序的关联（双击 .md 变成没反应）。
#
# 用法：双击 uninstall.cmd。

$ErrorActionPreference = 'Stop'
# 控制台按 UTF-8 输出，中文提示在 cmd 窗口里才不会乱码
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$progId = 'MarkWrite.md'
$classes = 'HKCU:\Software\Classes'

Write-Host "正在撤销 MarkWrite 的 .md 关联…" -ForegroundColor Cyan

# 1) 默认程序是不是指向我们：是的话把这个 UserChoice 复位
#    （UserChoice 带哈希保护，正规做法只能整条删除让系统重新问用户）
$userChoice = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.md\UserChoice'
if (Test-Path $userChoice) {
    $cur = (Get-ItemProperty -Path $userChoice -ErrorAction SilentlyContinue).ProgId
    if ($cur -eq $progId) {
        Remove-Item -Path $userChoice -Recurse -Force
        Write-Host "  已复位 .md 的默认程序（下次双击会重新询问）"
    }
}

# 2) 删 ProgID、Applications 项、候选列表里的自己
foreach ($key in @(
    "$classes\$progId",
    "$classes\Applications\MarkWrite.exe"
)) {
    if (Test-Path $key) {
        Remove-Item -Path $key -Recurse -Force
        Write-Host "  删除 $key"
    }
}

$owp = "$classes\.md\OpenWithProgids"
if (Test-Path $owp) {
    $names = (Get-Item -Path $owp).Property
    if ($names -contains $progId) {
        Remove-ItemProperty -Path $owp -Name $progId -Force
        Write-Host "  从 .md 候选打开方式里移除 MarkWrite"
    }
}

# 3) 刷新资源管理器
Add-Type -Namespace Win32 -Name Shell -MemberDefinition @'
[DllImport("shell32.dll")] public static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
'@
[Win32.Shell]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)

Write-Host "完成：关联已撤销。现在可以直接删掉 MarkWrite 文件夹了。" -ForegroundColor Green
