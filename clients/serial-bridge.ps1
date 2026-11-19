#requires -Version 5.1
<#
    SerialHub client bridge for Windows.
    Exposes a local COM port as if it were a serial port on the SerialHub machine.

    Typical use: create a virtual COM pair with com0com (e.g. COM7 <-> COM8),
    run this script on COM7, point your application at COM8.

    Example:
      .\serial-bridge.ps1 -ComPort COM7 -Server 172.16.12.107 -Port 2101 -Baud 115200
#>
param(
    [Parameter(Mandatory = $true)][string]$ComPort,
    [string]$Server = '127.0.0.1',
    [int]$Port = 2101,
    [int]$Baud = 115200,
    [int]$DataBits = 8,
    [string]$Parity = 'None',
    [string]$StopBits = 'One'
)

$ErrorActionPreference = 'Stop'

function Open-Serial {
    $sp = New-Object System.IO.Ports.SerialPort
    $sp.PortName = $ComPort
    $sp.BaudRate = $Baud
    $sp.DataBits = $DataBits
    $sp.Parity = [System.IO.Ports.Parity]$Parity
    $sp.StopBits = [System.IO.Ports.StopBits]$StopBits
    $sp.ReadBufferSize = 65536
    $sp.WriteBufferSize = 65536
    $sp.ReadTimeout = 100
    $sp.WriteTimeout = 2000
    $sp.Open()
    return $sp
}

function Open-Tcp {
    $c = New-Object System.Net.Sockets.TcpClient
    $c.NoDelay = $true
    $c.Connect($Server, $Port)
    return $c
}

$sp = $null
$tcp = $null
$buf = New-Object byte[] 8192

Write-Host "SerialHub bridge: $ComPort <-> $Server`:$Port" -ForegroundColor Cyan

try {
    while ($true) {
        # ---- (re)connect ----
        if (-not $sp -or -not $sp.IsOpen) {
            try { $sp = Open-Serial; Write-Host "serial $ComPort open" -ForegroundColor Green }
            catch { Write-Host ("serial open failed: {0}" -f $_.Exception.Message) -ForegroundColor Yellow; Start-Sleep -Seconds 2; continue }
        }
        if (-not $tcp -or -not $tcp.Connected) {
            try { $tcp = Open-Tcp; Write-Host "tcp connected to $Server`:$Port" -ForegroundColor Green }
            catch { Write-Host ("tcp connect failed: {0}" -f $_.Exception.Message) -ForegroundColor Yellow; Start-Sleep -Seconds 2; continue }
        }

        # ---- serial -> tcp ----
        try {
            $n = $sp.BytesToRead
            if ($n -gt 0) {
                if ($n -gt $buf.Length) { $n = $buf.Length }
                $r = $sp.Read($buf, 0, $n)
                if ($r -gt 0) {
                    $st = $tcp.GetStream()
                    $st.Write($buf, 0, $r)
                    $st.Flush()
                }
            }
        } catch {
            Write-Host ("serial read error: {0}" -f $_.Exception.Message) -ForegroundColor Yellow
            try { $sp.Close() } catch {}
            $sp = $null
        }

        # ---- tcp -> serial ----
        try {
            if ($tcp.Connected -and $tcp.Available -gt 0) {
                $st = $tcp.GetStream()
                $r = $st.Read($buf, 0, $buf.Length)
                if ($r -gt 0) { $sp.Write($buf, 0, $r) }
            }
            elseif ($tcp -and -not $tcp.Connected) {
                $tcp = $null
            }
        } catch {
            Write-Host ("tcp error: {0}" -f $_.Exception.Message) -ForegroundColor Yellow
            try { $tcp.Close() } catch {}
            $tcp = $null
        }

        Start-Sleep -Milliseconds 3
    }
}
finally {
    if ($sp -and $sp.IsOpen) { $sp.Close() }
    if ($tcp) { $tcp.Close() }
}
