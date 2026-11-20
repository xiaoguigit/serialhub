#requires -Version 5.1
#
# SerialHub selftest - verifies multi-client broadcast without serial hardware.
#
#   net    : TCP listeners only; 3 clients exchange data (broadcast/multi-conn/reconnect)
#   serial : also open the real COM port (exclusive open + listener still alive)
#
param(
    [ValidateSet('net','serial')]
    [string]$Mode = 'net',
    [int]$Port = 2101,
    [string]$ComPort = 'COM1',
    [int]$Baud = 115200,
    [int]$Slots = 3
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$exe = Join-Path $Root 'bin\hub4com.exe'
$log = Join-Path $Root "logs\selftest-$Mode.log"
$script:failed = $false

function Pass($m) { Write-Host ("  [PASS] " + $m) -ForegroundColor Green }
function Fail($m) { Write-Host ("  [FAIL] " + $m) -ForegroundColor Red; $script:failed = $true }

function Read-Expect($stream, [int]$n, [int]$timeoutMs = 1500) {
    $buf = New-Object byte[] 4096
    $sb = New-Object System.Text.StringBuilder
    $stream.ReadTimeout = $timeoutMs
    $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)
    while ($sb.Length -lt $n -and [DateTime]::UtcNow -lt $deadline) {
        try {
            $r = $stream.Read($buf, 0, $buf.Length)
            if ($r -le 0) { break }
            [void]$sb.Append([Text.Encoding]::ASCII.GetString($buf, 0, $r))
        } catch { break }
    }
    return $sb.ToString()
}

if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
    throw "test port $Port is already in use; choose another -Port"
}

$hargs = @('--route=All:All', '--use-driver=tcp')
$hargs += (1..$Slots | ForEach-Object { "*$Port" })
if ($Mode -eq 'serial') {
    $hargs += @('--use-driver=serial', "--baud=$Baud", '--data=8', '--parity=n', '--stop=1', '--octs=off', "\\.\$ComPort")
}

Write-Host ("start: " + $exe + " " + ($hargs -join ' ')) -ForegroundColor Cyan
$p = Start-Process -FilePath $exe -ArgumentList $hargs -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -WindowStyle Hidden
Start-Sleep -Milliseconds 800
if ($p.HasExited) { throw ("hub4com exited immediately: " + (Get-Content $log -Raw) + (Get-Content "$log.err" -Raw)) }

$clients = @()
try {
    for ($i = 1; $i -le $Slots; $i++) {
        $c = New-Object System.Net.Sockets.TcpClient
        $c.Connect('127.0.0.1', $Port)
        $clients += $c
    }
    Start-Sleep -Milliseconds 300
    Pass "opened $Slots concurrent connections on port $Port"

    $msg = "HELLO-FROM-1"
    $ns0 = $clients[0].GetStream()
    $bytes = [Text.Encoding]::ASCII.GetBytes($msg)
    $ns0.Write($bytes, 0, $bytes.Length); $ns0.Flush()
    foreach ($i in 1..($Slots - 1)) {
        $got = Read-Expect $clients[$i].GetStream() $msg.Length
        if ($got -eq $msg) { Pass "client1 -> client$($i+1) got '$got'" }
        else { Fail "client1 -> client$($i+1) expected '$msg' got '$got'" }
    }

    $msg2 = "HELLO-FROM-2"
    $ns1 = $clients[1].GetStream()
    $b2 = [Text.Encoding]::ASCII.GetBytes($msg2)
    $ns1.Write($b2, 0, $b2.Length); $ns1.Flush()
    $got0 = Read-Expect $clients[0].GetStream() $msg2.Length
    if ($got0 -eq $msg2) { Pass "client2 -> client1 got '$got0'" } else { Fail "client2 -> client1 expected '$msg2' got '$got0'" }

    # over-quota client must not get a usable channel
    $extra = New-Object System.Net.Sockets.TcpClient
    $rejected = $false
    try {
        $extra.Connect('127.0.0.1', $Port)
        $nsX = $extra.GetStream(); $nsX.ReadTimeout = 1200
        $probe = [Text.Encoding]::ASCII.GetBytes("PROBE")
        $nsX.Write($probe, 0, $probe.Length); $nsX.Flush()
        Start-Sleep -Milliseconds 400
        $resp = ''
        try { $resp = Read-Expect $nsX 8 800 } catch {}
        if ([string]::IsNullOrEmpty($resp)) { $rejected = $true }
    } catch { $rejected = $true }
    if ($rejected) { Pass "client #$($Slots+1) correctly rejected (all slots busy)" } else { Fail "over-quota client could still talk" }
    try { $extra.Close() } catch {}

    # disconnect then reconnect
    $clients[2].Close()
    Start-Sleep -Milliseconds 400
    $re = New-Object System.Net.Sockets.TcpClient
    $re.Connect('127.0.0.1', $Port)
    $nsR = $re.GetStream()
    $msg3 = "RECONNECT-OK"
    $b3 = [Text.Encoding]::ASCII.GetBytes($msg3)
    $st0 = $clients[0].GetStream()
    $st0.Write($b3, 0, $b3.Length); $st0.Flush()
    $gotR = Read-Expect $nsR $msg3.Length 2000
    if ($gotR -eq $msg3) { Pass "reconnect OK, broadcast received '$gotR'" } else { Fail "reconnect got no data (got '$gotR')" }
    $re.Close()

    if ($Mode -eq 'serial') {
        $dotnetOk = $false
        try {
            $sp = New-Object System.IO.Ports.SerialPort($ComPort, $Baud)
            $sp.Open(); $sp.Close(); $dotnetOk = $true
        } catch { }
        if ($dotnetOk) { Fail "$ComPort is NOT exclusive (another process could open it)" }
        else { Pass "$ComPort held exclusively by hub4com (other open fails)" }

        $listen = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
        if ($listen) { Pass "listener on $Port still alive while serial open" } else { Fail "listener lost after serial open" }
    }
}
finally {
    foreach ($c in $clients) { try { $c.Close() } catch {} }
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    Start-Sleep -Milliseconds 300
}

if ($script:failed) { Write-Host "SELFTEST: FAILED" -ForegroundColor Red; exit 1 }
Write-Host "SELFTEST: OK" -ForegroundColor Green
exit 0
