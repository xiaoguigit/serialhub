#requires -Version 5.1
<#
    SerialHub 一键安装脚本
    用法（双击 安装.cmd 即可，或在管理员 PowerShell 中）：
        .\安装.ps1                       # 安装到 Program Files，建快捷方式和防火墙规则
        .\安装.ps1 -InstallDir D:\Apps\SerialHub
        .\安装.ps1 -Autostart            # 同时设为开机自启
    卸载：运行安装目录下的 卸载.cmd，或 .\卸载.ps1
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'SerialHub'),
    [switch]$Autostart,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$Source = Split-Path -Parent $PSCommandPath

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin)) {
    Write-Host '需要管理员权限，正在重新以管理员身份启动…' -ForegroundColor Yellow
    $argsList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath,
                  '-InstallDir', $InstallDir)
    if ($Autostart) { $argsList += '-Autostart' }
    if ($Quiet) { $argsList += '-Quiet' }
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList $argsList
    return
}

Write-Host '=== SerialHub 安装 ===' -ForegroundColor Cyan
Write-Host "源目录 : $Source"
Write-Host "目标   : $InstallDir"

# 1) copy payload
if (Test-Path $InstallDir) {
    Write-Host '目标目录已存在，先停止正在运行的实例…'
    Get-Process SerialHub, hub4com, serialweb -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 600
}
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$include = @('SerialHub.exe', 'VERSION', 'README.md', '使用说明.txt', 'serialhub.ps1',
             'bin', 'web', 'clients', 'etc', 'docs')
foreach ($item in $include) {
    $src = Join-Path $Source $item
    if (-not (Test-Path $src)) { continue }
    Copy-Item $src -Destination $InstallDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path (Join-Path $InstallDir 'logs') | Out-Null
# sources are not needed at runtime
Get-ChildItem (Join-Path $InstallDir 'web') -Filter *.cs -ErrorAction SilentlyContinue | Remove-Item -Force
Write-Host '文件已复制' -ForegroundColor Green

# 2) shortcuts
$ws = New-Object -ComObject WScript.Shell
$lnkName = 'SerialHub 串口代理.lnk'
foreach ($dir in @([Environment]::GetFolderPath('Desktop'),
                   (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\SerialHub'))) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $sc = $ws.CreateShortcut((Join-Path $dir $lnkName))
    $sc.TargetPath = Join-Path $InstallDir 'SerialHub.exe'
    $sc.WorkingDirectory = $InstallDir
    $sc.IconLocation = (Join-Path $InstallDir 'SerialHub.exe') + ',0'
    $sc.Description = '串口网络代理：选择串口/波特率，一键启停'
    $sc.Save()
}
Write-Host '快捷方式已创建（桌面 + 开始菜单）' -ForegroundColor Green

# 3) firewall
$ver = if (Test-Path (Join-Path $InstallDir 'VERSION')) { (Get-Content (Join-Path $InstallDir 'VERSION') -Raw).Trim() } else { '' }
$tcpPort = 2101; $webPort = 8080
$ini = Join-Path $InstallDir 'etc\serialhub.ini'
if (Test-Path $ini) {
    $m = Select-String -Path $ini -Pattern '^tcp_port\s*=\s*(\d+)' | Select-Object -First 1
    if ($m) { $tcpPort = [int]$m.Matches[0].Groups[1].Value }
    $m = Select-String -Path $ini -Pattern '^port\s*=\s*(\d+)' | Select-Object -First 1
    if ($m) { $webPort = [int]$m.Matches[0].Groups[1].Value }
}
foreach ($p in @($tcpPort, $webPort)) {
    $name = "SerialHub TCP $p"
    & netsh advfirewall firewall delete rule name="$name" 2>$null | Out-Null
    & netsh advfirewall firewall add rule name="$name" dir=in action=allow protocol=TCP localport=$p profile=any | Out-Null
}
Write-Host "防火墙已放行 TCP $tcpPort (串口) 和 $webPort (监控页)" -ForegroundColor Green

# 4) optional autostart
if ($Autostart) {
    & (Join-Path $InstallDir 'serialhub.ps1') autostart on | Out-Null
    Write-Host '已设置为开机自启' -ForegroundColor Green
}

# 5) report
$ip = (Get-NetIPAddress -AddressFamily IPv4 |
       Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } |
       Select-Object -First 1).IPAddress
Write-Host ''
Write-Host '安装完成。' -ForegroundColor Cyan
Write-Host ("  程序   : " + (Join-Path $InstallDir 'SerialHub.exe'))
if ($ip) { Write-Host ("  监控页 : http://{0}:{1}/" -f $ip, $webPort) }
Write-Host  '  用法   : 双击桌面「SerialHub 串口代理」→ 选串口/波特率 → 启动代理'
if (-not $Quiet) {
    Write-Host ''
    Read-Host '按回车关闭'
}
