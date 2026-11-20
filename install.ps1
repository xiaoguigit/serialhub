#requires -Version 5.1
<#
    SerialHub installer (invoked by 安装.cmd)

    .\install.ps1                        install to Program Files
    .\install.ps1 -InstallDir D:\Apps\SerialHub
    .\install.ps1 -Autostart             also start at boot
    .\install.ps1 -Quiet                 no pause prompts (for scripting)

    A log is always written to: %ProgramData%\SerialHub-install.log
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'SerialHub'),
    [switch]$Autostart,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$Source  = Split-Path -Parent $PSCommandPath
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

# ---------------------------------------------------------------- elevation
if (-not (Test-Admin)) {
    Log '需要管理员权限，正在申请提权（如果弹出 UAC 请点"是"）…'
    $argsList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath,
                  '-InstallDir', $InstallDir)
    if ($Autostart) { $argsList += '-Autostart' }
    if ($Quiet)     { $argsList += '-Quiet' }
    try {
        $p = Start-Process powershell.exe -Verb RunAs -PassThru -Wait -ArgumentList $argsList
        Log ('提权进程已结束，退出码=' + $p.ExitCode)
    }
    catch {
        Log ('提权失败或被取消：' + $_.Exception.Message)
        Write-Host ''
        Write-Host '安装被取消（没有获得管理员权限）。' -ForegroundColor Yellow
        Write-Host '请右键 安装.cmd →「以管理员身份运行」。'
    }
    Write-Host ''
    Write-Host ('日志：' + $LogFile)
    if (-not $Quiet) { Read-Host '按回车关闭' }
    return
}

# ---------------------------------------------------------------- install
Log '=== SerialHub 开始安装 ==='
Log ("源目录 : $Source")
Log ("目标   : $InstallDir")

try {
    # stop a running instance
    Stop-TargetProcesses
    Start-Sleep -Milliseconds 500

    # copy payload
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    $include = @('SerialHub.exe', 'VERSION', 'README.md', 'CHANGELOG.md', 'LICENSE',
                 'THIRD_PARTY_NOTICES.md', '使用说明.txt', 'serialhub.ps1',
                 'bin', 'web', 'clients', 'etc', 'docs', 'tools')
    foreach ($item in $include) {
        $src = Join-Path $Source $item
        if (-not (Test-Path $src)) { Log "跳过（源中不存在）: $item"; continue }
        Copy-Item $src -Destination $InstallDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $InstallDir 'logs') | Out-Null
    $licenseDir = Join-Path $InstallDir 'licenses'
    New-Item -ItemType Directory -Force -Path $licenseDir | Out-Null
    $licenseSource = if (Test-Path (Join-Path $Source 'licenses')) { Join-Path $Source 'licenses' } else { Join-Path $Source 'vendor' }
    Copy-Item (Join-Path $licenseSource 'GPL-2.0.txt') $licenseDir -Force
    Copy-Item (Join-Path $licenseSource 'hub4com-2.1.0.0-source.zip') $licenseDir -Force
    Get-ChildItem (Join-Path $InstallDir 'web') -Filter *.cs -ErrorAction SilentlyContinue | Remove-Item -Force
    Log '文件已复制'

    # shortcuts:公共桌面(所有用户) + 当前用户桌面 + 开始菜单
    $exe = Join-Path $InstallDir 'SerialHub.exe'
    $made = @()
    $targets = @(
        [Environment]::GetFolderPath('CommonDesktopDirectory'),
        [Environment]::GetFolderPath('Desktop'),
        (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\SerialHub')
    )
    foreach ($dir in $targets) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        try {
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
            $lnk = Join-Path $dir 'SerialHub 串口代理.lnk'
            $ws = New-Object -ComObject WScript.Shell
            $sc = $ws.CreateShortcut($lnk)
            $sc.TargetPath = $exe
            $sc.WorkingDirectory = $InstallDir
            $sc.IconLocation = "$exe,0"
            $sc.Description = '串口网络代理：选择串口/波特率，一键启停'
            $sc.Save()
            if (Test-Path $lnk) { $made += $lnk; Log "快捷方式: $lnk" }
        }
        catch { Log ("快捷方式创建失败($dir): " + $_.Exception.Message) }
    }
    if ($made.Count -eq 0) { Log '警告：没有创建出任何快捷方式' } else { Log "共创建 $($made.Count) 个快捷方式" }

    # firewall: ranges, so any number of serial profiles works out of the box
    $tcpPort = "2101-2200"; $webPort = "8080-8200"
    foreach ($p in @($tcpPort, $webPort)) {
        $name = "SerialHub TCP $p"
        & netsh advfirewall firewall delete rule name="$name" 2>$null | Out-Null
        $r = & netsh advfirewall firewall add rule name="$name" dir=in action=allow protocol=TCP localport=$p profile=any 2>&1
        Log ("防火墙 TCP $p : " + ($r -join ' '))
    }

    # optional autostart
    if ($Autostart) {
        try {
            & (Join-Path $InstallDir 'serialhub.ps1') autostart on | Out-Null
            Log '已设置为开机自启'
        }
        catch { Log ('设置自启失败: ' + $_.Exception.Message) }
    }

    # summary
    $ip = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
           Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } |
           Select-Object -First 1).IPAddress
    Log '=== 安装完成 ==='
    Write-Host ''
    Write-Host '安装完成。' -ForegroundColor Green
    Write-Host ("  程序   : $exe")
    if ($ip) { Write-Host ("  监控页 : http://{0}:{1}/" -f $ip, $webPort) }
    Write-Host  '  用法   : 双击桌面「SerialHub 串口代理」→ 选串口/波特率 → 启动代理'
    Write-Host ("  日志   : " + $LogFile)
    Write-Host ''
    Write-Host '如果桌面仍看不到图标：请查看"公共桌面" C:\Users\Public\Desktop，'
    Write-Host '或在开始菜单搜索 SerialHub。'
}
catch {
    Log ('安装失败: ' + $_.Exception.Message)
    Log ($_.ScriptStackTrace)
    Write-Host ''
    Write-Host ('安装失败：' + $_.Exception.Message) -ForegroundColor Red
    Write-Host ("详细日志：" + $LogFile) -ForegroundColor Yellow
}

if (-not $Quiet) { Read-Host '按回车关闭' }
