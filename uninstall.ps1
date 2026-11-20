#requires -Version 5.1
<#
    SerialHub uninstaller (invoked by 卸载.cmd)
    Removes: processes, scheduled tasks, firewall rules, shortcuts, install folder.
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'SerialHub'),
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$LogFile = Join-Path $env:ProgramData 'SerialHub-install.log'

function Log([string]$msg) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $msg
    try { Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8 } catch { }
    Write-Host $msg
}

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Stop-TargetProcesses {
    $prefix = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\') + '\'
    Get-Process SerialHub, hub4com, serialweb -ErrorAction SilentlyContinue |
        Where-Object {
            try { $_.Path -and $_.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) }
            catch { $false }
        } | Stop-Process -Force -ErrorAction SilentlyContinue
}

if (-not (Test-Admin)) {
    Log '需要管理员权限，正在申请提权…'
    try {
        Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-InstallDir', $InstallDir)
    }
    catch {
        Log ('提权失败或被取消：' + $_.Exception.Message)
    }
    if (-not $Quiet) { Read-Host '按回车关闭' }
    return
}

Log '=== SerialHub 开始卸载 ==='
try {
    Stop-TargetProcesses
    Start-Sleep -Milliseconds 600

    foreach ($t in @('SerialHub', 'SerialWeb')) {
        try { Unregister-ScheduledTask -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue } catch { }
    }

    foreach ($p in @(2101, 8080)) {
        & netsh advfirewall firewall delete rule name="SerialHub TCP $p" 2>$null | Out-Null
        Log "删除防火墙规则 TCP $p"
    }

    $dirs = @(
        [Environment]::GetFolderPath('CommonDesktopDirectory'),
        [Environment]::GetFolderPath('Desktop'),
        (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\SerialHub')
    )
    foreach ($dir in $dirs) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        $lnk = Join-Path $dir 'SerialHub 串口代理.lnk'
        if (Test-Path $lnk) { Remove-Item $lnk -Force; Log "删除快捷方式: $lnk" }
    }
    $smDir = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\SerialHub'
    if (Test-Path $smDir) { Remove-Item $smDir -Recurse -Force }

    if (Test-Path $InstallDir) {
        Remove-Item $InstallDir -Recurse -Force
        Log "已删除 $InstallDir"
    }
    else { Log "目录不存在，跳过：$InstallDir" }

    Log '=== 卸载完成 ==='
    Write-Host '卸载完成。' -ForegroundColor Green
}
catch {
    Log ('卸载失败: ' + $_.Exception.Message)
    Write-Host ('卸载失败：' + $_.Exception.Message) -ForegroundColor Red
}

if (-not $Quiet) { Read-Host '按回车关闭' }
