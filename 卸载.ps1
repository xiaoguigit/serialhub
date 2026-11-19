#requires -Version 5.1
<#
    SerialHub 卸载脚本（管理员）
    删除：计划任务、防火墙规则、快捷方式、安装目录
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'SerialHub'),
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin)) {
    Write-Host '需要管理员权限，正在重新以管理员身份启动…' -ForegroundColor Yellow
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-InstallDir', $InstallDir)
    return
}

Write-Host '=== SerialHub 卸载 ===' -ForegroundColor Cyan

# stop everything
Get-Process SerialHub, hub4com, serialweb -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 600

# scheduled tasks
foreach ($t in @('SerialHub', 'SerialWeb')) {
    try { Unregister-ScheduledTask -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue } catch { }
}

# firewall
foreach ($p in @(2101, 8080)) {
    & netsh advfirewall firewall delete rule name="SerialHub TCP $p" 2>$null | Out-Null
}

# shortcuts
$lnkName = 'SerialHub 串口代理.lnk'
foreach ($dir in @([Environment]::GetFolderPath('Desktop'),
                   (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\SerialHub'))) {
    $p = Join-Path $dir $lnkName
    if (Test-Path $p) { Remove-Item $p -Force }
}
$smDir = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\SerialHub'
if (Test-Path $smDir) { Remove-Item $smDir -Recurse -Force }

# files
if (Test-Path $InstallDir) {
    Remove-Item $InstallDir -Recurse -Force
    Write-Host "已删除 $InstallDir" -ForegroundColor Green
}
else {
    Write-Host "目录不存在，跳过：$InstallDir"
}

Write-Host '卸载完成。' -ForegroundColor Cyan
if (-not $Quiet) { Read-Host '按回车关闭' }
