# MarkWrite 绿色版：登记 .md 文件关联
#
# 只写 HKCU（当前用户），不需要管理员权限，不装任何服务、不写 HKLM，也不复制文件。
# 想撤销请运行同目录的 uninstall.cmd。
#
# 用法：双击 install.cmd，或在 PowerShell 里跑：
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1

$ErrorActionPreference = 'Stop'
# 控制台按 UTF-8 输出，中文提示在 cmd 窗口里才不会乱码
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root 'MarkWrite.exe'
if (-not (Test-Path $exe)) {
    Write-Host "找不到 MarkWrite.exe —— 请把本脚本和 MarkWrite.exe 放在同一个文件夹里。" -ForegroundColor Red
    exit 1
}

$progId = 'MarkWrite.md'
$classes = 'HKCU:\Software\Classes'
$openCmd = '"' + $exe + '" "%1"'

function Set-Key($path) {
    if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
}
function Set-Default($path, $value) {
    Set-Key $path
    Set-Item -Path $path -Value $value -Force
}

Write-Host "登记 MarkWrite 到 .md 的打开方式…" -ForegroundColor Cyan
Write-Host "  程序：$exe"

# 1) ProgID 本体：类型名、图标、打开命令
Set-Default "$classes\$progId" 'Markdown 文档'
Set-Key "$classes\$progId"
Set-ItemProperty "$classes\$progId" -Name 'FriendlyTypeName' -Value 'Markdown 文档'
Set-ItemProperty "$classes\$progId" -Name 'PerceivedType' -Value 'text'
Set-Default "$classes\$progId\DefaultIcon" ('"' + $exe + '",0')
Set-Default "$classes\$progId\shell\open\command" $openCmd
Set-ItemProperty "$classes\$progId\shell\open" -Name 'FriendlyAppName' -Value 'MarkWrite'

# 2) 让"打开方式"列表里显示成 MarkWrite，而不是一条裸路径
Set-Key "$classes\Applications\MarkWrite.exe"
Set-ItemProperty "$classes\Applications\MarkWrite.exe" -Name 'FriendlyAppName' -Value 'MarkWrite'
Set-Default "$classes\Applications\MarkWrite.exe\DefaultIcon" ('"' + $exe + '",0')
Set-Default "$classes\Applications\MarkWrite.exe\shell\open\command" $openCmd
Set-Key "$classes\Applications\MarkWrite.exe\SupportedTypes"
Set-ItemProperty "$classes\Applications\MarkWrite.exe\SupportedTypes" -Name '.md' -Value ''

# 3) 挂到 .md 的候选打开方式（不动系统 UserChoice，那是用户的选择）
Set-Key "$classes\.md\OpenWithProgids"
New-ItemProperty -Path "$classes\.md\OpenWithProgids" -Name $progId -PropertyType Binary -Value ([byte[]]@()) -Force | Out-Null

# 4) 通知资源管理器刷新关联
Add-Type -Namespace Win32 -Name Shell -MemberDefinition @'
[DllImport("shell32.dll")] public static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
'@
[Win32.Shell]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)

Write-Host "完成：MarkWrite 已经出现在 .md 的『打开方式』列表里。" -ForegroundColor Green
Write-Host ""
Write-Host "接下来如果要让它成为默认程序，请你自己操作一次（Windows 只允许用户确认）："
Write-Host "  方法一：右键任意 .md 文件 → 打开方式 → 选择其他应用 → MarkWrite → 勾选『始终使用』"
Write-Host "  方法二：设置 → 应用 → 默认应用 → 按文件类型选择默认值 → 找到 .md → 选 MarkWrite"
Write-Host "（不做这一步也能用：以后右键 .md → 打开方式 里就能看到 MarkWrite。）"
