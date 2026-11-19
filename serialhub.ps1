#requires -Version 5.1
<#
    SerialHub control script
      - SerialHub task : hub4com, shares COMx over TCP (port 2101 by default)
      - SerialWeb task : serialweb.exe, browser monitor at http://<host>:8080/

    Actions:
      install   - register both auto-start tasks + firewall rules, then start
      uninstall - stop, remove tasks and firewall rules
      start     - start both services
      stop      - stop both services
      restart   - stop + start
      status    - task / process / port / client information (no admin needed)
      logs      - follow the serial (hub4com) log
      weblog    - follow the web gateway log
      run       - supervisor loop for hub4com (used by the SerialHub task)
      config    - print the effective command lines
      test      - run the self test
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('install', 'uninstall', 'start', 'stop', 'restart', 'status', 'logs', 'weblog', 'run', 'config', 'test', 'autostart')]
    [string]$Action = 'status',

    [Parameter(Position = 1)]
    [string]$Value = '',

    [int]$Tail = 25
)

$ErrorActionPreference = 'Stop'
$Root       = Split-Path -Parent $PSCommandPath
$IniPath    = Join-Path $Root 'etc\serialhub.ini'
$Exe        = Join-Path $Root 'bin\hub4com.exe'
$WebExe     = Join-Path $Root 'bin\serialweb.exe'
$TaskName   = 'SerialHub'
$WebTask    = 'SerialWeb'
$LogDir     = Join-Path $Root 'logs'
$LogFile    = Join-Path $LogDir 'hub4com.log'
$ErrFile    = Join-Path $LogDir 'hub4com.err.log'
$TraceFile  = Join-Path $LogDir 'trace.log'
$WebLogFile = Join-Path $LogDir 'serialweb.log'
$StopFlag   = Join-Path $LogDir '.stop'
$FlagFile   = Join-Path $Root 'etc\installed.flag'

# ---------------------------------------------------------------- helpers

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Log-Ctl {
    param([string]$Message)
    try {
        Add-Content -LiteralPath (Join-Path $LogDir 'control.log') -Encoding UTF8 `
            -Value ("[{0}] pid={1} admin={2} {3}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $PID, (Test-Admin), $Message)
    } catch { }
}

function Invoke-SelfElevated {
    param([string]$SubAction, [string[]]$Extra = @(), [switch]$Wait)
    Write-Host "administrator rights required - elevating ($SubAction $($Extra -join ' ')) ..." -ForegroundColor Yellow
    Log-Ctl "elevating: $SubAction $($Extra -join ' ') (wait=$Wait)"
    $sp = @{
        FilePath     = 'powershell.exe'
        Verb         = 'RunAs'
        ArgumentList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, $SubAction) + $Extra
    }
    if ($Wait) { Start-Process @sp -Wait | Out-Null } else { Start-Process @sp | Out-Null }
}

function Wait-Condition {
    param([scriptblock]$Test, [int]$TimeoutSec = 12)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (& $Test) { return $true }
        Start-Sleep -Milliseconds 400
    }
    return [bool](& $Test)
}

function Get-Ini {
    param([string]$Path)
    $ini = @{}
    $section = 'global'
    $ini[$section] = @{}
    foreach ($line in Get-Content -LiteralPath $Path) {
        $t = $line.Trim()
        if ($t -eq '' -or $t.StartsWith('#') -or $t.StartsWith(';')) { continue }
        if ($t -match '^\[(.+)\]$') {
            $section = $matches[1].Trim()
            if (-not $ini.ContainsKey($section)) { $ini[$section] = @{} }
            continue
        }
        if ($t -match '^([^=]+)=(.*)$') {
            $ini[$section][$matches[1].Trim()] = $matches[2].Trim()
        }
    }
    return $ini
}

function Get-Conf {
    if (-not (Test-Path -LiteralPath $IniPath)) { throw "config not found: $IniPath" }
    $ini = Get-Ini $IniPath
    $s = if ($ini.ContainsKey('serial')) { $ini['serial'] } else { @{} }
    $n = if ($ini.ContainsKey('net')) { $ini['net'] } else { @{} }
    $w = if ($ini.ContainsKey('web')) { $ini['web'] } else { @{} }
    $l = if ($ini.ContainsKey('log')) { $ini['log'] } else { @{} }
    [pscustomobject]@{
        Port       = if ($s['port'])        { $s['port'] }           else { 'COM1' }
        Baud       = if ($s['baud'])        { [int]$s['baud'] }      else { 115200 }
        Data       = if ($s['data'])        { $s['data'] }           else { '8' }
        Parity     = if ($s['parity'])      { $s['parity'] }         else { 'n' }
        StopBits   = if ($s['stop'])        { $s['stop'] }           else { '1' }
        Flow       = if ($s['flow'])        { $s['flow'] }           else { 'none' }
        TcpPort    = if ($n['tcp_port'])    { [int]$n['tcp_port'] }  else { 2101 }
        MaxClients = if ($n['max_clients']) { [int]$n['max_clients'] } else { 12 }
        Bind       = if ($n['bind'])        { $n['bind'] }           else { '0.0.0.0' }
        WebEnabled = if ($null -ne $w['enabled']) { [int]$w['enabled'] } else { 1 }
        WebPort    = if ($w['port'])        { [int]$w['port'] }      else { 8080 }
        LogDir     = if ($l['dir'])         { $l['dir'] }            else { $LogDir }
        RotateMb   = if ($l['rotate_mb'])   { [int]$l['rotate_mb'] } else { 10 }
        Keep       = if ($l['keep'])        { [int]$l['keep'] }      else { 3 }
        Trace      = if ($l['trace'])       { [int]$l['trace'] }     else { 0 }
    }
}

function Get-HubArgs {
    param($Conf)
    $a = New-Object System.Collections.Generic.List[string]
    $a.Add('--route=All:All')
    if ($Conf.Trace -eq 1) {
        $a.Add("--trace-file=$TraceFile")
        $a.Add('--create-filter=trace,tr')
        $a.Add('--add-filters=All:tr')
    }
    $a.Add('--use-driver=tcp')
    if ($Conf.Bind -and $Conf.Bind -ne '0.0.0.0') { $a.Add("--interface=$($Conf.Bind)") }
    for ($i = 0; $i -lt $Conf.MaxClients; $i++) { $a.Add("*$($Conf.TcpPort)") }
    $a.Add('--use-driver=serial')
    $a.Add("--baud=$($Conf.Baud)")
    $a.Add("--data=$($Conf.Data)")
    $a.Add("--parity=$($Conf.Parity)")
    $a.Add("--stop=$($Conf.StopBits)")
    $a.Add("--octs=$(if ($Conf.Flow -eq 'cts') { 'on' } else { 'off' })")
    $a.Add('--odsr=off')
    $a.Add("\\.\$($Conf.Port)")
    return $a.ToArray()
}

function Get-WebArgs {
    param($Conf)
    $desc = '"{0} {1} {2}{3}{4}"' -f $Conf.Port, $Conf.Baud, $Conf.Data, $Conf.Parity, $Conf.StopBits
    return @(
        '--listen', "0.0.0.0:$($Conf.WebPort)",
        '--upstream', "127.0.0.1:$($Conf.TcpPort)",
        '--serial', $desc,
        '--log', $WebLogFile
    )
}

function Get-HubProcess { Get-Process hub4com -ErrorAction SilentlyContinue }
function Get-WebProcess { Get-Process serialweb -ErrorAction SilentlyContinue }

function Get-TaskInfo {
    param([string]$Name = $TaskName)
    $t = $null
    try { $t = Get-ScheduledTask -TaskName $Name -ErrorAction Stop } catch { }
    if ($t) { return $t }
    try {
        $null = schtasks.exe /query /tn $Name /fo LIST 2>$null
        if ($LASTEXITCODE -eq 0) { return [pscustomobject]@{ TaskName = $Name; State = 'Ready' } }
    } catch { }
    return $null
}

function Rotate-Log {
    param($Conf)
    if (-not (Test-Path -LiteralPath $LogFile)) { return }
    $sizeMb = (Get-Item -LiteralPath $LogFile).Length / 1MB
    if ($sizeMb -lt $Conf.RotateMb) { return }
    for ($i = $Conf.Keep - 1; $i -ge 1; $i--) {
        $from = "$LogFile.$i"; $to = "$LogFile.$($i + 1)"
        if (Test-Path -LiteralPath $from) { Move-Item -LiteralPath $from -Destination $to -Force }
    }
    Move-Item -LiteralPath $LogFile -Destination "$LogFile.1" -Force
}

function Stop-Services {
    New-Item -ItemType File -Path $StopFlag -Force | Out-Null
    $panel = Join-Path $Root 'SerialHub.exe'
    if (Test-Path -LiteralPath $panel) { & $panel --stop | Out-Null }
    Get-HubProcess | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-WebProcess | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -like '*serialhub.ps1*' -and $_.CommandLine -like '*run*' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 600
    Remove-Item -LiteralPath $StopFlag -Force -ErrorAction SilentlyContinue
}

function Start-Hub {
    param($Conf)
    New-Item -ItemType Directory -Force -Path $Conf.LogDir | Out-Null
    Remove-Item -LiteralPath $StopFlag -Force -ErrorAction SilentlyContinue
    $panel = Join-Path $Root 'SerialHub.exe'
    if (-not (Test-Path -LiteralPath $panel)) { throw "missing $panel" }
    # starts every [com*] profile: one hub4com + one serialweb each
    # note: no -Wait here, PowerShell would wait for the whole process tree (hub4com never exits)
    Start-Process -FilePath $panel -ArgumentList '--start' -WindowStyle Hidden | Out-Null
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Get-HubProcess) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    $hubs = @(Get-HubProcess)
    if ($hubs.Count -gt 0) {
        Write-Host ("running: hub4com pid " + (($hubs | ForEach-Object { $_.Id }) -join ', ')) -ForegroundColor Green
        $webs = @(Get-WebProcess)
        if ($webs.Count -gt 0) { Write-Host ("web gateways: " + (($webs | ForEach-Object { $_.Id }) -join ', ')) -ForegroundColor Green }
    }
    else {
        Write-Host 'no hub4com started - check the port names and see logs\' -ForegroundColor Yellow
    }
}

function Start-Web {
    param($Conf)
    # serialweb is started by SerialHub.exe --start (one per profile)
}

function Register-Service {
    param($Conf)
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $action = New-ScheduledTaskAction -Execute $psExe `
        -Argument ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $PSCommandPath + '" run') `
        -WorkingDirectory $Root
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $trigger = New-ScheduledTaskTrigger -AtStartup
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -MultipleInstances IgnoreNew -StartWhenAvailable
    Register-ScheduledTask -TaskName $TaskName -Action $action -Principal $principal -Trigger $trigger `
        -Settings $settings -Description 'SerialHub: share a COM port over TCP (hub4com)' -Force | Out-Null
}

function Register-WebService {
    param($Conf)
    if ($Conf.WebEnabled -ne 1) { return }
    $wargs = (Get-WebArgs $Conf) -join ' '
    $action = New-ScheduledTaskAction -Execute $WebExe -Argument $wargs -WorkingDirectory $Root
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $trigger = New-ScheduledTaskTrigger -AtStartup
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -MultipleInstances IgnoreNew -StartWhenAvailable
    Register-ScheduledTask -TaskName $WebTask -Action $action -Principal $principal -Trigger $trigger `
        -Settings $settings -Description 'SerialHub: browser monitor gateway (serialweb)' -Force | Out-Null
}

function Add-Firewall {
    param([int]$Port, [string]$Name)
    Get-NetFirewallRule -DisplayName $Name -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
    New-NetFirewallRule -DisplayName $Name -Direction Inbound -Action Allow -Protocol TCP `
        -LocalPort $Port -Profile Any -ErrorAction Stop | Out-Null
}

function Show-Status {
    param($Conf)

    $t = Get-TaskInfo $TaskName
    if ($t) {
        $info = Get-ScheduledTaskInfo -TaskName $TaskName -ErrorAction SilentlyContinue
        Write-Host ("task     : {0} state={1} lastRun={2}" -f $TaskName, $t.State, $info.LastRunTime)
    }
    elseif (Test-Path -LiteralPath $FlagFile) { Write-Host ("task     : {0} installed (details need an elevated shell)" -f $TaskName) }
    else { Write-Host 'task     : not installed' -ForegroundColor DarkYellow }

    $hubs = @(Get-HubProcess)
    $webs = @(Get-WebProcess)
    if ($hubs.Count -gt 0) { Write-Host ("process  : hub4com x{0} (pid {1})" -f $hubs.Count, (($hubs | ForEach-Object { $_.Id }) -join ', ')) -ForegroundColor Green }
    else { Write-Host 'process  : hub4com NOT running' -ForegroundColor Yellow }
    if ($webs.Count -gt 0) { Write-Host ("process  : serialweb x{0}" -f $webs.Count) -ForegroundColor Green }

    $ini = Get-Ini $IniPath
    $secs = @($ini.Keys | Where-Object { $_ -like 'com*' } | Sort-Object)
    if ($secs.Count -eq 0) { $secs = @('serial') }

    Write-Host ''
    Write-Host ('{0,-8} {1,-8} {2,7}  {3,-14} {4,-14} {5}' -f 'profile', 'port', 'baud', 'tcp', 'web', 'clients')
    foreach ($sec in $secs) {
        $s = $ini[$sec]
        $port = if ($s['port'])      { $s['port'] }      else { $Conf.Port }
        $baud = if ($s['baud'])      { $s['baud'] }      else { $Conf.Baud }
        $tcp  = if ($s['tcp_port'])  { [int]$s['tcp_port'] }  else { $Conf.TcpPort }
        $web  = if ($s['web_port'])  { [int]$s['web_port'] }  else { $Conf.WebPort }
        $listen  = Get-NetTCPConnection -LocalPort $tcp -State Listen -ErrorAction SilentlyContinue
        $conns   = @(Get-NetTCPConnection -LocalPort $tcp -State Established -ErrorAction SilentlyContinue)
        $wlisten = if ($web -gt 0) { Get-NetTCPConnection -LocalPort $web -State Listen -ErrorAction SilentlyContinue } else { $null }
        $tcpState = if ($listen) { "LISTEN/$tcp" } else { "down/$tcp" }
        $webState = if ($web -le 0) { 'off' } elseif ($wlisten) { "up/$web" } else { "down/$web" }
        $color = if ($listen) { 'Green' } else { 'DarkGray' }
        Write-Host ('{0,-8} {1,-8} {2,7}  {3,-14} {4,-14} {5}' -f $sec, $port, $baud, $tcpState, $webState, $conns.Count) -ForegroundColor $color
    }
    Write-Host ''
    if (Test-Path -LiteralPath (Join-Path $Conf.LogDir 'hub4com-com1.log')) {
        Write-Host '--- last lines (com1) ---'
        Get-Content -LiteralPath (Join-Path $Conf.LogDir 'hub4com-com1.log') -Tail 5
    }
}

# ---------------------------------------------------------------- actions

$Conf = Get-Conf

switch ($Action) {

    'config' {
        Write-Host ("config : " + $IniPath)
        Write-Host ("hub    : " + $Exe + " " + ((Get-HubArgs $Conf) -join ' '))
        Write-Host ("web    : " + $WebExe + " " + ((Get-WebArgs $Conf) -join ' '))
    }

    'start' {
        $installed = Test-Path -LiteralPath $FlagFile
        Log-Ctl "action=start installed=$installed admin=$(Test-Admin)"
        if (-not (Test-Admin)) {
            if ($installed) {
                Invoke-SelfElevated 'start'
                if (Wait-Condition { Get-HubProcess } 15) {
                    Write-Host ('started, hub4com pid=' + (Get-HubProcess).Id) -ForegroundColor Green
                }
                else { Write-Host 'start did not complete - see: .\serialhub.ps1 logs' -ForegroundColor Yellow }
            }
            else {
                Start-Hub $Conf
                Start-Web $Conf
            }
            return
        }
        if (Get-TaskInfo $TaskName) {
            Start-ScheduledTask -TaskName $TaskName
            if ($Conf.WebEnabled -eq 1 -and (Get-TaskInfo $WebTask)) { Start-ScheduledTask -TaskName $WebTask }
            Start-Sleep -Seconds 2
            if (Get-HubProcess) { Write-Host 'started (via scheduled tasks)' -ForegroundColor Green }
            else {
                Write-Host 'task started but hub4com is not running; last log:' -ForegroundColor Yellow
                if (Test-Path -LiteralPath $LogFile) { Get-Content -LiteralPath $LogFile -Tail 15 }
            }
        }
        else { Start-Hub $Conf; Start-Web $Conf }
    }

    'stop' {
        $installed = Test-Path -LiteralPath $FlagFile
        Log-Ctl "action=stop installed=$installed admin=$(Test-Admin)"
        if (-not (Test-Admin)) {
            if ($installed) {
                Invoke-SelfElevated 'stop'
                if (Wait-Condition { -not (Get-HubProcess) } 15) { Write-Host 'stopped' }
                else { Write-Host 'stop did not complete' -ForegroundColor Yellow }
            }
            else {
                Get-HubProcess | Stop-Process -Force -ErrorAction SilentlyContinue
                Get-WebProcess | Stop-Process -Force -ErrorAction SilentlyContinue
                Write-Host 'stopped'
            }
            return
        }
        if (Get-TaskInfo $TaskName) { Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue }
        if (Get-TaskInfo $WebTask) { Stop-ScheduledTask -TaskName $WebTask -ErrorAction SilentlyContinue }
        Stop-Services
        if (Get-HubProcess -or Get-WebProcess) { Write-Host 'still running?' -ForegroundColor Red } else { Write-Host 'stopped' }
    }

    'restart' {
        $installed = Test-Path -LiteralPath $FlagFile
        Log-Ctl "action=restart installed=$installed admin=$(Test-Admin)"
        if (-not (Test-Admin)) {
            if ($installed) {
                Invoke-SelfElevated 'restart'
                $null = Wait-Condition { -not (Get-HubProcess) } 15
                if (Wait-Condition { Get-HubProcess } 20) {
                    Write-Host ('restarted, hub4com pid=' + (Get-HubProcess).Id) -ForegroundColor Green
                }
                else { Write-Host 'restart did not complete' -ForegroundColor Yellow }
            }
            else { Write-Host 'not installed; nothing to restart' -ForegroundColor Yellow }
            return
        }
        if (Get-TaskInfo $TaskName) { Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue }
        if (Get-TaskInfo $WebTask) { Stop-ScheduledTask -TaskName $WebTask -ErrorAction SilentlyContinue }
        Stop-Services
        Start-Sleep -Milliseconds 500
        if (Get-TaskInfo $TaskName) {
            Start-ScheduledTask -TaskName $TaskName
            if ($Conf.WebEnabled -eq 1 -and (Get-TaskInfo $WebTask)) { Start-ScheduledTask -TaskName $WebTask }
            Start-Sleep -Seconds 2
            if (Get-HubProcess) { Write-Host 'restarted' -ForegroundColor Green }
        }
        else { Start-Hub $Conf; Start-Web $Conf }
    }

    'status' { Show-Status $Conf }

    'logs' {
        if (Test-Path -LiteralPath $LogFile) { Get-Content -LiteralPath $LogFile -Tail $Tail -Wait }
        else { Write-Host "no log yet: $LogFile" }
    }

    'weblog' {
        if (Test-Path -LiteralPath $WebLogFile) { Get-Content -LiteralPath $WebLogFile -Tail $Tail -Wait }
        else { Write-Host "no log yet: $WebLogFile" }
    }

    'run' {
        # supervisor loop, executed by the SerialHub scheduled task (all profiles)
        New-Item -ItemType Directory -Force -Path $Conf.LogDir | Out-Null
        Remove-Item -LiteralPath $StopFlag -Force -ErrorAction SilentlyContinue
        $panel = Join-Path $Root 'SerialHub.exe'
        while (-not (Test-Path -LiteralPath $StopFlag)) {
            if (-not (Get-HubProcess)) {
                Start-Process -FilePath $panel -ArgumentList '--start' -WindowStyle Hidden | Out-Null
                Add-Content -LiteralPath (Join-Path $Conf.LogDir 'control.log') `
                    -Value ("[{0}] supervisor started profiles" -f (Get-Date -Format 's'))
            }
            Start-Sleep -Seconds 5
        }
    }

    'autostart' {
        if (-not (Test-Admin)) { Invoke-SelfElevated 'autostart' -Extra $Value -Wait; return }
        switch ($Value.ToLowerInvariant()) {
            'off' {
                if (Get-TaskInfo $TaskName) { Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue }
                if (Get-TaskInfo $WebTask) { Stop-ScheduledTask -TaskName $WebTask -ErrorAction SilentlyContinue }
                Stop-Services
                Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
                Unregister-ScheduledTask -TaskName $WebTask -Confirm:$false -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $FlagFile -Force -ErrorAction SilentlyContinue
                Write-Host 'autostart OFF - nothing runs at boot, COM port is free' -ForegroundColor Green
                Write-Host 'use SerialHub.exe (or serialhub.ps1 start) to start it when needed'
            }
            'on' {
                New-Item -ItemType Directory -Force -Path $Conf.LogDir | Out-Null
                Register-Service $Conf
                Register-WebService $Conf
                Add-Firewall -Port $Conf.TcpPort -Name ("SerialHub TCP {0}" -f $Conf.TcpPort)
                if ($Conf.WebEnabled -eq 1) { Add-Firewall -Port $Conf.WebPort -Name ("SerialHub Web TCP {0}" -f $Conf.WebPort) }
                Set-Content -LiteralPath $FlagFile -Value (Get-Date -Format 's') -Encoding ASCII
                Start-ScheduledTask -TaskName $TaskName
                if ($Conf.WebEnabled -eq 1) { Start-ScheduledTask -TaskName $WebTask }
                Start-Sleep -Seconds 2
                Write-Host 'autostart ON - starts at boot and restarts on failure' -ForegroundColor Green
            }
            default { Write-Host 'usage: .\serialhub.ps1 autostart on|off' }
        }
    }

    'install' {
        if (-not (Test-Admin)) {
            Invoke-SelfElevated 'install' -Wait
            if (Wait-Condition { Get-HubProcess } 20) {
                Write-Host ('installed and running, hub4com pid=' + (Get-HubProcess).Id) -ForegroundColor Green
            }
            return
        }
        New-Item -ItemType Directory -Force -Path $Conf.LogDir, (Join-Path $Root 'etc') | Out-Null
        Register-Service $Conf
        Register-WebService $Conf
        Add-Firewall -Port $Conf.TcpPort -Name ("SerialHub TCP {0}" -f $Conf.TcpPort)
        if ($Conf.WebEnabled -eq 1) { Add-Firewall -Port $Conf.WebPort -Name ("SerialHub Web TCP {0}" -f $Conf.WebPort) }
        Set-Content -LiteralPath $FlagFile -Value (Get-Date -Format 's') -Encoding ASCII
        Start-ScheduledTask -TaskName $TaskName
        if ($Conf.WebEnabled -eq 1) { Start-ScheduledTask -TaskName $WebTask }
        Start-Sleep -Seconds 2
        if (Get-HubProcess) { Write-Host ('installed and running, hub4com pid=' + (Get-HubProcess).Id) -ForegroundColor Green }
        else { Write-Host 'installed but hub4com not running yet - check: serialhub.ps1 logs' -ForegroundColor Yellow }
        Write-Host ("task     : {0} (auto start at boot, auto restart on failure)" -f $TaskName)
        if ($Conf.WebEnabled -eq 1) { Write-Host ("task     : {0} -> http://<this-host>:{1}/" -f $WebTask, $Conf.WebPort) }
        Write-Host ("firewall : inbound TCP {0}{1} allowed" -f $Conf.TcpPort, $(if ($Conf.WebEnabled -eq 1) { " and $($Conf.WebPort)" } else { '' }))
    }

    'uninstall' {
        if (-not (Test-Admin)) { Invoke-SelfElevated 'uninstall' -Wait; return }
        if (Get-TaskInfo $TaskName) { Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue }
        if (Get-TaskInfo $WebTask) { Stop-ScheduledTask -TaskName $WebTask -ErrorAction SilentlyContinue }
        Stop-Services
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $WebTask -Confirm:$false -ErrorAction SilentlyContinue
        foreach ($n in @(("SerialHub TCP {0}" -f $Conf.TcpPort), ("SerialHub Web TCP {0}" -f $Conf.WebPort))) {
            Get-NetFirewallRule -DisplayName $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
        }
        Remove-Item -LiteralPath $FlagFile -Force -ErrorAction SilentlyContinue
        Write-Host 'uninstalled (files under C:\serialhub are kept)'
    }

    'test' {
        & (Join-Path $Root 'tests\selftest.ps1') -Mode net
    }
}
